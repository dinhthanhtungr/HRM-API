using HRM.Application.Features.PLM.SaleOrders.Commands.CreateSaleOrder.Services;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.SampleRequests;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class ActivatedLegacyOrderGatePostgresTests(IsolatedGroupStoragePostgres postgres) : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task GatePreservesUnactivatedLegacyAndCompanyScopeIncludingQuotationWithoutTrial()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await SampleWorkflowMutationTestSupport.Schema(connection, db);
        var company = Guid.NewGuid();
        var all = new List<Guid>(); var expected = new List<Guid>();
        (bool Modern, bool Activated, bool WrongCompany, bool Complete, bool Quote, bool Block)[] scenarios = [
            (false, false, false, false, false, false),
            (false, true, false, false, false, true), (false, true, true, false, false, false),
            (false, true, false, true, false, false), (true, false, false, false, false, true),
            (false, true, false, false, true, true) ];
        foreach (var scenario in scenarios)
        {
            var id = Guid.NewGuid(); var formula = Guid.NewGuid(); all.Add(formula);
            if (scenario.Block) expected.Add(formula);
            db.SampleRequests.Add(new SampleRequest { SampleRequestId = id, CompanyId = company, IsActive = true,
                CreatedDate = new(2026, scenario.Modern ? 11 : 10, 1), Status = scenario.Complete ? "Completed" : "SampleSent" });
            if (scenario.Activated) db.SampleRequestWorkflowEvents.Add(new() { Id = Guid.NewGuid(),
                CompanyId = scenario.WrongCompany ? Guid.NewGuid() : company, SampleRequestId = id,
                EventType = SampleFollowUpRules.Started, RecordedAt = new(2026, 11, 15) });
            if (scenario.Quote) db.SampleRequestWorkflowEvents.Add(new() { Id = Guid.NewGuid(), CompanyId = company,
                SampleRequestId = id, FormulaId = formula, EventType = SampleFlowRules.QuotationFinalized, RecordedAt = new(2026, 11, 16) });
            else db.SampleRequestSampleTrials.Add(new() { SampleRequestSampleTrialId = Guid.NewGuid(), SampleRequestId = id,
                FormulaId = formula, IsActive = true, SentDate = new(2026, 11, 16), Status = SampleTrialStatus.Approved });
        }
        await db.SaveChangesAsync();
        var service = new SaleOrderCreationService(db, null!, null!, null!, null!, null!);
        var blocked = await service.LoadUnfinishedWorkflowFormulaIdsAsync(company, all.ToArray(), default);
        Assert.Equal(expected.Order(), blocked.Order());
        Assert.Empty(await service.LoadUnfinishedWorkflowFormulaIdsAsync(Guid.NewGuid(), all.ToArray(), default));
    }
}
