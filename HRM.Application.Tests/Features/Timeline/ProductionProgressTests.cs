using System.Reflection;
using HRM.Application.Commons.Authorization;
using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Persistence.Timeline;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.Timeline.Queries.GetSaleOrderProductionProgress;
using HRM.Application.Features.Timeline.Dtos;
using HRM.Application.Features.Timeline.Services;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.AuditSchema;
using HRM.Domain.Entities.HrSchema;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Entities.OrderSchema;
using HRM.Domain.Entities.ShiftReportSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Tests.Features.Timeline;

public sealed class ProductionProgressTests
{
    [Theory]
    [InlineData("Developer", true)]
    [InlineData("PLPUUser", false)]
    [InlineData("LabUser", false)]
    [InlineData("President", false)]
    public async Task ParentTimelineKeepsNormalStatusButMasksTechnicalSummary(string role, bool allowed)
    {
        var f = new Fixture();
        f.User.Roles = [role];
        f.Detail.Product = new HRM.Domain.Entities.SampleRequestSchema.Product { ProductId = f.Detail.ProductId,
            CompanyId = f.Company, IsActive = true, Name = "Product", ColourCode = "COLOR" };
        f.Store.Seed(nameof(ITimelineDbContext.MfgProductionOrders), f.Mfg);
        var visibility = DispatchProxy.Create<ICustomerVisibilityService, ScopeProxy>();
        var scope = (ScopeProxy)(object)visibility;
        scope.Customer = f.Order.CustomerId;
        scope.Scope = f.Scope.Scope;
        var handler = new HRM.Application.Features.Timeline.Queries.GetSaleOrderTimelineDetail.GetSaleOrderTimelineDetailQueryHandler(f.Db, visibility, f.User);
        var result = await handler.Handle(new() { Id = f.Order.MerchandiseOrderId }, default);
        var row = Assert.Single(result.Items);
        Assert.Equal("Running", row.CurrentMfgStatus);
        Assert.Equal(allowed, row.ProductionProgress is not null);
    }

    [Theory]
    [InlineData("Developer", true)]
    [InlineData("President", false)]
    [InlineData("Admin", false)]
    [InlineData("PLPUUser", false)]
    [InlineData("LabUser", false)]
    [InlineData("SaleUser", false)]
    public void TechnicalProgressIsDeveloperOnly(string role, bool allowed)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = [role] };
        Assert.Equal(allowed, ProductionProgressAccess.CanView(user));
        user.IsAuthenticated = false;
        Assert.False(ProductionProgressAccess.CanView(user));
    }

    [Theory]
    [InlineData("PLPUUser")]
    [InlineData("LabUser")]
    [InlineData("President")]
    [InlineData("SaleUser")]
    public async Task NonDeveloperCannotReadDetailEvenByCallingApiDirectly(string role)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = [role] };
        var result = await new GetSaleOrderProductionProgressQueryHandler(null!, null!, user, null!)
            .Handle(new(Guid.NewGuid(), Guid.NewGuid()), default);
        Assert.False(result.Success);
    }
    [Fact]
    public void ReportHeaderProjectsMachineCodeAsTextBeforeNpgsqlMaterialization()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql().Options);
        var sql = ProductionProgressReportReader.Headers(db, Guid.NewGuid(), ["VA-test"])
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ShiftReportForAllId).Take(101).ToQueryString();
        Assert.Contains("machineid::text", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
        Assert.Contains("JOIN hr.\"Employees\"", sql);
        Assert.Contains("\"CompanyId\"", sql);
        Assert.Equal(typeof(string), typeof(ProductionProgressReportDto).GetProperty(nameof(ProductionProgressReportDto.MachineId))!.PropertyType);
    }
    [Theory]
    [InlineData("Running", "NotRecorded", "NotRecorded", "Current", "NotRecorded")]
    [InlineData("Weighted", "Complete", "NotRecorded", "NotRecorded", "NotRecorded")]
    [InlineData("Mixing", "NotRecorded", "Current", "NotRecorded", "NotRecorded")]
    [InlineData("Reported", "NotRecorded", "NotRecorded", "NotRecorded", "Complete")]
    [InlineData("Done", "NotRecorded", "NotRecorded", "NotRecorded", "NotRecorded")]
    [InlineData("QCFail", "NotRecorded", "NotRecorded", "NotRecorded", "NotRecorded")]
    public void LaterStatusesDoNotInventEarlierCompletion(string status, string a, string b, string c, string d)
        => Assert.Equal(new[] { a, b, c, d }, ProductionProgressRules.Stages(status, []).Select(x => x.State));

    [Fact]
    public void RestartAndOldStartedEventsAreNotMislabelledAsCurrent()
    {
        var id = Guid.NewGuid(); var now = DateTime.UtcNow;
        var events = new[] { new ProductionProgressStatus(id, "Weighted", now.AddHours(-2)), new ProductionProgressStatus(id, "Weighting", now.AddHours(-1)) };
        Assert.Equal("Current", ProductionProgressRules.Stages("Weighting", events)[0].State);
        Assert.Equal("Recorded", ProductionProgressRules.Stages("Done", events)[0].State);
        var summary = ProductionProgressRules.Summarize([(id, "Weighted"), (Guid.NewGuid(), "New")], []);
        Assert.Equal("Partial", summary.Stages[0].State);
        Assert.True(ProductionProgressRules.Summarize([(id, "QCFail")], []).HasWarning);
    }

    [Theory]
    [InlineData("ok", true)]
    [InlineData("foreign-order", false)]
    [InlineData("ownership", false)]
    [InlineData("inactive", false)]
    [InlineData("wrong-detail", false)]
    [InlineData("anonymous", false)]
    [InlineData("foreign-log", true)]
    public async Task DetailHonorsCompanyRecordScopeAndDoesNotUseEventAuthorAsOperator(string scenario, bool success)
    {
        var f = new Fixture();
        if (scenario == "foreign-order") f.Order.CompanyId = Guid.NewGuid();
        if (scenario == "ownership") f.Scope.Customer = Guid.NewGuid();
        if (scenario == "inactive") f.Detail.IsActive = false;
        if (scenario == "anonymous") f.User.IsAuthenticated = false;
        f.Store.Seed(nameof(ITimelineDbContext.EventLogs), new EventLog { SourceId = f.Mfg.MfgProductionOrderId, Status = "Mixed", EmployeeID = Guid.NewGuid(),
            CompanyId = scenario == "foreign-log" ? Guid.NewGuid() : f.Company, CreatedDate = DateTime.UtcNow });
        var result = await f.Handler.Handle(new(f.Order.MerchandiseOrderId, scenario == "wrong-detail" ? Guid.NewGuid() : f.Detail.MerchandiseOrderDetailId), default);
        Assert.Equal(success, result.Success);
        if (!success) { Assert.Null(result.Data); return; }
        var mfg = Assert.Single(result.Data!.Orders);
        Assert.Equal(scenario == "foreign-log" ? "NotRecorded" : "Complete", mfg.Stages[1].State);
        Assert.Empty(mfg.Reports); // An event has an author; it does not establish a production operator.
        Assert.Equal(0, f.Store.Saves);
    }

    [Theory]
    [InlineData("ok", true, 120)]
    [InlineData("foreign-operator", false, 0)]
    [InlineData("unselected", false, 0)]
    [InlineData("different-detail-code", true, -1)]
    [InlineData("unknown-weight", true, -1)]
    public async Task ReportsRequireSelectedFormulaAndOperatorCompanyAndMatchingDetailCode(string scenario, bool visible, int weight)
    {
        var f = new Fixture(); var formula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), CompanyId = f.Company, ExternalId = "VA-test" };
        f.Store.Seed(nameof(f.Db.ProductionSelectVersions), new ProductionSelectVersion { CompanyId = f.Company,
            MfgProductionOrderId = f.Mfg.MfgProductionOrderId, ManufacturingFormulaId = formula.ManufacturingFormulaId, ManufacturingFormula = formula,
            ValidFrom = scenario == "unselected" ? null : DateTime.UtcNow });
        var person = new Employee { EmployeeId = Guid.NewGuid(), CompanyId = scenario == "foreign-operator" ? Guid.NewGuid() : f.Company, FullName = "Actual operator" };
        f.Store.Seed(nameof(ITimelineDbContext.Employees), person);
        f.Store.Seed(nameof(f.Db.EndOfShiftReportForAlls), new EndOfShiftReportForAll { ShiftReportForAllId = 1,
            ExternalId = "VA-test", Operator = person.EmployeeId, CreatedAt = DateTime.UtcNow });
        f.Store.Seed(nameof(f.Db.EndOfShiftReportDetailForAlls), new EndOfShiftReportDetailForAll { ShiftReportDetailForAllId = 2,
            ShiftReportForAllId = 1, ExternalId = scenario == "different-detail-code" ? "VA-other" : "VA-test",
            WeightStockedKg = scenario == "unknown-weight" ? null : 120 });
        var result = await f.Handler.Handle(new(f.Order.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId), default);
        Assert.True(result.Success, result.Message);
        var reports = Assert.Single(result.Data!.Orders).Reports;
        if (!visible) { Assert.Empty(reports); return; }
        var report = Assert.Single(reports);
        Assert.Equal(person.EmployeeId, report.OperatorId);
        Assert.Equal("Actual operator", report.OperatorName);
        Assert.Equal("Formula", report.Scope);
        Assert.Equal(weight < 0 ? (decimal?)null : weight, report.QuantityKg);
    }

    public interface ICombined : ITimelineDbContext, IManufacturingDbContext { }
    [Fact]
    public async Task SharedFormulaReportsStayFormulaScopedAndReturnOnlyLatestFive()
    {
        var f = new Fixture(); var secondId = Guid.NewGuid();
        var formula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), CompanyId = f.Company, ExternalId = "VA-shared" };
        f.Store.Seed(nameof(f.Db.ProductionSelectVersions), new ProductionSelectVersion { CompanyId = f.Company, MfgProductionOrderId = f.Mfg.MfgProductionOrderId,
            ManufacturingFormula = formula, ValidFrom = DateTime.UtcNow }, new ProductionSelectVersion { CompanyId = f.Company, MfgProductionOrderId = secondId,
            ManufacturingFormula = formula, ValidFrom = DateTime.UtcNow });
        var person = new Employee { EmployeeId = Guid.NewGuid(), CompanyId = f.Company, FullName = "Operator" };
        f.Store.Seed(nameof(ITimelineDbContext.Employees), person);
        f.Store.Seed<EndOfShiftReportForAll>(nameof(f.Db.EndOfShiftReportForAlls), Enumerable.Range(1, 6).Select(i => new EndOfShiftReportForAll {
            ShiftReportForAllId = i, ExternalId = formula.ExternalId, Operator = person.EmployeeId, CreatedAt = new DateTime(2026, 12, 1).AddMinutes(i) }).ToArray());
        var result = await ProductionProgressReportReader.ReadAsync(f.Db, f.Company, [f.Mfg.MfgProductionOrderId, secondId], default);
        Assert.True(result.Limited);
        Assert.Equal(5, result.ByMfg[f.Mfg.MfgProductionOrderId].Count);
        Assert.Equal(result.ByMfg[f.Mfg.MfgProductionOrderId].Select(x => x.Id), result.ByMfg[secondId].Select(x => x.Id));
        Assert.All(result.ByMfg[secondId], x => Assert.Equal("Formula", x.Scope));
    }

    private sealed class Fixture
    {
        public ProductionOrderCreationTests.TestUser User { get; } = new() { Roles = [ApplicationRoles.Developer] };
        public Guid Company => User.CompanyId!.Value;
        public ICombined Db { get; }
        public ProductionOrderTestStore Store { get; }
        public ScopeProxy Scope { get; }
        public MerchandiseOrder Order { get; }
        public MerchandiseOrderDetail Detail { get; }
        public MfgProductionOrder Mfg { get; }
        public GetSaleOrderProductionProgressQueryHandler Handler { get; }
        public Fixture()
        {
            var (db, store) = ProductionOrderTestStore.CreateContext<ICombined>(); Db = db; Store = store;
            Order = new() { MerchandiseOrderId = Guid.NewGuid(), CustomerId = Guid.NewGuid(), CompanyId = Company, IsActive = true };
            Detail = new() { MerchandiseOrderDetailId = Guid.NewGuid(), MerchandiseOrderId = Order.MerchandiseOrderId, MerchandiseOrder = Order, IsActive = true };
            Mfg = new() { MfgProductionOrderId = Guid.NewGuid(), CompanyId = Company, IsActive = true, Status = "Running", ExternalId = "MFG-test" };
            Store.Seed(nameof(ITimelineDbContext.MerchandiseOrders), Order);
            Store.Seed(nameof(ITimelineDbContext.MerchandiseOrderDetails), Detail);
            Store.Seed(nameof(ITimelineDbContext.MfgOrderPOs), new MfgOrderPO { IsActive = true, MerchandiseOrderDetailId = Detail.MerchandiseOrderDetailId,
                MfgProductionOrderId = Mfg.MfgProductionOrderId, ProductionOrder = Mfg, Detail = Detail });
            var visibility = DispatchProxy.Create<ICustomerVisibilityService, ScopeProxy>(); Scope = (ScopeProxy)(object)visibility;
            Scope.Customer = Order.CustomerId;
            Scope.Scope = new(Company, User.EmployeeId!.Value, false, false, new HashSet<Guid>(), new HashSet<Guid>(), DateTime.UtcNow);
            Handler = new(Db, Db, User, visibility);
        }
    }
    public class ScopeProxy : DispatchProxy
    {
        public Guid Customer { get; set; }
        public ViewerScope Scope { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "BuildReadScopeAsync" => Task.FromResult(Scope),
            "ApplyMerchandiseOrderVisibility" => ((IQueryable<MerchandiseOrder>)args![0]!).Where(x => x.CustomerId == Customer),
            _ => throw new NotSupportedException(method.Name)
        };
    }
}
