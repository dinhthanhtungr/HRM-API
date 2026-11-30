using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Persistence.CRM.CustomerCare;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.PLM.SampleRequests.DeliveryOptions;
using HRM.Application.Features.PLM.SampleRequests.Dtos.Reports;
using HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestDailyWork;
using HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestSampleTrials.Models;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Features.PLM.Shared.Rules;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.SampleRequests;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestAdminSummary;

internal static class SampleSaleReportReader
{
    internal sealed record Entry(Guid Owner, SampleSaleReportDetailDto Detail, Dictionary<string, int> Period,
        Dictionary<string, int> Current, Dictionary<string, int> Feedback);
    internal sealed record Snapshot(SampleSaleReportDto Report, IReadOnlyList<Entry> Entries);
    internal static readonly string[] Metrics = ["created", "completed", "cancelled", "labDeclined", "deliveries", "responses",
        "waitingLab", "waitingPrice", "waitingChip", "waitingSample", "responded", "priceAccepted", "priceRejected",
        "chipAccepted", "chipRejected", "sampleAccepted", "sampleRejected", "contacts", "waitingUnknown"];

    internal static string[] Audiences(ICurrentUser user, bool saleTeam = false)
        => user.IsInAnyRole(ApplicationRoleSets.PLM.SampleReportCompanyReaders) ? ["sale", "lab"] :
            user.IsInAnyRole(ApplicationRoleSets.PLM.SampleSaleWorkReaders) || saleTeam
                ? user.IsInAnyRole(ApplicationRoleSets.PLM.SampleRequestLabProgressEditors) ? ["sale", "lab"] : ["sale"] : ["lab"];

    internal static Task<bool> HasSaleTeamAsync(ICRMReadDbContext crm, Guid company, Guid[] leaders, CancellationToken ct)
        => crm.MemberInGroups.AnyAsync(m => m.IsActive && leaders.Contains(m.GroupId) && m.Group.CompanyId == company &&
            (m.Group.GroupType == "CMR" || m.Group.GroupType != null && m.Group.GroupType.StartsWith("CMR.")) &&
            m.ProfileNavigation != null && m.ProfileNavigation.IsActive && m.ProfileNavigation.CompanyId == company, ct);

    internal static async Task RequireLabAsync(ICurrentUser user, ViewerScope scope, ICRMReadDbContext? crm, CancellationToken ct)
    {
        var saleTeam = crm != null && scope.LeaderGroupIds.Count > 0 &&
            await HasSaleTeamAsync(crm, scope.CompanyId, scope.LeaderGroupIds.ToArray(), ct);
        if (!Audiences(user, saleTeam).Contains("lab")) throw new UnauthorizedAccessException("Lab report access required.");
    }

    internal static async Task<Snapshot> ReadAsync(GetSampleRequestAdminSummaryQuery query, IPLMReadDbContext db,
        ICRMReadDbContext crm, ICurrentUser user, ICustomerVisibilityService visibility, CancellationToken ct)
    {
        if (!SampleRequestReportAccess.CanRead(user)) throw new UnauthorizedAccessException("Sample report access required.");
        if (!SampleRequestAdminReportQuery.IsValidPeriod(query.FromDate, query.ToDate) ||
            query.SaleEmployeeId == Guid.Empty || query.SaleGroupId == Guid.Empty)
            throw new ArgumentException("Invalid Sale report filters.");
        var company = user.CompanyId!.Value; var employee = user.EmployeeId!.Value;
        var scope = await visibility.BuildReadScopeAsync(ct);
        var full = user.IsInAnyRole(ApplicationRoleSets.PLM.SampleReportCompanyReaders);
        var leaders = scope.LeaderGroupIds.ToArray();
        var teamOwners = crm.MemberInGroups.Where(m => m.IsActive && leaders.Contains(m.GroupId) &&
            m.Group.CompanyId == company && (m.Group.GroupType == "CMR" || m.Group.GroupType != null && m.Group.GroupType.StartsWith("CMR.")) &&
            m.ProfileNavigation != null && m.ProfileNavigation.IsActive && m.ProfileNavigation.CompanyId == company)
            .Select(m => m.Profile!.Value);
        var hasSaleTeam = leaders.Length > 0 && await HasSaleTeamAsync(crm, company, leaders, ct);
        if (!full && !user.IsInAnyRole(ApplicationRoleSets.PLM.SampleSaleWorkReaders) && !hasSaleTeam)
            throw new UnauthorizedAccessException("Sale report access required.");
        // Owner scope is stricter than customer visibility (shared customers do not share Sale workload).
        var visible = visibility.ApplySampleRequestVisibility(db.SampleRequests.AsNoTracking()
            .Where(x => x.CompanyId == company && x.IsActive), db.Customers.AsNoTracking(), scope)
            .Where(x => x.Customer.ExternalId != PLMCustomerRules.InternalCustomerExternalId);
        if (!full) visible = visible.Where(x => x.ManagerBy == employee || teamOwners.Contains(x.ManagerBy));
        visible = SampleRequestWorkScope.Apply(visible, db.SampleRequestWorkflowEvents);
        var owners = await crm.Employees.AsNoTracking().Where(e => e.CompanyId == company && e.IsActive &&
            visible.Any(r => r.ManagerBy == e.EmployeeId)).Select(e => new { e.EmployeeId, e.FullName }).ToArrayAsync(ct);
        var ids = owners.Select(e => e.EmployeeId).ToArray();
        var groups = await crm.MemberInGroups.AsNoTracking().Where(m => m.IsActive && m.Profile.HasValue && ids.Contains(m.Profile.Value) &&
            m.Group.CompanyId == company && (m.Group.GroupType == "CMR" || m.Group.GroupType != null && m.Group.GroupType.StartsWith("CMR.")))
            .Select(m => new { Owner = m.Profile!.Value, m.GroupId, Name = m.Group.Name ?? m.Group.ExternalId }).Distinct().ToArrayAsync(ct);
        visible = SampleWorkSaleFilter.Apply(visible, crm.MemberInGroups, company,
            query.SaleGroupId.HasValue ? [query.SaleGroupId.Value] : null,
            query.SaleEmployeeId.HasValue ? [query.SaleEmployeeId.Value] : null);
        var now = DateTime.Now;
        var start = query.FromDate.ToDateTime(TimeOnly.MinValue); var end = query.ToDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var requests = await visible.Where(x => x.CreatedDate <= now).Select(x => new
        {
            x.SampleRequestId, x.ManagerBy, x.CreatedDate, x.RealPriceQuoteDate, x.Status,
            Detail = new SampleSaleReportDetailDto { SampleRequestId = x.SampleRequestId, RequestCode = x.ExternalId,
                ProductName = x.Product.Name ?? "", ColourCode = x.Product.ColourCode,
                CustomerName = x.Customer.CustomerName, Status = x.Status }
        }).ToArrayAsync(ct);
        var sentTrials = db.SampleRequestSampleTrials.AsNoTracking().Where(t => t.IsActive && t.SentDate != null && t.SentDate <= now &&
            visible.Any(r => r.SampleRequestId == t.SampleRequestId));
        var optionalChipIds = (await ChipThenSampleRules.OptionalChips(sentTrials)
            .Concat(ChipThenSampleRules.PlannedChips(sentTrials, db.SampleRequestWorkflowEvents.Where(e => e.RecordedAt <= now)))
            .Select(t => t.SampleRequestSampleTrialId).Distinct().ToArrayAsync(ct)).ToHashSet();
        var trials = await sentTrials.Select(t => new
        { t.SampleRequestId, t.SampleRequestSampleTrialId, t.SentDate, t.CustomerReplyDate, t.Status, t.DeliveredSampleQuantityKg }).ToArrayAsync(ct);
        // Read scalar audit fields only. Price outcomes belong to TP, independent of VU changes.
        var events = await db.SampleRequestWorkflowEvents.AsNoTracking().Where(e => e.CompanyId == company && e.RecordedAt <= now &&
            visible.Any(r => r.SampleRequestId == e.SampleRequestId)).Select(e => new
        { e.Id, e.SampleRequestId, e.SampleRequestSampleTrialId, e.RelatedEventId, e.EventType, e.RecordedAt, e.OccurredAt, e.Note }).ToArrayAsync(ct);
        var records = await SampleRequestAdminReportQuery.Build(visible, db, crm.ProductPricingVersions)
            .Select(r => new { r.SampleRequestId, r.CompletedDate, r.CancelledDate, r.LabDeclinedDate }).ToDictionaryAsync(r => r.SampleRequestId, ct);
        var pendingLab = await ReadLabPendingRequestIds(visible, db, crm, ct);
        var byRequestEvents = events.ToLookup(e => e.SampleRequestId);
        var byRequestTrials = trials.ToLookup(t => t.SampleRequestId);
        var entries = new List<Entry>();
        foreach (var request in requests)
        {
            var period = new Dictionary<string, int>(); var current = new Dictionary<string, int>(); var feedback = new Dictionary<string, int>();
            var audit = byRequestEvents[request.SampleRequestId].OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).ToArray();
            var sent = byRequestTrials[request.SampleRequestId].ToArray();
            bool InPeriod(DateTime? date) => date >= start && date < end && date <= now;
            void Increment(Dictionary<string, int> target, string metric, int count = 1) => target[metric] = target.GetValueOrDefault(metric) + count;
            var open = SampleFlowRules.IsOpen(request.Status);
            if (InPeriod(request.CreatedDate)) period["created"] = 1;
            records.TryGetValue(request.SampleRequestId, out var record);
            if (request.Status == "Completed" && InPeriod(record?.CompletedDate)) period["completed"] = 1;
            if (request.Status == "Cancelled" && InPeriod(record?.CancelledDate)) period["cancelled"] = 1;
            if (request.Status == "LabDeclined" && InPeriod(record?.LabDeclinedDate)) period["labDeclined"] = 1;
            if (open && pendingLab.Contains(request.SampleRequestId)) current["waitingLab"] = 1;
            var price = audit.FirstOrDefault(e => IsPriceOutcome(e.EventType));
            var acceptedPrice = price?.EventType is SampleRequestWorkflowEvents.PriceAccepted or "CustomerPriceConfirmed";
            var rejectedPrice = price?.EventType == SampleFlowRules.PriceRejected;
            var requote = audit.FirstOrDefault(e => e.EventType == SampleFlowRules.QuotationRequired)?.RecordedAt;
            var newQuote = price == null || requote > price.RecordedAt || request.RealPriceQuoteDate > (price.OccurredAt ?? price.RecordedAt);
            if (open && request.RealPriceQuoteDate.HasValue && (newQuote || !acceptedPrice && !rejectedPrice)) current["waitingPrice"] = 1;
            var lastPeriodPrice = audit.FirstOrDefault(e => IsPriceOutcome(e.EventType) && InPeriod(e.OccurredAt ?? e.RecordedAt));
            if (lastPeriodPrice?.EventType is SampleRequestWorkflowEvents.PriceAccepted or "CustomerPriceConfirmed") feedback["priceAccepted"] = 1;
            if (lastPeriodPrice?.EventType == SampleFlowRules.PriceRejected) feedback["priceRejected"] = 1;
            var actualReplies = audit.Where(e => (e.EventType == SampleRequestWorkflowEvents.FeedbackRecorded ||
                e.EventType == SampleRequestWorkflowEvents.PriceAccepted || e.EventType == SampleFlowRules.PriceRejected || e.EventType == "CustomerPriceConfirmed") && InPeriod(e.OccurredAt ?? e.RecordedAt)).ToArray();
            // OptionNotSelected and follow-up notes are not customer result events.
            period["responses"] = actualReplies.Length;
            if (actualReplies.Length > 0) feedback["responded"] = 1;
            foreach (var batch in sent.GroupBy(t => new
            {
                Kind = t.DeliveredSampleQuantityKg > 0 ? "sample" : t.DeliveredSampleQuantityKg == 0 ? "chip" : "other",
                Id = audit.Where(e => e.EventType == SampleRequestWorkflowEvents.SampleSent && e.SampleRequestSampleTrialId == t.SampleRequestSampleTrialId &&
                    e.RelatedEventId != null && audit.Any(b => b.Id == e.RelatedEventId && b.EventType == SampleDeliveryRules.BatchSent))
                    .Select(e => e.RelatedEventId).FirstOrDefault() ?? t.SampleRequestSampleTrialId
            }))
            {
                if (InPeriod(batch.Min(t => t.SentDate))) Increment(period, "deliveries");
                var replied = batch.Where(t => t.CustomerReplyDate != null && !audit.Any(e => e.EventType == SampleDeliveryRules.OptionNotSelected &&
                    e.SampleRequestSampleTrialId == t.SampleRequestSampleTrialId && !audit.Any(real => real.EventType == SampleRequestWorkflowEvents.FeedbackRecorded &&
                        real.SampleRequestSampleTrialId == t.SampleRequestSampleTrialId && real.RecordedAt >= e.RecordedAt))).ToArray();
                var validReplies = replied.Where(t => InPeriod(t.CustomerReplyDate)).ToArray();
                var kind = batch.Key.Kind;
                var batchIds = batch.Select(t => t.SampleRequestSampleTrialId).ToHashSet();
                var recordedResult = audit.FirstOrDefault(e => e.EventType == SampleDeliveryRules.OptionFeedback &&
                    e.SampleRequestSampleTrialId.HasValue && batchIds.Contains(e.SampleRequestSampleTrialId.Value) && InPeriod(e.OccurredAt ?? e.RecordedAt));
                var accepted = recordedResult != null ? recordedResult.Note == "Approved" : validReplies.Any(t => t.Status == SampleTrialStatus.Approved);
                var rejected = recordedResult != null ? recordedResult.Note == "Failed" : validReplies.Any(t => t.Status is SampleTrialStatus.Failed or SampleTrialStatus.ReworkRequested);
                if (kind != "other" && accepted) Increment(feedback, kind + "Accepted");
                else if (kind != "other" && rejected) Increment(feedback, kind + "Rejected");
                if (validReplies.Length > 0 || recordedResult != null) feedback["responded"] = 1;
                if (open && replied.Length == 0 && batch.Any(t => SampleFlowRules.IsPending(t.Status) && !optionalChipIds.Contains(t.SampleRequestSampleTrialId)))
                    current[kind == "sample" ? "waitingSample" : kind == "chip" ? "waitingChip" : "waitingUnknown"] = 1;
                // Legacy reply dates with no audit are still real replies, once per option.
                period["responses"] += validReplies.Count(t => !audit.Any(e => e.EventType == SampleRequestWorkflowEvents.FeedbackRecorded &&
                    e.SampleRequestSampleTrialId == t.SampleRequestSampleTrialId));
            }
            if (feedback.ContainsKey("priceAccepted") || feedback.ContainsKey("priceRejected")) feedback["responded"] = 1;
            var contacts = audit.Where(e => e.EventType == SampleDeliveryRules.OptionFollowUp).ToArray();
            period["contacts"] = contacts.Count(e => InPeriod(e.OccurredAt ?? e.RecordedAt));
            request.Detail.LatestContactAt = contacts.FirstOrDefault()?.OccurredAt ?? contacts.FirstOrDefault()?.RecordedAt;
            request.Detail.LatestContactNote = contacts.FirstOrDefault()?.Note;
            request.Detail.DeliveryCount = period.GetValueOrDefault("deliveries");
            request.Detail.ResponseCount = period.GetValueOrDefault("responses");
            request.Detail.EmployeeName = owners.FirstOrDefault(e => e.EmployeeId == request.ManagerBy)?.FullName ?? "";
            entries.Add(new(request.ManagerBy, request.Detail, period, current, feedback));
        }
        return new(new SampleSaleReportDto
        {
            ResultsAsOf = now, Scope = full ? "company" : hasSaleTeam ? "team" : "personal",
            Totals = Aggregate(entries),
            Employees = entries.GroupBy(e => e.Owner).OrderBy(g => g.First().Detail.EmployeeName)
                .Select(g => new SampleSaleReportEmployee(g.Key, g.First().Detail.EmployeeName, Aggregate(g))).ToArray(),
            Owners = owners.Select(e => new SampleSaleReportOwner(e.EmployeeId, e.FullName,
                groups.Where(g => g.Owner == e.EmployeeId).Select(g => g.GroupId).Distinct().ToArray())).ToArray(),
            Groups = groups.Select(g => new SampleSaleReportGroup(g.GroupId, g.Name)).Distinct().OrderBy(g => g.Name).ToArray()
        }, entries);
    }

    private static bool IsPriceOutcome(string type) => type is SampleRequestWorkflowEvents.PriceAccepted or
        SampleRequestWorkflowEvents.PriceRevoked or SampleFlowRules.PriceRejected or SampleFlowRules.PriceNoResponse or
        "CustomerPriceConfirmed" or "CustomerPriceConfirmationRevoked";

    private static async Task<HashSet<Guid>> ReadLabPendingRequestIds(IQueryable<SampleRequest> visible,
        IPLMReadDbContext db, ICRMReadDbContext crm, CancellationToken ct)
    {
        var open = visible.Where(r => r.Status != "Completed" && r.Status != "Cancelled" && r.Status != "LabDeclined");
        var active = db.SampleRequestSampleTrials.AsNoTracking().Where(t => t.IsActive && open.Any(r => r.SampleRequestId == t.SampleRequestId));
        var latest = active.Where(t => !active.Any(next => next.SampleRequestId == t.SampleRequestId && next.TrialNo > t.TrialNo));
        var representatives = SampleDeliveryRules.Representatives(latest, active, db.SampleRequestWorkflowEvents);
        var source = from request in open
                     join candidate in representatives on request.SampleRequestId equals candidate.SampleRequestId into trials
                     from trial in trials.DefaultIfEmpty()
                     select new SampleRequestSampleTrialReportRow { SampleRequest = request, Trial = trial };
        var facts = await SampleWorkDecisionQuery.ReadFacts(SampleRequestLabWorkQuery.Enrich(source, db), db, crm, "VND")
            .Select(x => new { x.Row.SampleRequest.SampleRequestId, x.Facts }).ToArrayAsync(ct);
        // The report consumes the same canonical decision as the work queue, including repeat
        // requests, rework and finalization; a historical Lab delivery does not mean all Lab work is done.
        return facts.Where(x => SampleWorkDecisionRules.Resolve(x.Facts).Role is "Lab" or "LabAdmin")
            .Select(x => x.SampleRequestId).ToHashSet();
    }
    internal static SampleSaleReportCounts Aggregate(IEnumerable<Entry> entries)
    {
        var rows = entries.ToArray();
        Dictionary<string, int> Sum(Func<Entry, Dictionary<string, int>> select) => rows.SelectMany(select)
            .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        return new() { Period = Sum(e => e.Period), Current = Sum(e => e.Current), Feedback = Sum(e => e.Feedback) };
    }
    internal static bool Matches(Entry entry, string metric) => entry.Period.GetValueOrDefault(metric) > 0 ||
        entry.Current.GetValueOrDefault(metric) > 0 || entry.Feedback.GetValueOrDefault(metric) > 0;
}
