using System.Text.Json;
using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.Queries;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Features.Notifications.Dtos;
using HRM.Application.Features.Notifications.Services;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.SampleRequests;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands;

public sealed record ApproveSampleFeedbackReview(Guid SampleRequestId, string? Reason) : IRequest<OperationResult<Guid>>;
public sealed record ReleaseEligibleSampleFeedbackReviews : IRequest<int>;

internal sealed class SampleFeedbackReviewHandler(
    IPLMWriteDbContext db, ICurrentUser user, ICustomerVisibilityService visibility, IDateTimeProvider clock,
    INotificationService notifications,
    Microsoft.Extensions.Options.IOptions<SampleFeedbackFeatureOptions>? features = null)
    : IRequestHandler<ApproveSampleFeedbackReview, OperationResult<Guid>>,
      IRequestHandler<ReleaseEligibleSampleFeedbackReviews, int>
{
    public async Task<OperationResult<Guid>> Handle(ApproveSampleFeedbackReview command, CancellationToken ct)
    {
        if (features?.Value.Enabled != true) return OperationResult<Guid>.Fail("Sample feedback follow-up is disabled.");
        var reason = command.Reason?.Trim();
        if (!user.IsAuthenticated || !user.IsInRole(ApplicationRoles.Leader)
            || user.EmployeeId is not { } employee || user.CompanyId is not { } company
            || string.IsNullOrEmpty(reason) || reason.Length > 500
            || !await db.Employees.AnyAsync(x => x.EmployeeId == employee && x.CompanyId == company && x.IsActive, ct))
            return OperationResult<Guid>.Fail("Cần quyền Leader và lý do duyệt từ 1 đến 500 ký tự.");

        var scope = await visibility.BuildScopeAsync(ct);
        var request = await visibility.ApplySampleRequestVisibility(db.SampleRequests.AsNoTracking(), db.Customers.AsNoTracking(), scope)
            .SingleOrDefaultAsync(x => x.CompanyId == company && x.SampleRequestId == command.SampleRequestId && x.IsActive, ct);
        if (request is null || !await ReleaseAsync(request, employee, reason, ct))
            return OperationResult<Guid>.Fail("Yêu cầu không còn chờ duyệt hoặc nằm ngoài phạm vi của bạn.");
        return OperationResult<Guid>.Ok(request.SampleRequestId);
    }

    public async Task<int> Handle(ReleaseEligibleSampleFeedbackReviews command, CancellationToken ct)
    {
        if (features?.Value.Enabled != true) return 0;
        var waiting = await db.SampleRequests.AsNoTracking()
            .Where(x => x.IsActive && x.Status == SampleFeedbackReview.Waiting)
            .OrderBy(x => x.CreatedDate).ThenBy(x => x.SampleRequestId).ToListAsync(ct);
        var released = 0;
        foreach (var group in waiting.GroupBy(x => (x.CompanyId, x.CustomerId)))
        {
            if (await SampleFeedbackReview.CountAsync(db, group.Key.CompanyId, group.Key.CustomerId, ct)
                > CustomerFeedbackBacklog.MaximumWithoutReview) continue;
            foreach (var request in group)
            {
                if (await ReleaseAsync(request, request.CreatedBy, "Số mẫu chưa phản hồi đã giảm xuống tối đa 5.", ct))
                    released++;
            }
        }
        return released;
    }

    private async Task<bool> ReleaseAsync(SampleRequest request, Guid actor, string reason, CancellationToken ct)
    {
        if (request.Status != SampleFeedbackReview.Waiting) return false;
        var marker = await db.SampleRequestWorkflowEvents.AsNoTracking()
            .Where(x => x.CompanyId == request.CompanyId && x.SampleRequestId == request.SampleRequestId
                && x.EventType == SampleFeedbackReview.Deferred)
            .Select(x => x.Note).SingleOrDefaultAsync(ct);
        var deferred = marker is null ? null : JsonSerializer.Deserialize<DeferredSampleFeedbackReview>(marker);
        if (deferred is null) return false;
        var created = await db.SampleRequestWorkflowEvents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId && x.SampleRequestId == request.SampleRequestId
                && x.Id == deferred.CreatedEventId && x.EventType == SampleRequestWorkflowEvents.Created, ct);
        if (created is null) return false;

        await using var transaction = await db.BeginTransactionAsync(ct);
        var now = clock.Now;
        var changed = await db.SampleRequests.Where(x => x.CompanyId == request.CompanyId
                && x.SampleRequestId == request.SampleRequestId && x.IsActive && x.Status == SampleFeedbackReview.Waiting)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, deferred.InitialStatus)
                .SetProperty(x => x.UpdatedBy, actor).SetProperty(x => x.UpdatedDate, now), ct);
        if (changed == 0) return false;
        db.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(request.SampleRequestId,
            request.CompanyId, actor, now, SampleFeedbackReview.Released, note: reason));
        SampleRequestWorkflowNotificationQueue.Queue(db, created, new SendSampleRequestMessageCommand
        {
            SampleRequestId = request.SampleRequestId,
            WorkflowEventId = created.Id,
            Message = deferred.Summary,
            Type = SampleRequestNotificationType.GeneralMessage,
            TitleOverride = "Yêu cầu phối mẫu mới",
            IsInitialMessage = true,
            ExtraRecipientEmployeeIds = deferred.ExtraRecipients,
            SilentWatcherEmployeeIds = deferred.SilentWatchers,
            UseDefaultSilentWatchersWhenOmitted = true
        });
        await db.SaveChangesAsync(ct);
        await notifications.PublishAsync(new PublishNotificationRequest
        {
            CompanyId = request.CompanyId, CreatedBy = actor,
            Topic = HRM.Domain.Enums.Notifications.TopicNotifications.SampleRequestUpdated,
            Title = "Yêu cầu đã chuyển sang Lab", Message = request.ExternalId,
            Link = $"/plm/sample-requests/{request.SampleRequestId}",
            AggregateId = request.SampleRequestId, AggregateCode = request.ExternalId,
            PayloadJson = """{"sampleRequestAlertMode":"inbox"}""", SuppressWebPush = true,
            UseExactAudience = true, TargetUserIds = [request.ManagerBy]
        }, ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
