using System.Reflection;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestAdminSummary;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Domain.Entities.CompanySchema;
using HRM.Domain.Entities.CustomerSchema;
using HRM.Domain.Entities.HrSchema;
using HRM.Domain.Entities.InternalMailSchema;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.SampleRequests;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using MediatR;
using HRM.Application.Commons.Pagination;
using HRM.Application.Features.PLM.SampleRequests.Dtos.SampleTrials;
using HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestDailyWork;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleSaleReportTests(IsolatedGroupStoragePostgres postgres) : IClassFixture<IsolatedGroupStoragePostgres>
{
    [Theory]
    [InlineData("SaleUser", false, "sale")]
    [InlineData("SaleAdmin", false, "sale")]
    [InlineData("LabUser", false, "lab")]
    [InlineData("Leader", true, "sale")]
    [InlineData("Developer", false, "sale,lab")]
    [InlineData("President", false, "sale,lab")]
    public void AvailableViewsFollowAuthority(string role, bool team, string expected)
        => Assert.Equal(expected.Split(','), SampleSaleReportReader.Audiences(new User(Guid.NewGuid(), Guid.NewGuid(), role), team));

    [Theory]
    [InlineData("bad", false)]
    [InlineData("waitingSample", true)]
    [InlineData("responses", true)]
    public void RejectsUnsupportedMetrics(string metric, bool expected)
        => Assert.Equal(expected, new GetSampleSaleReportDetailsQuery { Metric = metric }.HasValidFilters());
    [PostgresGroupStorageFact]
    public async Task ScopeBatchFeedbackBacklogAndDrilldownStayConsistent()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        foreach (var type in new[] { typeof(Company), typeof(Employee), typeof(Group), typeof(MemberInGroup), typeof(Customer),
                     typeof(Product), typeof(Formula), typeof(FormulaVersion), typeof(InternalMessage), typeof(InternalConversation),
                     typeof(SampleRequest), typeof(SampleRequestSampleTrial), typeof(ProductPricingVersion), typeof(SampleRequestWorkflowEvent) })
            await SampleWorkDecisionPostgresTests.CreateTable(connection, db.Model.FindEntityType(type)!);
        async Task Insert<T>(Dictionary<string, object?> values) where T : class
            => await SampleWorkDecisionPostgresTests.Insert(connection, db.Model.FindEntityType(typeof(T))!, values);
        var company = Guid.NewGuid(); var sale = Guid.NewGuid(); var member = Guid.NewGuid(); var stranger = Guid.NewGuid();
        var customer = Guid.NewGuid(); var product = Guid.NewGuid(); var formula = Guid.NewGuid(); var group = Guid.NewGuid();
        var now = DateTime.Now.AddMinutes(-10); var first = new DateTime(now.Year, now.Month, 1); var old = first.AddDays(-2);
        foreach (var id in new[] { sale, member, stranger })
            await Insert<Employee>(new() { ["EmployeeId"] = id, ["CompanyId"] = company, ["IsActive"] = true, ["FullName"] = id == sale ? "Sale A" : id == member ? "Sale B" : "Other" });
        await Insert<Customer>(new() { ["CustomerId"] = customer, ["CompanyId"] = company, ["CustomerName"] = "Shared customer", ["ExternalId"] = "KH_TEST", ["IsActive"] = true });
        await Insert<Product>(new() { ["ProductId"] = product, ["CompanyId"] = company, ["Name"] = "Test product", ["IsActive"] = true });
        await Insert<Formula>(new() { ["FormulaId"] = formula, ["CompanyId"] = company, ["ProductId"] = product, ["Status"] = "Approved", ["IsActive"] = true });
        await Insert<Group>(new() { ["GroupId"] = group, ["CompanyId"] = company, ["GroupType"] = "CMR", ["Name"] = "Team A" });
        foreach (var id in new[] { sale, member })
            await Insert<MemberInGroup>(new() { ["MemberId"] = Guid.NewGuid(), ["GroupId"] = group, ["Profile"] = id, ["IsActive"] = true, ["IsAdmin"] = id == sale });
        var won = Guid.NewGuid(); var pending = Guid.NewGuid(); var colleague = Guid.NewGuid(); var other = Guid.NewGuid();
        foreach (var (id, owner, status, date, quoted) in new[] {
                     (won, sale, "Completed", old, (DateTime?)old), (pending, sale, "SampleSent", old, (DateTime?)null),
                     (colleague, member, "InProgress", first, (DateTime?)now), (other, stranger, "InProgress", first, (DateTime?)null) })
            await Insert<SampleRequest>(new() { ["SampleRequestId"] = id, ["CompanyId"] = company, ["ManagerBy"] = owner,
                ["CustomerId"] = customer, ["ProductId"] = product, ["FormulaId"] = formula, ["IsActive"] = true,
                ["Status"] = status, ["CreatedDate"] = date, ["SampleQuantity"] = 2d, ["RealPriceQuoteDate"] = quoted,
                ["ExternalId"] = id == won ? "TP_OLD" : "TP_" + id.ToString("N") });
        await Insert<SampleRequest>(new() { ["SampleRequestId"] = Guid.NewGuid(), ["CompanyId"] = Guid.NewGuid(), ["ManagerBy"] = sale,
            ["CustomerId"] = customer, ["ProductId"] = product, ["IsActive"] = true, ["Status"] = "InProgress", ["CreatedDate"] = first });
        async Task Event(Guid request, string type, DateTime date, Guid? trial = null, Guid? related = null, string? note = null, Guid? eventId = null)
            => await Insert<SampleRequestWorkflowEvent>(new() { ["Id"] = eventId ?? Guid.NewGuid(), ["CompanyId"] = company,
                ["SampleRequestId"] = request, ["EventType"] = type, ["RecordedAt"] = date, ["OccurredAt"] = date,
                ["SampleRequestSampleTrialId"] = trial, ["RelatedEventId"] = related, ["Note"] = note });
        var batch = Guid.NewGuid();
        await Event(won, "LegacyWorkTrackingIncluded", old);
        await Event(pending, "LegacyWorkTrackingIncluded", old);
        await Event(pending, "SampleRequestFollowUpStarted", old);
        await Event(won, "SampleOptionsBatchSent", old, eventId: batch);
        for (var i = 0; i < 3; i++)
        {
            var trial = Guid.NewGuid();
            await Insert<SampleRequestSampleTrial>(new() { ["SampleRequestSampleTrialId"] = trial, ["SampleRequestId"] = won,
                ["FormulaId"] = formula, ["SentDate"] = old, ["CreatedDate"] = old, ["CustomerReplyDate"] = now,
                ["DeliveredSampleQuantityKg"] = 2m, ["Status"] = i == 0 ? SampleTrialStatus.Approved : SampleTrialStatus.Failed,
                ["IsActive"] = true, ["TrialNo"] = i + 1 });
            await Event(won, "SampleSent", old, trial, batch);
            await Event(won, i == 0 ? "CustomerFeedbackRecorded" : "SampleOptionNotSelected", now, trial);
            if (i == 0) await Event(won, "SampleOptionFeedbackRecorded", now, trial, batch, "Approved");
        }
        await Event(won, "CustomerPriceAccepted", now); // No VU link: price feedback belongs to TP.
        await Insert<SampleRequestWorkflowEvent>(new() { ["Id"] = Guid.NewGuid(), ["CompanyId"] = Guid.NewGuid(),
            ["SampleRequestId"] = won, ["EventType"] = "CustomerPriceRejected", ["RecordedAt"] = now.AddMinutes(1), ["OccurredAt"] = now.AddMinutes(1) });
        var pendingTrial = Guid.NewGuid();
        await Insert<SampleRequestSampleTrial>(new() { ["SampleRequestSampleTrialId"] = pendingTrial, ["SampleRequestId"] = pending,
            ["FormulaId"] = formula, ["SentDate"] = old, ["CreatedDate"] = old, ["DeliveredSampleQuantityKg"] = 2m,
            ["Status"] = SampleTrialStatus.WaitingCustomerFeedback, ["IsActive"] = true });
        await Event(pending, "SampleOptionFollowUpRecorded", now, pendingTrial, note: "Waiting for customer test");
        var query = new GetSampleRequestAdminSummaryQuery { FromDate = DateOnly.FromDateTime(first), ToDate = DateOnly.FromDateTime(now), Audience = "sale" };
        var user = new User(company, sale, "SaleUser");
        var visibility = ReportVisibility.Create(user, []);
        var personal = await SampleSaleReportReader.ReadAsync(query, db, db, user, visibility, default);
        Assert.Equal(2, personal.Entries.Count);
        Assert.Equal(0, personal.Report.Totals.Period.GetValueOrDefault("created"));
        Assert.Equal(0, personal.Report.Totals.Period.GetValueOrDefault("deliveries"));
        Assert.Equal(2, personal.Report.Totals.Period["responses"]);
        Assert.Equal(1, personal.Report.Totals.Feedback["sampleAccepted"]);
        Assert.Equal(1, personal.Report.Totals.Feedback["priceAccepted"]);
        Assert.False(personal.Report.Totals.Feedback.ContainsKey("priceRejected"));
        Assert.False(personal.Report.Totals.Feedback.ContainsKey("sampleRejected"));
        Assert.Equal(1, personal.Report.Totals.Feedback["responded"]);
        Assert.Equal(1, personal.Report.Totals.Current["waitingSample"]);
        Assert.Equal(0, personal.Report.Totals.Current.GetValueOrDefault("waitingLab"));
        Assert.Equal(1, personal.Report.Totals.Period["contacts"]);
        Assert.Single(personal.Report.Owners);
        var legacyUrl = await new GetSampleRequestAdminSummaryQueryHandler(db, user, db, visibility).Handle(new()
        { FromDate = query.FromDate, ToDate = query.ToDate }, default);
        Assert.NotNull(legacyUrl.Sale);
        Assert.Empty(legacyUrl.Rows);
        Assert.Equal(new[] { "sale" }, legacyUrl.AvailableAudiences);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new GetSampleRequestAdminDetailsQueryHandler(user, null!, db, visibility, crm: db)
            .Handle(new() { FromDate = query.FromDate, ToDate = query.ToDate, Keyword = "TP" }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleActivityDetails.GetSampleActivityDetailsQueryHandler(db, db, user, visibility)
            .Handle(new() { FromDate = query.FromDate, ToDate = query.ToDate }, default));
        await Event(pending, "TrialSampleRequested", now.AddMinutes(1));
        var repeated = await SampleSaleReportReader.ReadAsync(query, db, db, user, visibility, default);
        Assert.Equal(1, repeated.Report.Totals.Current["waitingLab"]);
        Assert.Equal(1, repeated.Report.Totals.Current["waitingSample"]); // Earlier feedback remains outstanding.
        var leader = await SampleSaleReportReader.ReadAsync(query, db, db, user, ReportVisibility.Create(user, [group]), default);
        Assert.Equal(3, leader.Entries.Count);
        Assert.Equal(1, leader.Report.Totals.Current["waitingPrice"]);
        var executive = new User(company, sale, "President");
        var full = await SampleSaleReportReader.ReadAsync(query, db, db, executive, ReportVisibility.Create(executive, []), default);
        Assert.Equal(4, full.Entries.Count);
        Assert.Equal(new[] { "sale", "lab" }, SampleSaleReportReader.Audiences(executive));
        var forged = await SampleSaleReportReader.ReadAsync(new() { FromDate = query.FromDate, ToDate = query.ToDate,
            Audience = "sale", SaleEmployeeId = stranger }, db, db, user, visibility, default);
        Assert.Empty(forged.Entries);
        var forgedTeam = await SampleSaleReportReader.ReadAsync(new() { FromDate = query.FromDate, ToDate = query.ToDate,
            Audience = "sale", SaleGroupId = Guid.NewGuid() }, db, db, user, visibility, default);
        Assert.Empty(forgedTeam.Entries);
        var allPeriod = await SampleSaleReportReader.ReadAsync(new() { FromDate = DateOnly.FromDateTime(old), ToDate = query.ToDate, Audience = "sale" }, db, db, user, visibility, default);
        Assert.Equal(2, allPeriod.Report.Totals.Period["deliveries"]); // 3 options + one old standalone delivery = 2.
        var hydrated = new SampleRequestSampleTrialReportDto { SampleRequestId = won, SampleRequestExternalId = "TP_OLD" };
        var sender = ReportSender.Create([hydrated, new() { SampleRequestId = other }]);
        var details = await new GetSampleSaleReportDetailsQueryHandler(db, db, user, visibility, sender).Handle(new()
        { FromDate = query.FromDate, ToDate = query.ToDate, Metric = "responded", PageNumber = 1, PageSize = 1 }, default);
        Assert.Equal(1, details.TotalCount);
        Assert.Equal(won, Assert.Single(details.Items).SampleRequestId);
        Assert.Same(hydrated, Assert.Single(details.Items).WorkItem);
        var hydration = Assert.Single(((ReportSender)sender).Queries);
        Assert.Equal(new[] { won }, hydration.SampleRequestIds);
        Assert.True(hydration.ReadSelectedReportPage);
        Assert.True(hydration.SkipUnread);
        Assert.Null(hydration.Audience);
        await new GetSampleSaleReportDetailsQueryHandler(db, db, user, visibility, sender).Handle(new()
        { FromDate = query.FromDate, ToDate = query.ToDate, Metric = "responded", PageNumber = 2, PageSize = 1 }, default);
        Assert.Single(((ReportSender)sender).Queries); // Empty pages do not hydrate unrelated records.
        var lab = new User(company, sale, "LabUser");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SampleSaleReportReader.ReadAsync(query, db, db, lab, ReportVisibility.Create(lab, []), default));
    }

    private sealed class User(Guid company, Guid employee, string role) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid UserId => employee;
        public Guid? EmployeeId => employee;
        public Guid? CompanyId => company;
        public string? UserName => "report-test";
        public string? Email => null;
        public IReadOnlyCollection<string> Roles => [role];
        public bool IsInRole(string candidate) => candidate == role;
    }
    public class ReportVisibility : DispatchProxy
    {
        private ICurrentUser user = null!;
        private Guid[] leaders = [];
        public static ICustomerVisibilityService Create(ICurrentUser user, Guid[] leaders)
        {
            var proxy = Create<ICustomerVisibilityService, ReportVisibility>();
            ((ReportVisibility)proxy).user = user; ((ReportVisibility)proxy).leaders = leaders;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "BuildScopeAsync" or "BuildReadScopeAsync" => Task.FromResult(new ViewerScope(user.CompanyId!.Value, user.EmployeeId!.Value,
                true, false, leaders.ToHashSet(), new HashSet<Guid>(), DateTime.Now)),
            "ApplySampleRequestVisibility" => ((IQueryable<SampleRequest>)args![0]!).Where(r => r.CompanyId == user.CompanyId),
            _ => throw new NotSupportedException(method.Name)
        };
    }
    public class ReportSender : DispatchProxy
    {
        private SampleRequestSampleTrialReportDto[] items = [];
        public List<GetSampleRequestDailyWorkQuery> Queries { get; } = [];
        public static ISender Create(SampleRequestSampleTrialReportDto[] items)
        {
            var proxy = Create<ISender, ReportSender>();
            ((ReportSender)proxy).items = items;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != "Send" || args?[0] is not GetSampleRequestDailyWorkQuery query)
                throw new NotSupportedException("Report hydration must use the existing daily read pipeline.");
            Queries.Add(query);
            return Task.FromResult(new PagedResult<SampleRequestSampleTrialReportDto>(items, items.Length, 1, items.Length));
        }
    }
}
