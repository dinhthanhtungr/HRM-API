using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.PLM.SampleRequests.Queries;
using HRM.Domain.Enums.SampleRequests;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Services.Workflow;

internal static class SampleFeedbackReview
{
    internal const string Waiting = "WaitingFeedbackLeaderApproval";
    internal const string Deferred = "CustomerFeedbackReviewDeferred";
    internal const string Released = "CustomerFeedbackReviewReleased";

    internal static Task<int> CountAsync(IPLMDbContext db, Guid company, Guid customer, CancellationToken ct) =>
        (from trial in db.SampleRequestSampleTrials
         join request in db.SampleRequests on trial.SampleRequestId equals request.SampleRequestId
         where request.CompanyId == company && request.CustomerId == customer && request.IsActive
             && request.Status != nameof(SampleRequestStatus.Cancelled) && request.Status != nameof(SampleRequestStatus.LabDeclined)
             && trial.IsActive && trial.SentDate != null && trial.CustomerReplyDate == null
             && trial.DeliveredSampleQuantityKg > 0
             && (trial.Status == SampleTrialStatus.SampleSent || trial.Status == SampleTrialStatus.WaitingCustomerFeedback)
         select trial.SampleRequestSampleTrialId).CountAsync(ct);
}

internal sealed record DeferredSampleFeedbackReview(
    string InitialStatus, Guid CreatedEventId, string Summary, Guid[] ExtraRecipients, Guid[]? SilentWatchers);
