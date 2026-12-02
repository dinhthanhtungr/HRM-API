using System.Text.Json;
using HRM.Application.Features.PLM.Manufacturing.Services.Audit;
using HRM.Domain.Entities.ManufacturingSchema;
using Xunit;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed class MfgAuditActivityProjectionTests
{
    [Fact]
    public void DefaultNewStatusIsNotDisplayedAsAnExtraBusinessChangeOnCreation()
    {
        var row = Row("Created", null, new { Status = "New" }); row.EntityType = nameof(MfgProductionOrder);
        var data = Project(row);
        Assert.Equal("created", data.Kind);
        Assert.Equal(0, data.ChangeCount);
    }

    [Fact]
    public void CreatedScheduleHasOneGroupAndInitialValues_NotRepeatedAddActions()
    {
        var schedule = Row("Created", null, new { Status = "Scheduling", Note = "Machine instruction", StepOfProduct = 1 });
        schedule.EntityType = "SchedualMfg";
        var data = Project(schedule);
        Assert.Equal("schedule-created", data.Kind);
        Assert.Equal(3, data.ChangeCount);
        Assert.Single(data.Changes.Select(x => x.Group).Distinct());
        Assert.All(data.Changes, x => { Assert.Equal("initial", x.Kind); Assert.Equal("SchedualMfg", x.Target); });
    }

    [Fact]
    public void DuplicateInitialScheduleStatusIsOmittedWhenOrderAlreadyShowsTheSameTransition()
    {
        var schedule = Row("Created", null, new { Status = "Scheduling", StepOfProduct = 1 }); schedule.EntityType = "SchedualMfg";
        var order = Row("Updated", new { Status = "FormulaSuccess" }, new { Status = "Scheduling" }); order.EntityType = nameof(MfgProductionOrder);
        var data = Project(schedule, order);
        Assert.Equal(2, data.ChangeCount);
        Assert.Single(data.Changes, x => x.Field == "Status");
        Assert.Contains(data.Changes, x => x.Target == nameof(MfgProductionOrder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormulaSelectionDoesNotClaimUnknownHistoryIsTheFirstSelection(bool hasPrevious)
    {
        var previous = Guid.NewGuid(); var selected = Guid.NewGuid();
        var open = Row("Created", null, new { ManufacturingFormulaId = selected });
        open.EntityType = nameof(ProductionSelectVersion); open.ManufacturingFormulaId = selected;
        var closed = Row("Updated", new { ValidTo = (DateTime?)null }, new { ValidTo = DateTime.UtcNow });
        closed.EntityType = nameof(ProductionSelectVersion); closed.ManufacturingFormulaId = previous;
        var data = MfgAuditActivityProjector.Project(hasPrevious ? [closed, open] : [open], "Employee",
            new Dictionary<Guid, string> { [previous] = "VA_OLD", [selected] = "VA_NEW" }, true);
        var change = Assert.Single(data.Changes);
        Assert.Equal(hasPrevious ? "changed" : "selected", change.Kind);
        Assert.Equal("FormulaSelection", change.Field);
        Assert.Equal("VA_NEW", change.After!.Value.GetString());
        Assert.Equal(hasPrevious, change.BeforeKnown);
    }

    [Fact]
    public void OnlyBusinessChangesAreReturned_WithoutUsernameOrIds()
    {
        var row = Row("Updated", new { Quantity = .01m, LineNo = 1, UnitPrice = 99 }, new { Quantity = .02m, LineNo = 2, UnitPrice = 199 });
        var data = Project(row);
        var change = Assert.Single(data.Changes);
        Assert.Equal("Quantity", change.Field);
        Assert.Equal("NVL_001", change.Target);
        Assert.Equal("Nguyễn Văn An", data.EmployeeFullName);
        Assert.DoesNotContain("account-not-for-display", JsonSerializer.Serialize(data));
        Assert.DoesNotContain("UnitPrice", JsonSerializer.Serialize(data));
    }

    [Theory]
    [InlineData(.1, .2, 1)]
    [InlineData(.1, .1, 0)]
    public void ReplacedRowsAreComparedAsOneEdit_WhenFullIdentityIsKnown(double before, double after, int count)
    {
        var removed = Row("Updated", new { IsActive = true }, new { IsActive = false });
        removed.Metadata = Snapshot(before, false);
        var added = Row("Created", null, State(after));
        var result = Project(removed, added);
        Assert.Equal(count, result.ChangeCount);
        if (count > 0) Assert.Equal("changed", Assert.Single(result.Changes).Kind);
    }

    [Theory]
    [InlineData(1, "A", 3, "A")]
    [InlineData(1, "A", 1, "B")]
    public void GoodDefectiveAndDifferentLotsAreNeverMerged(int oldType, string oldLot, int newType, string newLot)
    {
        var removed = Row("Updated", new { IsActive = true }, new { IsActive = false });
        removed.Metadata = Snapshot(.1, false, oldType, oldLot);
        var added = Row("Created", null, State(.2, true, newType, newLot));
        var result = Project(removed, added);
        Assert.Equal(2, result.ChangeCount);
        Assert.Contains(result.Changes, x => x.Kind == "removed");
        Assert.Contains(result.Changes, x => x.Kind == "added");
    }

    [Fact]
    public void AmbiguousDuplicateLinesAreNotPairedOrSummed()
    {
        var first = Row("Updated", new { IsActive = true }, new { IsActive = false }); first.Metadata = Snapshot(.1, false);
        var second = Row("Updated", new { IsActive = true }, new { IsActive = false }); second.Metadata = Snapshot(.2, false);
        var result = Project(first, second, Row("Created", null, State(.3)), Row("Created", null, State(.4)));
        Assert.Equal(4, result.ChangeCount);
    }

    [Fact]
    public void HistoricalMissingQuantityIsUnknown_NotZeroOrInvented()
    {
        var removed = Row("Updated", new { IsActive = true }, new { IsActive = false });
        var result = Project(removed, Row("Created", null, State(.2)));
        var change = Assert.Single(result.Changes, x => x.Kind == "removed");
        Assert.False(change.BeforeKnown);
        Assert.Null(change.Before);
    }

    [Theory]
    [InlineData("View", "pdf-view")]
    [InlineData("Download", "pdf-download")]
    [InlineData("Print", "pdf-print")]
    public void PdfIntentAndAutomaticallyFilledLotsHaveOneActivity(string intent, string expected)
    {
        var row = Row("Updated", new { LotNo = "" }, new { LotNo = "FIFO-LOT" });
        var pdf = Row("PdfGenerated", null, null);
        pdf.EntityType = "ManufacturingOrderPdf";
        pdf.Metadata = JsonSerializer.SerializeToDocument(new { Intent = intent, Va = "VA001" });
        var result = Project(row, pdf);
        Assert.Equal(expected, result.Kind);
        Assert.Equal(1, result.AutomaticLotCount);
        Assert.Equal("VA001", result.FormulaCode);
    }

    [Fact]
    public void MultipleSavesOfSameRecordShowFirstBeforeAndFinalAfter()
    {
        var first = Row("Updated", new { Quantity = .1 }, new { Quantity = .2 });
        var second = Row("Updated", new { Quantity = .2 }, new { Quantity = .3 });
        second.RecordId = first.RecordId;
        var change = Assert.Single(Project(first, second).Changes);
        Assert.Equal(.1m, change.Before!.Value.GetDecimal());
        Assert.Equal(.3m, change.After!.Value.GetDecimal());
    }

    [Fact]
    public void ReplacingAnItemInPlaceUsesItsCodes_NotGuidValues()
    {
        var before = JsonSerializer.SerializeToElement(State(.1));
        var after = before.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        after["MaterialId"] = JsonSerializer.SerializeToElement(Guid.NewGuid());
        after["MaterialExternalIdSnapshot"] = JsonSerializer.SerializeToElement("NVL_NEW");
        var row = Row("Updated", new { MaterialId = Item }, new { MaterialId = Guid.NewGuid() });
        row.Metadata = JsonSerializer.SerializeToDocument(new { BusinessBefore = before, BusinessAfter = after });
        var change = Assert.Single(Project(row).Changes);
        Assert.Equal("Item", change.Field);
        Assert.Equal("NVL_001", change.Before!.Value.GetString());
        Assert.Equal("NVL_NEW", change.After!.Value.GetString());
    }

    [Fact]
    public void LongNotesStaySmallInListAndAreOnlyReturnedInFullByDetail()
    {
        var row = Row("Updated", new { Note = "Before" }, new { Note = new string('A', 20000) });
        var summary = MfgAuditActivityProjector.Project([row], "Employee", new Dictionary<Guid, string>(), false);
        Assert.True(summary.HasMoreDetails);
        Assert.Equal(1, summary.ChangeCount);
        Assert.True(summary.Changes[0].After!.Value.GetString()!.Length <= 120);
        Assert.Equal(20000, Project(row).Changes[0].After!.Value.GetString()!.Length);
    }

    [Fact]
    public void GeneratedPlpuNoteNoiseDoesNotDuplicateMaterialChanges()
    {
        var row = Row("Updated", new { PlpuNote = "[[AUTO_PLPU_NOTE]]\nOld auto\n[[/AUTO_PLPU_NOTE]]\nManual" },
            new { PlpuNote = "[[AUTO_PLPU_NOTE]]\nNew auto\n[[/AUTO_PLPU_NOTE]]\nManual" });
        Assert.Equal(0, Project(row).ChangeCount);
        var pdf = Row("PdfGenerated", null, null);
        Assert.Equal("pdf-generated", Project(pdf).Kind);
    }

    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid Category = Guid.NewGuid();
    private static object State(double quantity, bool active = true, int type = 0, string lot = "A") => new {
        MaterialId = type is 0 or 2 ? Item : (Guid?)null, ProductId = type is 1 or 3 ? Item : (Guid?)null,
        CategoryId = Category, itemType = type, LotNo = lot, Quantity = quantity, IsActive = active, MaterialExternalIdSnapshot = "NVL_001" };
    private static JsonDocument Snapshot(double quantity, bool active, int type = 0, string lot = "A") => JsonSerializer.SerializeToDocument(new {
        BusinessBefore = State(quantity, true, type, lot), BusinessAfter = State(quantity, active, type, lot) });
    private static MfgAuditLog Row(string action, object? before, object? after) => new() {
        Id = Guid.CreateVersion7(), RecordId = Guid.NewGuid(), Action = action, EntityType = nameof(ManufacturingFormulaMaterial),
        PerformedBy = Guid.NewGuid(), ActorAccountSnapshot = "account-not-for-display", PerformedAtUtc = DateTime.UtcNow,
        OldValues = before is null ? null : JsonSerializer.SerializeToDocument(before), NewValues = after is null ? null : JsonSerializer.SerializeToDocument(after),
        Metadata = JsonSerializer.SerializeToDocument(new { MaterialExternalIdSnapshot = "NVL_001", itemType = 0, LotNo = "A" }) };
    private static HRM.Application.Features.PLM.Manufacturing.Dtos.MfgAuditActivityDto Project(params MfgAuditLog[] rows)
        => MfgAuditActivityProjector.Project(rows, "Nguyễn Văn An", new Dictionary<Guid, string>(), true);
}
