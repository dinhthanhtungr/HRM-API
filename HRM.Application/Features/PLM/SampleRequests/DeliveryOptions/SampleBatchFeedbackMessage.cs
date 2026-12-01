namespace HRM.Application.Features.PLM.SampleRequests.DeliveryOptions;

internal static class SampleBatchFeedbackMessage
{
    internal static string Build(IEnumerable<(string? Code, bool Approved)> feedback)
    {
        var approved = feedback.Where(row => row.Approved).ToArray();
        if (approved.Length == 0) return "Chưa có mẫu đạt trong đợt này.";
        var codes = approved.Select(row => row.Code?.Trim())
            .OfType<string>().Where(code => code.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return codes.Length == 0
            ? "Đã ghi nhận mẫu đạt. Xem mã mẫu trong hồ sơ."
            : "Mẫu đạt: " + string.Join(", ", codes) + ".";
    }
}
