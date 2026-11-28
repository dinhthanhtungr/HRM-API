using System.Threading.Channels;
using HRM.Application.Features.PLM.Materials.TdsExtraction;
using Microsoft.Extensions.Options;

namespace HRM.Infrastructure.Services.Geminis.Materials;

/// <summary>Queue tạm có giới hạn; job/result hết hạn và mất khi restart, không lưu DB.</summary>
internal sealed class TdsJobQueue : ITdsJobQueue
{
    private readonly IOptions<TdsExtractionOptions> options;
    private readonly TdsCheckpointStore? store;
    private readonly object _sync = new();
    private readonly Dictionary<Guid, Entry> _jobs = [];
    private readonly Channel<TdsWorkItem> _channel = Channel.CreateBounded<TdsWorkItem>(8);

    public TdsJobQueue(IOptions<TdsExtractionOptions> options, TdsCheckpointStore? store = null)
    {
        this.options = options;
        this.store = store;
        if (store is null || !options.Value.Enabled) return;
        store.AcquireWorkerLease();
        foreach (var saved in store.Jobs())
        {
            if (saved.State.CompletedAt < DateTimeOffset.UtcNow.AddMinutes(-options.Value.RetentionMinutes))
            {
                store.Remove(saved.Work.JobId);
                continue;
            }
            _jobs.Add(saved.Work.JobId, new Entry(saved.Work.CompanyId, saved.Work.RequestedBy, saved.State, saved.Work));
            if (saved.State.CompletedAt is null && !_channel.Writer.TryWrite(saved.Work))
                throw new InvalidOperationException("TDS recovery queue capacity exceeded.");
        }
    }

    public TdsStartResult TryEnqueue(Guid companyId, Guid requestedBy, IReadOnlyList<TdsInputFile>? uploads,
        int sourceOffset = 0, int? sourceLimit = null, bool allSourceBatches = false, Guid? resolvedSourceCompany = null)
    {
        var settings = options.Value;
        if (!settings.Enabled) return new(false, null, "extraction_disabled");
        if (companyId == Guid.Empty || requestedBy == Guid.Empty) return new(false, null, "forbidden");
        if (uploads is null && !settings.UsesSharedSource(allSourceBatches) &&
            (settings.SourceCompanyId ?? resolvedSourceCompany) != companyId)
            return new(false, null, "source_not_authorized");
        if (allSourceBatches && (uploads is not null || sourceOffset != 0 || sourceLimit.HasValue)) return new(false, null, "invalid_source_batch");
        if (sourceOffset < 0 || sourceLimit is < 1 || sourceLimit > settings.MaxFiles)
            return new(false, null, "invalid_source_batch");
        if (uploads is not null)
        {
            if (uploads.Count == 0 || uploads.Count > settings.MaxFiles) return new(false, null, "batch_file_limit");
            if (uploads.Sum(x => x.Content.LongLength) > settings.MaxBatchBytes) return new(false, null, "batch_size_limit");
            foreach (var file in uploads)
            {
                try { TdsExtractionRules.ValidateFile(file.FileName, file.Content.LongLength, settings); }
                catch (TdsProcessingException error) { return new(false, null, error.Code); }
            }
        }
        lock (_sync)
        {
            Cleanup(settings);
            if (_jobs.Values.Any(x => x.CompanyId == companyId && x.Dto.CompletedAt is null))
                return new(false, null, "company_job_active");
            if (_jobs.Count >= settings.MaxRetainedJobs) return new(false, null, "job_capacity_reached");
            var id = Guid.NewGuid();
            var work = new TdsWorkItem(id, companyId, requestedBy, uploads, sourceOffset, sourceLimit, allSourceBatches);
            var entry = new Entry(companyId, requestedBy,
                new(id, "queued", uploads?.Count ?? 0, 0, null, DateTimeOffset.UtcNow, null), allSourceBatches ? work : null);
            Persist(entry);
            _jobs.Add(id, entry);
            if (!_channel.Writer.TryWrite(work))
            {
                if (entry.Work is not null) store?.Remove(id);
                _jobs.Remove(id);
                return new(false, null, "job_capacity_reached");
            }
            return new(true, entry.Dto, null);
        }
    }

    public Task<TdsWorkItem> DequeueAsync(CancellationToken cancellationToken)
        => _channel.Reader.ReadAsync(cancellationToken).AsTask();

    public TdsJobDto? Get(Guid jobId, Guid companyId, Guid requestedBy)
    {
        lock (_sync)
        {
            Cleanup(options.Value);
            return FindOwned(jobId, companyId, requestedBy)?.Dto;
        }
    }

    public byte[]? GetExcel(Guid jobId, Guid companyId, Guid requestedBy)
    {
        lock (_sync)
        {
            Cleanup(options.Value);
            var entry = FindOwned(jobId, companyId, requestedBy);
            return entry?.Dto.Status == "completed" && entry.Work is not null && store is not null
                ? store.ReadExcel(jobId) : entry?.Excel;
        }
    }

    public bool Remove(Guid jobId, Guid companyId, Guid requestedBy)
    {
        lock (_sync)
        {
            var entry = FindOwned(jobId, companyId, requestedBy);
            if (entry?.Dto.CompletedAt is null) return false;
            if (entry.Work is not null) store?.Remove(jobId);
            return _jobs.Remove(jobId);
        }
    }

    public void SetProgress(Guid jobId, int totalFiles, int processedFiles, int? sourceTotalFiles = null, int? sourceOffset = null)
    {
        lock (_sync) if (_jobs.TryGetValue(jobId, out var entry))
        {
            entry.Dto = entry.Dto with { Status = "running", TotalFiles = totalFiles, ProcessedFiles = processedFiles, RetryAt = null };
            if (sourceTotalFiles is { } available && sourceOffset is { } offset)
                entry.Dto = entry.Dto with { SourceTotalFiles = available, SourceOffset = offset,
                    NextSourceOffset = offset + totalFiles < available ? offset + totalFiles : null };
            Persist(entry);
        }
    }

    public void Complete(Guid jobId, byte[] excel)
    {
        lock (_sync) if (_jobs.TryGetValue(jobId, out var entry))
        {
            if (entry.Work is not null && store is not null) store.SaveExcel(jobId, excel);
            else entry.Excel = excel;
            entry.Dto = entry.Dto with { Status = "completed", CompletedAt = DateTimeOffset.UtcNow, RetryAt = null };
            Persist(entry);
        }
    }

    public void Fail(Guid jobId, string code)
    {
        lock (_sync) if (_jobs.TryGetValue(jobId, out var entry))
        {
            entry.Dto = entry.Dto with { Status = "failed", ErrorCode = code, CompletedAt = DateTimeOffset.UtcNow, RetryAt = null };
            Persist(entry);
        }
    }

    public void WaitForQuota(Guid jobId, DateTimeOffset retryAt)
    {
        lock (_sync) if (_jobs.TryGetValue(jobId, out var entry))
        {
            entry.Dto = entry.Dto with { Status = "waiting_for_quota", RetryAt = retryAt };
            Persist(entry);
        }
    }

    private void Persist(Entry entry)
    {
        if (entry.Work is not null) store?.SaveJob(entry.Work, entry.Dto);
    }

    private Entry? FindOwned(Guid id, Guid company, Guid user)
        => _jobs.TryGetValue(id, out var entry) && entry.CompanyId == company && entry.RequestedBy == user ? entry : null;

    private void Cleanup(TdsExtractionOptions settings)
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-settings.RetentionMinutes);
        foreach (var id in _jobs.Where(x => x.Value.Dto.CompletedAt < cutoff).Select(x => x.Key).ToArray())
        {
            if (_jobs[id].Work is not null) store?.Remove(id);
            _jobs.Remove(id);
        }
    }

    private sealed class Entry(Guid companyId, Guid requestedBy, TdsJobDto dto, TdsWorkItem? work)
    {
        public Guid CompanyId { get; } = companyId;
        public Guid RequestedBy { get; } = requestedBy;
        public TdsJobDto Dto { get; set; } = dto;
        public byte[]? Excel { get; set; }
        public TdsWorkItem? Work { get; } = work;
    }
}
