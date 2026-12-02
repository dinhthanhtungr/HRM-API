using HRM.Application.Abstractions.Documents;
using HRM.Application.Abstractions.Persistence.DevAndQA;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.DevAndQA.IQC.Dtos.Evaluations;
using HRM.Application.Features.DevAndQA.IQC.Queries.ExportComparisonExcel;
using HRM.Application.Features.DevAndQA.LabTests.Services.Basic;
using HRM.Application.Features.DevAndQA.Shared.Evaluations;
using HRM.Application.Features.DevAndQA.Shared.Evaluations.Services;
using HRM.Application.Tests.Features.DevAndQA.IQC;
using HRM.Domain.Entities.DevandqaSchema;
using HRM.Domain.Entities.WarehouseSchema;
using HRM.Domain.Enums.Devandqa;

namespace HRM.Application.Tests.Features.DevAndQA;

public sealed class ComparisonExcelTests
{
    [Fact]
    public async Task ExportsMixedSourcesInRequestedOrderWithoutSaving()
    {
        var f = Fixture();
        var standard = Guid.NewGuid();
        var lab = new LabTest
        {
            Id = Guid.NewGuid(), CompanyId = f.User.CompanyId!.Value, Code = "NVL_TEST_00001",
            SampleName = "Free sample", TestDate = new(2026, 12, 1), WeightKg = 5,
            Results = [new() { Id = Guid.NewGuid(), EvaluationStandardId = standard, CriterionCode = "DENSITY",
                CriterionName = "Tỷ trọng", DataType = EvaluationDataType.Decimal, Value = "0.9", SortOrder = 1 }]
        };
        f.Store.Seed("LabTests", lab);
        var detail = new WarehouseVoucherDetail
        {
            VoucherDetailId = 7, ProductCode = "NVL_NH_605", ProductName = "Warehouse sample", QtyKg = 50, UnitName = "kg",
            Voucher = new() { CompanyId = f.User.CompanyId.Value }
        };
        var qc = new QCInputByQC { QCInputByQCId = Guid.NewGuid(), VoucherDetailId = 7,
            WarehouseVoucherDetail = detail, CreatedDate = new(2026, 11, 17) };
        var evaluation = new IqcInspectionEvaluation
        {
            Id = Guid.NewGuid(), QCInputByQCId = qc.QCInputByQCId, QCInputByQC = qc,
            Results = [new() { Id = Guid.NewGuid(), EvaluationStandardId = standard, CriterionCode = "DENSITY",
                CriterionName = "Old density", HasConfigurationSnapshot = true, DataType = EvaluationDataType.Decimal,
                Value = "1.2", SortOrder = 1 }]
        };
        f.Store.Seed("WarehouseVoucherDetails", detail);
        f.Store.Seed("QCInputByQCs", qc);
        f.Store.Seed("IqcInspectionEvaluations", evaluation);
        var result = await f.Handler.Handle(new([new("Warehouse", "7"), new("LabTest", lab.Id.ToString())]), default);
        Assert.Equal("NH_605", f.Renderer.Columns[0].ProductCode);
        Assert.Equal(50, f.Renderer.Columns[0].Weight);
        Assert.Equal("1.2", Assert.Single(f.Renderer.Columns[0].Evaluation.Results).Value);
        Assert.Equal("TEST_00001", f.Renderer.Columns[1].ProductCode);
        Assert.Equal("0.9", Assert.Single(f.Renderer.Columns[1].Evaluation.Results).Value);
        Assert.Equal(0, f.Store.Saves);
        Assert.EndsWith(".xlsx", result.FileName);
    }

    [Theory]
    [InlineData("SaleUser", false, 403)]
    [InlineData("QCUser", true, 404)]
    [InlineData("LabUser", true, 404)]
    public async Task RejectsForbiddenAndForeignLabWithoutRendering(string role, bool foreign, int status)
    {
        var f = Fixture(role);
        var lab = new LabTest { Id = Guid.NewGuid(), CompanyId = foreign ? Guid.NewGuid() : f.User.CompanyId!.Value };
        f.Store.Seed("LabTests", lab);
        var ex = await Assert.ThrowsAsync<EvaluationRequestException>(() =>
            f.Handler.Handle(new([new("LabTest", lab.Id.ToString())]), default));
        Assert.Equal(status, ex.StatusCode);
        Assert.Empty(f.Renderer.Columns);
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact]
    public async Task RejectsEmptyOversizedDuplicateInvalidAndUnsavedSelections()
    {
        var f = Fixture();
        IReadOnlyList<ComparisonExportSource>[] invalid = [[], Enumerable.Repeat(new ComparisonExportSource("Warehouse", "7"), 7).ToArray(),
            [new("Warehouse", "7"), new("Warehouse", "007")], [new("Other", "7")], [new("LabTest", "bad")]];
        foreach (var sources in invalid)
            Assert.Equal(400, (await Assert.ThrowsAsync<EvaluationRequestException>(() => f.Handler.Handle(new(sources), default))).StatusCode);
        var detail = new WarehouseVoucherDetail { VoucherDetailId = 7, Voucher = new() { CompanyId = f.User.CompanyId!.Value } };
        f.Store.Seed("WarehouseVoucherDetails", detail);
        Assert.Equal(409, (await Assert.ThrowsAsync<EvaluationRequestException>(() =>
            f.Handler.Handle(new([new("Warehouse", "7")]), default))).StatusCode);
        Assert.Empty(f.Renderer.Columns);
    }

    private sealed class CaptureRenderer : IIqcEvaluationExcelRenderer
    {
        public IReadOnlyList<IqcEvaluationExportColumn> Columns { get; private set; } = [];
        public byte[] Render(IReadOnlyList<IqcEvaluationExportColumn> columns) { Columns = columns; return [1]; }
    }

    private sealed record TestFixture(ExportComparisonExcelQueryHandler Handler, IqcTestStore Store,
        IqcWorkflowTests.User User, CaptureRenderer Renderer);

    private static TestFixture Fixture(string role = "QCUser")
    {
        var (db, store) = IqcTestStore.CreateContext<ILabTestDbContext>();
        var user = new IqcWorkflowTests.User { Roles = [role] };
        var permissions = new CurrentUserPermissionService(user);
        var access = new EvaluationAccessService(db, user, permissions);
        var services = new EvaluationServicesFixture(db, user, permissions, new());
        var renderer = new CaptureRenderer();
        return new(new(db, access, new BasicLabTestService(db, access, new()), services.Iqc, renderer), store, user, renderer);
    }
}
