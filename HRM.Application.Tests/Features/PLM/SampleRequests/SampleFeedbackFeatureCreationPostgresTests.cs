using System.Reflection;
using HRM.Application.Abstractions.Commons.ExternalIds;
using HRM.Application.Commons.Models;
using HRM.Application.Features.InternalMail.Dtos;
using HRM.Application.Features.PLM.SampleRequests.Commands.CreateSampleRequest;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Domain.Entities.AttachmentSchema;
using HRM.Domain.Entities.CustomerSchema;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Entities.MaterialSchema;
using HRM.Domain.Enums.SampleRequests;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using static HRM.Application.Tests.Features.PLM.SampleRequests.SampleWorkflowMutationTestSupport;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleFeedbackFeatureCreationPostgresTests(IsolatedGroupStoragePostgres postgres) : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task DefaultOffCreatesNormallyDespiteSixUnansweredSamples()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await Schema(connection, db);
        foreach (var type in new[] { typeof(CustomerAssignment), typeof(CustomerClaim), typeof(AttachmentCollection) })
            await SampleDeliveryOptionsPostgresTests.CreateTable(connection, db.Model.FindEntityType(type)!);
        var company = Guid.NewGuid(); var employee = Guid.NewGuid(); var customer = Guid.NewGuid(); var product = Guid.NewGuid(); var category = Guid.NewGuid();
        var actor = new Actor(company, employee, "SaleUser");
        db.Customers.Add(new Customer { CustomerId = customer, CompanyId = company, IsActive = true, CustomerName = "Synthetic" });
        db.CustomerAssignments.Add(new CustomerAssignment { Id = Guid.NewGuid(), CompanyId = company, CustomerId = customer,
            EmployeeId = employee, IsActive = true });
        db.Categories.Add(new Category { CategoryId = category, CompanyId = company, ExternalId = "CMP", IsActive = true });
        db.Products.Add(new Product { ProductId = product, CompanyId = company, CategoryId = category,
            Name = "Synthetic", ColourCode = "SYNTHETIC", IsActive = true });
        for (var i = 0; i < 6; i++)
        {
            var id = Guid.NewGuid();
            db.SampleRequests.Add(new SampleRequest { SampleRequestId = id, CompanyId = company, CustomerId = customer,
                ManagerBy = employee, ProductId = product, IsActive = true, Status = "SampleSent" });
            db.SampleRequestSampleTrials.Add(new SampleRequestSampleTrial { SampleRequestSampleTrialId = Guid.NewGuid(), SampleRequestId = id,
                Status = SampleTrialStatus.SampleSent, IsActive = true, SentDate = DateTime.Now.AddDays(-14), DeliveredSampleQuantityKg = 1 });
        }
        await db.SaveChangesAsync();
        Assert.Equal(6, await SampleFeedbackReview.CountAsync(db, company, customer, default));
        var sender = DispatchProxy.Create<ISender, CreationSender>();
        var handler = new CreateSampleRequestCommandHandler(db, new ExternalIds(), actor, sender);
        var result = await handler.Handle(new CreateSampleRequestCommand { CustomerId = customer, ProductId = product,
            InfoType = "Quotation", RequestType = "public" }, default);
        Assert.True(result.Success, result.Message);
        var created = await db.SampleRequests.SingleAsync(r => r.SampleRequestId == result.Data);
        Assert.Equal("InProgress", created.Status);
        Assert.Equal(1, ((CreationSender)(object)sender).Calls);
        Assert.False(await db.SampleRequestWorkflowEvents.AnyAsync(e => e.EventType == SampleFeedbackReview.Deferred));
        Assert.Equal(6, await SampleFeedbackReview.CountAsync(db, company, customer, default));
    }
    private sealed class ExternalIds : IExternalIdService
    {
        public Task<string> GenerateGlobalCodeAsync(Guid company, string prefix, CancellationToken ct = default) => Task.FromResult("TP_SYNTHETIC");
        public Task<string> GenerateMonthlyCodeAsync(Guid company, string prefix, CancellationToken ct = default) => throw new NotSupportedException();
    }
    public class CreationSender : DispatchProxy
    {
        public int Calls { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (args?[0] is not SendSampleRequestMessageCommand) throw new NotSupportedException();
            Calls++;
            return Task.FromResult(OperationResult<SendInternalMessageResultDto>.Ok(new SendInternalMessageResultDto()));
        }
    }
}
