using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HRM.Application.Features.PLM.Materials.TdsExtraction;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HRM.Infrastructure.Services.Geminis.Materials;

internal sealed record TdsSavedJob(TdsWorkItem Work, TdsJobDto State);
internal sealed record TdsRecoverySeed(string[] PriorityNames, Dictionary<string, TdsDocumentData> Documents);

internal sealed class TdsCheckpointStore : ITdsExtractionCache, IDisposable
{
    private readonly string _root;
    private FileStream? _lease;
    private readonly Lazy<(HashSet<string> Priority, Dictionary<string, TdsDocumentData> Documents)> _seed;

    public TdsCheckpointStore(IHostEnvironment host, IOptions<TdsExtractionOptions> options)
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HRM", "TdsExtraction",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host.ContentRootPath + "|" + host.EnvironmentName)))),
            options.Value.RecoverySeedFile is { Length: > 0 } seed ? Path.GetFullPath(seed, host.ContentRootPath) : null) { }

    internal TdsCheckpointStore(string root, string? seed)
    {
        _root = root;
        _seed = new(() =>
        {
            var data = seed is null ? new TdsRecoverySeed([], []) : TdsWorkbookRecovery.Load(seed);
            return (data.PriorityNames.ToHashSet(StringComparer.OrdinalIgnoreCase), data.Documents);
        });
    }

    public bool IsPriority(string fileName) => _seed.Value.Priority.Contains(fileName);

    public void AcquireWorkerLease()
    {
        Directory.CreateDirectory(_root);
        _lease = new FileStream(Path.Combine(_root, "worker.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    public void Dispose() => _lease?.Dispose();

    private string CachePath(TdsWorkItem job, string hash) =>
        Path.Combine(_root, "cache", job.CompanyId.ToString("N"), job.RequestedBy.ToString("N"), hash + ".json");

    public TdsDocumentData? Read(TdsWorkItem job, string hash)
    {
        var path = CachePath(job, hash);
        try { return Load<TdsDocumentData>(path); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { throw new TdsProcessingException("checkpoint_unavailable"); }
        // Return a detached copy: validation and scope-specific classification may mutate it.
        return _seed.Value.Documents.TryGetValue(hash, out var data)
            ? JsonSerializer.Deserialize<TdsDocumentData>(JsonSerializer.SerializeToUtf8Bytes(data)) : null;
    }

    public void Save(TdsWorkItem job, string hash, TdsDocumentData data) =>
        Write(CachePath(job, hash), JsonSerializer.SerializeToUtf8Bytes(data));

    private string JobPath(Guid id, string extension) => Path.Combine(_root, "jobs", id.ToString("N") + extension);

    public IEnumerable<TdsSavedJob> Jobs()
    {
        var dir = Path.Combine(_root, "jobs");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").Select(Load<TdsSavedJob>).ToArray() : [];
    }

    public void SaveJob(TdsWorkItem work, TdsJobDto state) =>
        Write(JobPath(work.JobId, ".json"), JsonSerializer.SerializeToUtf8Bytes(new TdsSavedJob(work, state)));

    public void SaveExcel(Guid id, byte[] excel) => Write(JobPath(id, ".xlsx"), excel);
    public void SavePaused(TdsWorkItem job, TdsPausedBatch batch) =>
        Write(JobPath(job.JobId, ".pause"), JsonSerializer.SerializeToUtf8Bytes(batch));
    public TdsPausedBatch? ReadPaused(TdsWorkItem job)
    {
        var path = JobPath(job.JobId, ".pause");
        return File.Exists(path) ? Load<TdsPausedBatch>(path) : null;
    }
    public byte[] ReadExcel(Guid id) => File.ReadAllBytes(JobPath(id, ".xlsx"));
    public void Remove(Guid id)
    {
        File.Delete(JobPath(id, ".xlsx"));
        File.Delete(JobPath(id, ".pause"));
        File.Delete(JobPath(id, ".json"));
    }

    private static T Load<T>(string path)
    {
        using var file = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(file) ?? throw new InvalidDataException("Empty TDS checkpoint.");
    }

    private static void Write(string path, byte[] data)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new TdsProcessingException("checkpoint_unavailable"); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
