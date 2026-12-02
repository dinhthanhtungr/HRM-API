using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Concurrency;
using HRM.Application.Features.PLM.Formulas.Services;
using HRM.Application.Features.PLM.SampleRequests.Commands.ApplyFlowAction;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Domain.Entities.CustomerSchema;
using HRM.Domain.Entities.MaterialSchema;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using static HRM.Application.Tests.Features.PLM.SampleRequests.SampleWorkflowMutationTestSupport;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleCompletedFollowUpPreservationPostgresTests(IsolatedGroupStoragePostgres postgres)
    : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task EveryDeliveryPlanPreservesAnUnsentCompletedFormula()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await Schema(connection, db);
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), ApplicationRoles.Developer);
        var company = actor.CompanyId!.Value;
        var now = new DateTime(2026, 11, 20, 8, 0, 0);
        var product = new Product { ProductId = Guid.NewGuid(), CompanyId = company, IsActive = true, Name = "Sample" };
        var customer = new Customer { CustomerId = Guid.NewGuid(), CompanyId = company, IsActive = true, CustomerName = "Customer" };
        var formula = new Formula { FormulaId = Guid.NewGuid(), CompanyId = company, ProductId = product.ProductId,
            Status = "Completed", IsActive = true, IsSelect = true, CreatedDate = now, UpdatedDate = now, ExternalId = "VU_PRESERVED" };
        var request = new SampleRequest { SampleRequestId = Guid.NewGuid(), CompanyId = company, ProductId = product.ProductId,
            CustomerId = customer.CustomerId, FormulaId = formula.FormulaId, ManagerBy = actor.EmployeeId!.Value,
            Status = "Completed", IsActive = true, InfoType = "Quotation", CreatedDate = new(2026, 10, 31), UpdatedDate = now };
        db.Products.Add(product); db.Customers.Add(customer); db.Formulas.Add(formula); db.SampleRequests.Add(request);
        db.Employees.Add(new() { EmployeeId = actor.EmployeeId!.Value, CompanyId = company, IsActive = true });
        db.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(request.SampleRequestId, company,
            actor.EmployeeId.Value, now, SampleRequestWorkflowEvents.FormulaConfirmed, formulaId: formula.FormulaId));
        await db.SaveChangesAsync();
        var handler = new ApplySampleFlowActionCommandHandler(db, actor, new CurrentUserPermissionService(actor),
            Visibility.Create(actor), new FormulaVersionService(db, new KeyedMutationLock<Guid>()), null!, db);
        foreach (var action in new[] { "RequestSample", "RequestChip", ChipThenSampleRules.Action })
        {
            request.Status = "Completed";
            await db.SaveChangesAsync();
            var result = await handler.Handle(new ApplySampleFlowActionCommand { SampleRequestId = request.SampleRequestId,
                Action = action, RequestedKg = 5, RequestedSets = 2, Note = "New delivery requires another VU",
                ExpectedUpdatedDate = request.UpdatedDate, ExpectedFormulaUpdatedDate = now }, default);
            Assert.True(result.Success, result.Message);
            Assert.Equal(request.SampleRequestId, result.Data);
            var saved = await db.Formulas.AsNoTracking().SingleAsync(f => f.FormulaId == formula.FormulaId);
            Assert.Equal("Completed", saved.Status);
            Assert.True(saved.IsSelect);
            Assert.Equal(now, saved.UpdatedDate);
            Assert.Empty(await db.FormulaVersions.ToListAsync());
            Assert.Empty(await db.SampleRequestSampleTrials.ToListAsync());
            Assert.Single(await db.SampleRequests.ToListAsync());
        }
    }
}
