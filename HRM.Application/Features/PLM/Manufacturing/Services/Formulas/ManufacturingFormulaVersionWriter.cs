using HRM.Domain.Entities.ManufacturingSchema;

namespace HRM.Application.Features.PLM.Manufacturing.Services.Formulas;

internal static class ManufacturingFormulaVersionWriter
{
    /// <summary>Legacy Upsert snapshot vật tư trước sửa, không phải công thức sau sửa.</summary>
    public static ManufacturingFormulaVersion SnapshotBeforeEdit(
        ManufacturingFormula formula,
        DateTime now,
        string? note,
        Guid? changedBy = null,
        string? changedByAccount = null,
        IReadOnlyCollection<ManufacturingFormulaVersionItem>? previousItems = null,
        bool updateFormulaName = true
    )
    {
        var versionNo = formula.ManufacturingFormulaVersions.Select(x => x.VersionNo).DefaultIfEmpty().Max() + 1;
        if (updateFormulaName) formula.Name = $"F{versionNo:D3}";
        foreach (var old in formula.ManufacturingFormulaVersions.Where(x => x.EffectiveTo == null))
        {
            old.EffectiveTo = now;
        }

        var snapshot = new ManufacturingFormulaVersion

        {

            ManufacturingFormulaVersionId = Guid.CreateVersion7(),

            ManufacturingFormulaId = formula.ManufacturingFormulaId,

            VersionNo = versionNo,

            Status = formula.Status,

            EffectiveFrom = now,

            Note = note ?? formula.Note,
            ChangedBy = changedBy,
            ChangedByAccountSnapshot = changedByAccount

        };
        snapshot.Items = (previousItems ?? CaptureItems(formula)).ToList();
        foreach (var item in snapshot.Items)
            item.ManufacturingFormulaVersionId = snapshot.ManufacturingFormulaVersionId;
        formula.ManufacturingFormulaVersions.Add(snapshot);
        return snapshot;
    }

    public static IReadOnlyCollection<ManufacturingFormulaVersionItem> CaptureItems(ManufacturingFormula formula)
        => formula.ManufacturingFormulaMaterials.Where(x => x.IsActive).OrderBy(x => x.LineNo == 0 ? int.MaxValue : x.LineNo)
            .ThenBy(x => x.MaterialExternalIdSnapshot)
            .Select(x => new ManufacturingFormulaVersionItem
        {
            ManufacturingFormulaVersionItemId = Guid.CreateVersion7(),
            LineNo = x.LineNo,
            MaterialId = x.MaterialId,
            CategoryId = x.CategoryId,
            ProductId = x.ProductId,
            itemType = x.itemType,

            Quantity = x.Quantity,
            UnitPrice = x.UnitPrice,
            TotalPrice = x.TotalPrice,
            MaterialNameSnapshot = x.MaterialNameSnapshot ?? string.Empty,
            MaterialExternalIdSnapshot = x.MaterialExternalIdSnapshot ?? string.Empty,
            Unit = x.Unit ?? string.Empty
        })
            .ToList();
}
