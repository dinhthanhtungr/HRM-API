using System.Security.Cryptography;
using System.Text;
using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.Notifications.Dtos;
using HRM.Application.Features.Notifications.Services;
using HRM.Application.Features.PLM.SampleRequests.Queries;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.Notifications;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands;

/// <summary>Background reconciliation of delivered samples and quotes awaiting customer feedback.</summary>
public sealed record ProcessOverdueSampleFeedbackReminders : IRequest<int>;

internal sealed class ProcessOverdueSampleFeedbackRemindersHandler(
    IPLMWriteDbContext db, IDateTimeProvider clock, INotificationService notifications,
    Microsoft.Extensions.Options.IOptions<HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleFeedbackFeatureOptions>? features = null)
    : IRequestHandler<ProcessOverdueSampleFeedbackReminders, int>
{
    private const string ReminderEvent = "CustomerFeedbackOverdueReminderSent";

    public async Task<int> Handle(ProcessOverdueSampleFeedbackReminders command, CancellationToken ct)
    {
        if (features?.Value.Enabled != true) return 0;
        var now = clock.Now;
        var backlog = await GetOverdueCustomerFeedbackQueryHandler.ReadAsync(db, db.SampleRequests.AsNoTracking(), now.Date, ct);
        var candidates = backlog.OverdueItems.Select(item => (Item: item, Id: MarkerId(item))).ToArray();
        var markerIds = candidates.Select(x => x.Id).ToArray();
        var sent = await db.SampleRequestWorkflowEvents.AsNoTracking()
            .Where(x => markerIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
        var sentIds = sent.ToHashSet();
        var pending = candidates.Where(x => !sentIds.Contains(x.Id)).ToLookup(x => x.Item.SampleRequestId);
        var requestIds = pending.Select(x => x.Key).ToArray();
        var recipients = await db.SampleRequests.AsNoTracking().Where(x => x.IsActive && requestIds.Contains(x.SampleRequestId))
            .Where(x => db.Employees.Any(e => e.EmployeeId == x.ManagerBy && e.CompanyId == x.CompanyId && e.IsActive))
            .OrderBy(x => x.SampleRequestId).Take(50)
            .Select(x => new { x.SampleRequestId, x.CompanyId, x.ManagerBy, x.ExternalId }).ToListAsync(ct);

        foreach (var recipient in recipients)
        {
            var items = pending[recipient.SampleRequestId];
            foreach (var entry in items)
            {
                db.SampleRequestWorkflowEvents.Add(new SampleRequestWorkflowEvent
                {
                    Id = entry.Id, CompanyId = recipient.CompanyId, SampleRequestId = recipient.SampleRequestId,
                    SampleRequestSampleTrialId = entry.Item.TrialId, EventType = ReminderEvent,
                    OccurredAt = entry.Item.SentAt, RecordedAt = now
                });
            }

            var breakdown = string.Join(", ", items.GroupBy(x => x.Item.Kind)
                .Select(x => $"{x.Count()} {Label(x.Key)}"));
            await notifications.PublishAsync(new PublishNotificationRequest
            {
                CompanyId = recipient.CompanyId, CreatedBy = recipient.ManagerBy,
                Topic = TopicNotifications.SampleRequestUpdated, Severity = NotificationSeverity.Warning,
                Title = "Yêu cầu phối mẫu cần phản hồi",
                Message = $"{recipient.ExternalId} đã quá 7 ngày chưa có phản hồi về {breakdown}. Vui lòng ghi nhận phản hồi của khách.",
                Link = $"/plm/sample-requests/{recipient.SampleRequestId}",
                PayloadJson = """{"sampleRequestAlertMode":"inbox"}""",
                SuppressWebPush = true,
                AggregateId = recipient.SampleRequestId, AggregateCode = recipient.ExternalId,
                UseExactAudience = true, TargetUserIds = [recipient.ManagerBy]
            }, ct);
        }

        return recipients.Count;
    }

    private static Guid MarkerId(OverdueCustomerFeedbackItem item) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{ReminderEvent}:{item.SampleRequestId:N}:{item.TrialId:N}:{item.Kind}:{item.SentAt.Ticks}")).AsSpan(0, 16));

    private static string Label(string kind) => kind switch
    {
        "Quotation" => "báo giá",
        "ColorChip" => "chip",
        _ => "mẫu"
    };
}
