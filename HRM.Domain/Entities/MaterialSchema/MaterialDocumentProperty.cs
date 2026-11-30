namespace HRM.Domain.Entities.MaterialSchema;

/// <summary>Một dòng thông số công bố, kể cả khi nhiều dòng cùng ánh xạ tới một chỉ tiêu.</summary>
public sealed class MaterialDocumentProperty
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid MaterialDocumentRevisionId { get; set; }
    public int SourceRowNumber { get; set; }
    public Guid? EvaluationStandardId { get; set; }
    public required string OriginalName { get; set; }
    public string? OriginalValue { get; set; }
    public string? Unit { get; set; }
    public string? TestMethod { get; set; }
    public string? Conditions { get; set; }
    public string? SourceLocation { get; set; }
    public string? Evidence { get; set; }
}
