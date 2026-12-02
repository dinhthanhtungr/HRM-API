using System.Reflection;
using System.Text.Json;
using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Features.Notifications.Services;
using HRM.Application.Features.PLM.SampleRequests.Commands;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Domain.Entities.CompanySchema;
using HRM.Domain.Entities.CustomerSchema;
using HRM.Domain.Entities.HrSchema;
using HRM.Domain.Entities.InternalMailSchema;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.InternalMailEnums;
using HRM.Domain.Enums.Notifications;
using HRM.Domain.Enums.SampleRequests;
using HRM.Domain.Identity;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SaleFeedbackReminderPostgresTests(IsolatedGroupStoragePostgres postgres) : IClassFixture<IsolatedGroupStoragePostgres>
{
    private sealed class Clock : IDateTimeProvider { public DateTime Now => new(2026, 12, 1); }

    private sealed class FixtureDbContext(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.HasDefaultSchema("public");
        }
    }

    [PostgresGroupStorageFact]
    public async Task ReminderUsesCurrentAssignmentAndGroupAdminAndOpensOriginalRequest()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new FixtureDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await SampleWorkflowMutationTestSupport.Schema(connection, db);
        foreach (var type in new[] { typeof(CustomerAssignment), typeof(Group), typeof(MemberInGroup), typeof(ApplicationUser), typeof(ApplicationRole), typeof(ApplicationUserRole) })
            await SampleWorkDecisionPostgresTests.CreateTable(connection, db.Model.FindEntityType(type)!);
        var company = Guid.NewGuid();
        var sale = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var oldSale = Guid.NewGuid();
        var group = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var product = Guid.NewGuid();
        var tp = Guid.NewGuid();
        var thread = Guid.NewGuid();
        var message = Guid.NewGuid();
        var date = new DateTime(2026, 11, 20);
        var role = Guid.NewGuid();
        var user = Guid.NewGuid();
        async Task Seed<T>(Dictionary<string, object?> values) =>
            await SampleWorkDecisionPostgresTests.Insert(connection, db.Model.FindEntityType(typeof(T))!, values);
        await Seed<Customer>(new() { ["CompanyId"] = company, ["CustomerId"] = customer, ["CurrentSaleId"] = oldSale, ["IsActive"] = true, ["CustomerName"] = "Khách thử" });
        await Seed<Group>(new() { ["CompanyId"] = company, ["GroupId"] = group });
        foreach (var employee in new[] { sale, admin, oldSale })
            await Seed<Employee>(new() { ["CompanyId"] = company, ["EmployeeId"] = employee, ["IsActive"] = true, ["FullName"] = "Sale test" });
        await Seed<CustomerAssignment>(new() { ["Id"] = Guid.NewGuid(), ["CompanyId"] = company, ["CustomerId"] = customer, ["EmployeeId"] = sale, ["GroupId"] = group, ["IsActive"] = true });
        await Seed<ApplicationUser>(new() { ["Id"] = user, ["EmployeeId"] = admin });
        await Seed<ApplicationRole>(new() { ["Id"] = role, ["Name"] = "SaleAdmin" });
        await Seed<ApplicationUserRole>(new() { ["UserId"] = user, ["RoleId"] = role, ["IsActive"] = true });
        await Seed<MemberInGroup>(new() { ["GroupId"] = group, ["Profile"] = admin, ["IsActive"] = true });
        var category = Guid.NewGuid();
        await Seed<HRM.Domain.Entities.MaterialSchema.Category>(new() { ["CategoryId"] = category, ["CompanyId"] = company, ["IsActive"] = true });
        await Seed<Product>(new() { ["ProductId"] = product, ["CategoryId"] = category, ["CompanyId"] = company, ["IsActive"] = true, ["Name"] = "Sản phẩm thử" });
        await Seed<SampleRequest>(new() { ["SampleRequestId"] = tp, ["ProductId"] = product, ["CompanyId"] = company, ["CustomerId"] = customer,
            ["ManagerBy"] = oldSale, ["CreatedBy"] = oldSale, ["IsActive"] = true, ["Status"] = "InProgress", ["ExternalId"] = "TP_TEST", ["RealPriceQuoteDate"] = date });
        await Seed<SampleRequestSampleTrial>(new() { ["SampleRequestSampleTrialId"] = Guid.NewGuid(), ["SampleRequestId"] = tp, ["IsActive"] = true,
            ["DeliveredSampleQuantityKg"] = 2m, ["SentDate"] = date, ["Status"] = SampleTrialStatus.SampleSent });
        await Seed<InternalConversation>(new() { ["InternalConversationId"] = thread, ["RelatedType"] = InternalMailRelatedType.SampleRequest, ["RelatedId"] = tp, ["CompanyId"] = company, ["IsActive"] = true });
        await Seed<InternalMessage>(new() { ["InternalMessageId"] = message, ["InternalConversationId"] = thread, ["SentAt"] = date });
        var capture = DispatchProxy.Create<INotificationService, SamplePriceQuotePublicationTests.NotificationCapture>();
        var audience = new HRM.Application.Features.PLM.SampleRequests.Services.SampleRequestNotificationAudienceResolver(db, db);
        Assert.Contains(sale, await audience.ResolveAsync(company, tp, TopicNotifications.SampleRequestSaleFeedbackDue, default));
        var handler = new ProcessOverdueSampleFeedbackRemindersHandler(db, new Clock(), capture, audience,
            Options.Create(new SampleFeedbackFeatureOptions { Enabled = true }));
        Assert.Equal(1, await handler.Handle(new(), default));
        var notification = Assert.Single(((SamplePriceQuotePublicationTests.NotificationCapture)(object)capture).Requests);
        Assert.Equal("system", NotificationTopicCatalog.GetDefinition(notification.Topic).CategoryCode);
        Assert.Equal(new[] { sale, admin }.Order(), notification.TargetUserIds!.Order());
        Assert.Contains("Trễ 4 ngày", notification.Message);
        Assert.Contains("2 kg", notification.Message);
        Assert.Contains("Báo giá", notification.Message);
        Assert.Contains("/sale-work?", notification.Link);
        var payload = JsonDocument.Parse(notification.PayloadJson!).RootElement;
        Assert.Equal(thread, payload.GetProperty("rootConversationId").GetGuid());
        Assert.Equal(message, payload.GetProperty("originalMessageId").GetGuid());
        await db.SaveChangesAsync();
        Assert.Equal(0, await handler.Handle(new(), default));
    }
}
