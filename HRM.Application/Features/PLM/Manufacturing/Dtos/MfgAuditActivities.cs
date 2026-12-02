using System.Text.Json;

namespace HRM.Application.Features.PLM.Manufacturing.Dtos;

public sealed record MfgAuditChangeDto(string Kind, string Target, string Field,
    JsonElement? Before, JsonElement? After, bool BeforeKnown, bool AfterKnown,
    int? ItemType, string? Lot, string? Group = null);

public sealed record MfgAuditActivityDto(Guid Id, DateTime PerformedAtUtc, string? EmployeeFullName,
    bool IsSystem, string Kind, string? FormulaCode, int ChangeCount, int AutomaticLotCount,
    IReadOnlyList<MfgAuditChangeDto> Changes, bool HasMoreDetails = false);

public sealed record MfgAuditActivityPageDto(IReadOnlyList<MfgAuditActivityDto> Items, Guid? NextCursor);
