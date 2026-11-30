namespace HRM.Domain.Entities.MaterialSchema;

/// <summary>Phiên bản tài liệu nguồn đã đối chiếu với một nguyên vật liệu.</summary>
public sealed class MaterialDocumentRevision
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid MaterialId { get; set; }
    public required string DocumentType { get; set; }
    public required string FileName { get; set; }
    public required string Sha256 { get; set; }
    public Guid? SourceAttachmentId { get; set; }
    public string? Manufacturer { get; set; }
    public string? ProductName { get; set; }
    public string? ProductCode { get; set; }
    public string? Revision { get; set; }
    public string? IssueDateOriginal { get; set; }
    public string? Language { get; set; }
    public Guid ConfirmedByEmployeeId { get; set; }
    public DateTimeOffset ConfirmedAt { get; set; }
    public ICollection<MaterialDocumentProperty> Properties { get; } = new List<MaterialDocumentProperty>();
}
