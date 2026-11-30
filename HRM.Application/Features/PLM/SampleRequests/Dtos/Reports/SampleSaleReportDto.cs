using HRM.Application.Features.PLM.SampleRequests.Dtos.SampleTrials;

namespace HRM.Application.Features.PLM.SampleRequests.Dtos.Reports;

public sealed class SampleSaleReportDto
{
    public DateTime ResultsAsOf { get; init; }
    public string Scope { get; init; } = "personal";
    public SampleSaleReportCounts Totals { get; init; } = new();
    public IReadOnlyList<SampleSaleReportEmployee> Employees { get; init; } = [];
    public IReadOnlyList<SampleSaleReportGroup> Groups { get; init; } = [];
    public IReadOnlyList<SampleSaleReportOwner> Owners { get; init; } = [];
}
public sealed record SampleSaleReportGroup(Guid Id, string Name);
public sealed record SampleSaleReportOwner(Guid Id, string Name, Guid[] GroupIds);
public sealed record SampleSaleReportEmployee(Guid EmployeeId, string EmployeeName, SampleSaleReportCounts Counts);
public sealed class SampleSaleReportCounts
{
    public IReadOnlyDictionary<string, int> Period { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, int> Current { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, int> Feedback { get; init; } = new Dictionary<string, int>();
}
public sealed class SampleSaleReportDetailDto
{
    public SampleRequestSampleTrialReportDto? WorkItem { get; set; }
    public Guid SampleRequestId { get; init; }
    public string RequestCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string? ColourCode { get; init; }
    public string CustomerName { get; init; } = "";
    public string EmployeeName { get; set; } = "";
    public string Status { get; init; } = "";
    public int DeliveryCount { get; set; }
    public int ResponseCount { get; set; }
    public DateTime? LatestContactAt { get; set; }
    public string? LatestContactNote { get; set; }
}
