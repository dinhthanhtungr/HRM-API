using HRM.Application.Features.Timeline.Dtos;

namespace HRM.Application.Features.Timeline.Services;

public sealed record ProductionProgressStatus(Guid MfgId, string Status, DateTime At);

/// <summary>Chỉ tô mốc có bằng chứng riêng, không suy cân/trộn hoàn tất từ Running hoặc Done.</summary>
public static class ProductionProgressRules
{
    public static IReadOnlyList<ProductionOperationStageDto> Stages(string currentStatus, IEnumerable<ProductionProgressStatus> events)
    {
        var history = events.OrderBy(x => x.At).Select(x => Normalize(x.Status)).ToList();
        var current = Normalize(currentStatus);
        var keys = new[] { "weighing", "mixing", "running", "reporting" };
        var starting = new[] { new[] { "weighting" }, new[] { "mixing" }, new[] { "started", "running" }, Array.Empty<string>() };
        var complete = new[] { new[] { "weighted" }, new[] { "mixed" }, new[] { "finished" }, new[] { "reported" } };
        return keys.Select((key, i) =>
        {
            // The current status overrides earlier completion when a stage is restarted.
            var latest = history.Where(x => starting[i].Contains(x) || complete[i].Contains(x)).LastOrDefault();
            if (starting[i].Contains(current) || complete[i].Contains(current)) latest = current;
            return new ProductionOperationStageDto(key, starting[i].Contains(current) ? "Current"
                : complete[i].Contains(latest) ? "Complete"
                : starting[i].Contains(latest) ? "Recorded" : "NotRecorded");
        }).ToArray();
    }

    public static bool HasWarning(string status) => Normalize(status) is "qcfail" or "canceled" or "cancelled" or "getback";
    public static ProductionProgressSummaryDto Summarize(IReadOnlyList<(Guid Id, string Status)> orders, IReadOnlyList<ProductionProgressStatus> events)
    {
        var all = orders.Select(x => Stages(x.Status, events.Where(e => e.MfgId == x.Id))).ToArray();
        var keys = new[] { "weighing", "mixing", "running", "reporting" };
        return new(orders.Count, keys.Select((key, i) => new ProductionOperationStageDto(key,
            all.Length > 0 && all.All(x => x[i].State == "Complete") ? "Complete"
                : all.Any(x => x[i].State == "Current") ? "Current"
                : all.Any(x => x[i].State is "Complete" or "Recorded") ? "Partial" : "NotRecorded")).ToArray(),
            orders.Any(x => HasWarning(x.Status)));
    }
    private static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant();
}
