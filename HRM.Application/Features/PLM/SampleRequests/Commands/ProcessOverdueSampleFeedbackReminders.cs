using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Domain.Enums.InternalMailEnums;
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
    SampleRequestNotificationAudienceResolver audience,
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
        var recipients = await db.SampleRequests.AsNoTracking().Where(r => r.IsActive && requestIds.Contains(r.SampleRequestId)
                && r.Customer.CompanyId == r.CompanyId && r.Customer.IsActive == true && r.Product.CompanyId == r.CompanyId)
            .OrderBy(r => r.SampleRequestId)
            .Select(r => new { r.SampleRequestId, r.CompanyId, r.ExternalId, r.CreatedBy,
                CustomerCode = r.Customer.ExternalId, r.Customer.CustomerName, r.Product.ColourCode, r.Product.Name,
                Owners = r.Customer.CustomerAssignments.Where(a => a.CompanyId == r.CompanyId && a.IsActive &&
                    a.Employee.IsActive && a.Employee.CompanyId == r.CompanyId && a.Group.CompanyId == r.CompanyId)
                    .OrderBy(a => a.Employee.FullName).Select(a => a.Employee.FullName).ToList() })
            .ToListAsync(ct);

        var published = 0;
        foreach (var recipient in recipients)
        {
            var items = pending[recipient.SampleRequestId];
            var targets = await audience.ResolveAsync(recipient.CompanyId, recipient.SampleRequestId, TopicNotifications.SampleRequestSaleFeedbackDue, ct);
            if (targets.Count == 0) continue;
            var source = await db.InternalConversations.AsNoTracking()
                .Where(c => c.CompanyId == recipient.CompanyId && c.IsActive &&
                    c.RelatedType == InternalMailRelatedType.SampleRequest && c.RelatedId == recipient.SampleRequestId)
                .OrderBy(c => c.CreatedAt).ThenBy(c => c.InternalConversationId)
                .Select(c => new { c.InternalConversationId, MessageId = c.Messages.Where(m => !m.IsDeleted)
                    .OrderBy(m => m.SentAt).ThenBy(m => m.InternalMessageId).Select(m => (Guid?)m.InternalMessageId).FirstOrDefault() })
                .FirstOrDefaultAsync(ct);
            var detail = await DescribeAsync(recipient.CompanyId, recipient.SampleRequestId, items.Select(x => x.Item).ToArray(), ct);
            var summary = $"{recipient.ExternalId} · {recipient.CustomerCode} · {recipient.CustomerName}\n{recipient.ColourCode} · {recipient.Name}\nSale: {string.Join(", ", recipient.Owners.Distinct())}";
            var message = $"{summary}\n{detail}";
            foreach (var entry in items)
            {
                db.SampleRequestWorkflowEvents.Add(new SampleRequestWorkflowEvent
                {
                    Id = entry.Id, CompanyId = recipient.CompanyId, SampleRequestId = recipient.SampleRequestId,
                    SampleRequestSampleTrialId = entry.Item.TrialId, EventType = ReminderEvent,
                    OccurredAt = entry.Item.SentAt, RecordedAt = now
                });
            }

            await notifications.PublishAsync(new PublishNotificationRequest
            {
                CompanyId = recipient.CompanyId, CreatedBy = recipient.CreatedBy, CreatedByNameSnapshot = "Hệ thống",
                Topic = TopicNotifications.SampleRequestSaleFeedbackDue, Severity = NotificationSeverity.Warning,
                Title = "Yêu cầu phối mẫu cần phản hồi",
                Message = message.Length <= HRM.Domain.Entities.Notifications.Notification.MaxMessageLength ? message : recipient.ExternalId,
                Link = $"/plm/sample-requests/sale-work?bucket=all&keyword={Uri.EscapeDataString(recipient.ExternalId)}",
                PayloadJson = JsonSerializer.Serialize(new { sampleRequestAlertMode = "inbox", rootConversationId = source?.InternalConversationId,
                    originalMessageId = source?.MessageId, sampleRequestId = recipient.SampleRequestId,
                    fullMessage = message.Length > HRM.Domain.Entities.Notifications.Notification.MaxMessageLength ? message : null }),
                SuppressWebPush = true,
                AggregateId = recipient.SampleRequestId, AggregateCode = recipient.ExternalId,
                UseExactAudience = true, TargetUserIds = targets
            }, ct);
            if (++published == 50) break;
        }

        return published;
    }

    private static Guid MarkerId(OverdueCustomerFeedbackItem item) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{ReminderEvent}:{item.SampleRequestId:N}:{item.TrialId:N}:{item.Kind}:{item.SentAt.Ticks}")).AsSpan(0, 16));

    private async Task<string> DescribeAsync(Guid company, Guid request, IReadOnlyList<OverdueCustomerFeedbackItem> items, CancellationToken ct)
    {
        var lines = items.Where(x => x.Kind == "Quotation")
            .Select(x => $"Báo giá · {x.SentAt:dd/MM/yyyy} · Trễ {x.DaysOverdue} ngày").ToList();
        var due = items.Where(x => x.TrialId.HasValue).ToDictionary(x => x.TrialId!.Value);
        if (due.Count == 0) return string.Join("\n", lines);
        var trials = await db.SampleRequestSampleTrials.AsNoTracking()
            .Where(t => t.SampleRequestId == request && t.IsActive)
            .OrderBy(t => t.TrialNo).ThenBy(t => t.SampleRequestSampleTrialId)
            .Select(t => new { Id = t.SampleRequestSampleTrialId, t.TrialNo, t.DeliveredSampleQuantityKg,
                Code = t.Formula != null && t.Formula.CompanyId == company ? t.Formula.ExternalId : null,
                Batch = db.SampleRequestWorkflowEvents.Where(e => e.CompanyId == company && e.SampleRequestId == request &&
                    e.EventType == SampleRequestWorkflowEvents.SampleSent && e.SampleRequestSampleTrialId == t.SampleRequestSampleTrialId)
                    .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).Select(e => e.RelatedEventId).FirstOrDefault() })
            .ToListAsync(ct);
        foreach (var batch in trials.GroupBy(t => t.Batch ?? t.Id))
        {
            var options = batch.Select((trial, i) => (trial, number: i + 1)).Where(x => due.ContainsKey(x.trial.Id)).ToArray();
            if (options.Length == 0) continue;
            var first = due[options[0].trial.Id];
            lines.Add($"{(first.Kind == "ColorChip" ? "Chip" : "Mẫu kg")} · Đợt gửi {first.SentAt:dd/MM/yyyy} · Trễ {first.DaysOverdue} ngày");
            foreach (var (trial, number) in options)
                lines.Add(string.Join(" · ", new[] { $"Option {number}", trial.Code,
                    trial.DeliveredSampleQuantityKg > 0 ? $"{trial.DeliveredSampleQuantityKg:0.###} kg" : null }.Where(s => s != null)));
        }
        return string.Join("\n", lines);
    }
}
