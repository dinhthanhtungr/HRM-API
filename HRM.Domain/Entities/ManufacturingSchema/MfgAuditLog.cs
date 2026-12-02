using System.Text.Json;

namespace HRM.Domain.Entities.ManufacturingSchema;

/// <summary>Append-only history; timestamps are UTC and actor identity is server-owned.</summary>
public sealed class MfgAuditLog
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid CompanyId { get; set; }
    public Guid MfgProductionOrderId { get; set; }
    public Guid? ManufacturingFormulaId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid RecordId { get; set; }
    public Guid? PerformedBy { get; set; }
    public string? ActorAccountSnapshot { get; set; }
    public DateTime PerformedAtUtc { get; set; }
    public Guid CorrelationId { get; set; }
    public JsonDocument? OldValues { get; set; }
    public JsonDocument? NewValues { get; set; }
    public JsonDocument? Metadata { get; set; }
}
