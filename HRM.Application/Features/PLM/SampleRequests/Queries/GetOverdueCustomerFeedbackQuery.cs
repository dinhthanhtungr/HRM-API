using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Domain.Enums.SampleRequests;
using HRM.Domain.Entities.SampleRequestSchema;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Queries;

public sealed record GetOverdueCustomerFeedbackQuery(Guid CustomerId)
    : IRequest<CustomerFeedbackBacklog>;

public sealed record CustomerFeedbackBacklog(int UnansweredSampleCount, IReadOnlyList<OverdueCustomerFeedbackItem> OverdueItems)
{
    public IReadOnlyList<PendingSampleFeedbackRequest> PendingRequests { get; init; } = [];
    public const int MaximumWithoutReview = 5;
    public bool RequiresLeaderReview => UnansweredSampleCount > MaximumWithoutReview;
}

public sealed record PendingSampleFeedbackRequest(Guid SampleRequestId, string RequestCode, int SampleCount);

public sealed record OverdueCustomerFeedbackItem(
    Guid SampleRequestId, string RequestCode, Guid? TrialId, string Kind, DateTime SentAt, int DaysOverdue);

internal sealed class GetOverdueCustomerFeedbackQueryHandler(
    IPLMReadDbContext db, ICustomerVisibilityService visibility, IDateTimeProvider clock,
    Microsoft.Extensions.Options.IOptions<SampleFeedbackFeatureOptions>? features = null)
    : IRequestHandler<GetOverdueCustomerFeedbackQuery, CustomerFeedbackBacklog>
{
    public async Task<CustomerFeedbackBacklog> Handle(GetOverdueCustomerFeedbackQuery query, CancellationToken ct)
    {
        if (features?.Value.Enabled != true) return new(0, []);
        var scope = await visibility.BuildScopeAsync(ct);
        var requests = visibility.ApplySampleRequestVisibility(db.SampleRequests.AsNoTracking(), db.Customers.AsNoTracking(), scope)
            .Where(x => x.CompanyId == scope.CompanyId && x.CustomerId == query.CustomerId);
        var backlog = await ReadAsync(db, requests, clock.Now.Date, ct, includePendingRequests: true);
        var canViewCustomer = await visibility.ApplyCustomerVisibility(db.Customers.AsNoTracking(), scope)
            .AnyAsync(x => x.CompanyId == scope.CompanyId && x.CustomerId == query.CustomerId && x.IsActive == true, ct);
        return backlog with
        {
            UnansweredSampleCount = canViewCustomer
                ? await SampleFeedbackReview.CountAsync(db, scope.CompanyId, query.CustomerId, ct)
                : 0
        };
    }

    internal static async Task<CustomerFeedbackBacklog> ReadAsync(
        IPLMDbContext db, IQueryable<SampleRequest> candidates, DateTime today, CancellationToken ct,
        bool includePendingRequests = false)
    {
        const int responseDays = 7;
        var cutoff = today.AddDays(-responseDays);
        var requests = candidates.Where(x => x.IsActive
                && x.Status != nameof(SampleRequestStatus.Cancelled) && x.Status != nameof(SampleRequestStatus.LabDeclined));
        var quotes = await requests.Where(x => x.RealPriceQuoteDate < cutoff)
            .Select(x => new
            {
                x.SampleRequestId, x.ExternalId, SentAt = x.RealPriceQuoteDate!.Value,
                Outcome = db.SampleRequestWorkflowEvents.Where(e => e.CompanyId == x.CompanyId
                    && e.SampleRequestId == x.SampleRequestId
                    && (e.OccurredAt ?? e.RecordedAt) >= x.RealPriceQuoteDate
                    && (e.EventType == SampleRequestWorkflowEvents.PriceAccepted
                        || e.EventType == SampleFlowRules.PriceRejected
                        || e.EventType == SampleRequestWorkflowEvents.PriceRevoked))
                    .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id)
                    .Select(e => e.EventType).FirstOrDefault()
            }).ToListAsync(ct);

        var trials = db.SampleRequestSampleTrials.AsNoTracking();
        var optionalChipIds = ChipThenSampleRules.OptionalChips(trials).Select(x => x.SampleRequestSampleTrialId);
        var pendingDeliveries = from trial in trials
            join request in requests on trial.SampleRequestId equals request.SampleRequestId
            where trial.IsActive && trial.SentDate != null && trial.CustomerReplyDate == null
                && (trial.Status == SampleTrialStatus.SampleSent || trial.Status == SampleTrialStatus.WaitingCustomerFeedback)
                && trial.DeliveredSampleQuantityKg >= 0
                && !optionalChipIds.Contains(trial.SampleRequestSampleTrialId)
            select new
            {
                request.SampleRequestId, request.ExternalId, TrialId = trial.SampleRequestSampleTrialId,
                SentAt = trial.SentDate!.Value, IsChip = trial.DeliveredSampleQuantityKg == 0
            };
        var unansweredSampleCount = await pendingDeliveries.CountAsync(x => !x.IsChip, ct);
        var deliveries = await pendingDeliveries.Where(x => x.SentAt < cutoff).ToListAsync(ct);

        int DaysOverdue(DateTime sentAt) => (today - sentAt.Date).Days - responseDays;
        var overdue = quotes.Where(x => x.Outcome is null or SampleRequestWorkflowEvents.PriceRevoked)
            .Select(x => new OverdueCustomerFeedbackItem(x.SampleRequestId, x.ExternalId, null, "Quotation", x.SentAt, DaysOverdue(x.SentAt)))
            .Concat(deliveries.Select(x => new OverdueCustomerFeedbackItem(x.SampleRequestId, x.ExternalId, x.TrialId,
                x.IsChip ? "ColorChip" : "TrialSample", x.SentAt, DaysOverdue(x.SentAt))))
            .OrderBy(x => x.SentAt).ThenBy(x => x.SampleRequestId).ThenBy(x => x.TrialId).ToArray();
        var pendingRequests = includePendingRequests
            ? await pendingDeliveries.Where(x => !x.IsChip)
                .GroupBy(x => new { x.SampleRequestId, x.ExternalId })
                .OrderBy(group => group.Min(x => x.SentAt)).ThenBy(group => group.Key.SampleRequestId)
                .Select(group => new PendingSampleFeedbackRequest(
                    group.Key.SampleRequestId, group.Key.ExternalId, group.Count()))
                .ToListAsync(ct)
            : [];
        return new(unansweredSampleCount, overdue) { PendingRequests = pendingRequests };
    }
}
