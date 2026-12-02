namespace HRM.Application.Features.Timeline.Dtos;

public sealed record ProductionOperationStageDto(string Key, string State);
public sealed record ProductionProgressSummaryDto(int MfgCount, IReadOnlyList<ProductionOperationStageDto> Stages, bool HasWarning);
public sealed record ProductionProgressReportDto(long Id, string FormulaCode, DateTime ReportedAt,
    Guid OperatorId, string OperatorName, string? MachineId, short ShiftId, decimal? QuantityKg)
{
    public string Scope => "Formula";
}
public sealed record ProductionProgressMfgDto(Guid Id, string Code, string Status,
    IReadOnlyList<ProductionOperationStageDto> Stages, bool HasWarning,
    IReadOnlyList<ProductionProgressReportDto> Reports);
public sealed record SaleOrderProductionProgressDto(Guid OrderId, Guid DetailId,
    IReadOnlyList<ProductionProgressMfgDto> Orders, bool ReportsLimited);
