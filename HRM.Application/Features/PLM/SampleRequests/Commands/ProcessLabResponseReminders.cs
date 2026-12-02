using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.Notifications.Dtos;
using HRM.Application.Features.Notifications.Services;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.InternalMailEnums;
using HRM.Domain.Enums.Notifications;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands;

public sealed record ProcessLabResponseReminders(bool Preview) : IRequest<int>;

internal sealed class ProcessLabResponseRemindersHandler(IPLMWriteDbContext db, IDateTimeProvider clock,
    SampleRequestNotificationAudienceResolver audience, INotificationService notifications)
    : IRequestHandler<ProcessLabResponseReminders, int>
{
    internal const string Marker = "LabInitialResponseReminderSent";

    internal static IQueryable<SampleRequest> Due(IQueryable<SampleRequest> requests, DateTime now)
    {
        var deadline = now.AddHours(-24);
        return requests.Where(s => s.IsActive && s.CreatedDate >= SampleFlowRules.StartsAt && s.CreatedDate <= deadline &&
            s.Status != "Completed" && s.Status != "Cancelled" && s.Status != "LabDeclined" && s.Status != SampleFeedbackReview.Waiting &&
            s.ExpectedPriceQuoteDate == null && s.ExpectedDeliveryDate == null && s.RealDeliveryDate == null &&
            !s.SampleRequestSampleTrials.Any(t => t.IsActive && (t.SentDate != null || !string.IsNullOrWhiteSpace(t.LabNote))) &&
            !s.WorkflowEvents.Any(e => e.CompanyId == s.CompanyId && (e.EventType == Marker ||
                e.EventType == SampleRequestWorkflowEvents.LabDeclined || e.EventType == SampleRequestLabPauseRules.Rejected ||
                e.EventType == SampleRequestWorkflowEvents.FormulaConfirmed || e.EventType == SampleRequestWorkflowEvents.SampleSent ||
                e.EventType == SampleRequestWorkflowEvents.LabNote && !string.IsNullOrWhiteSpace(e.Note))));
    }

    public async Task<int> Handle(ProcessLabResponseReminders command, CancellationToken ct)
    {
        var now = clock.Now;
        var requests = Due(db.SampleRequests.AsNoTracking(), now)
            .Where(s => s.Customer.CompanyId == s.CompanyId && s.Product.CompanyId == s.CompanyId);
        var candidates = await requests.OrderBy(s => s.CreatedDate).ThenBy(s => s.SampleRequestId)
            .Select(s => new { s.SampleRequestId, s.CompanyId, s.RequestType, CustomerCode = s.Customer.ExternalId })
            .ToListAsync(ct);
        var count = 0;
        foreach (var row in candidates)
        {
            if (SampleRequestMessageRules.ShouldSuppressMessages(row.RequestType, row.CustomerCode)) continue;
            var targets = await audience.ResolveAsync(row.CompanyId, row.SampleRequestId, TopicNotifications.SampleRequestLabResponseDue, ct);
            if (targets.Count == 0) continue;
            if (command.Preview) { count++; continue; }
            var sample = await requests.Where(s => s.CompanyId == row.CompanyId && s.SampleRequestId == row.SampleRequestId)
                .Select(s => new { s.SampleRequestId, s.CompanyId, s.ExternalId, s.CreatedDate, s.CreatedBy,
                    s.Product.ColourCode, s.Product.Name, Customer = s.Customer.CustomerName,
                    Sale = s.ManagerByNavigation.CompanyId == s.CompanyId ? s.ManagerByNavigation.FullName : null,
                    Conversation = db.InternalConversations.Where(c => c.CompanyId == s.CompanyId && c.IsActive &&
                        c.RelatedType == InternalMailRelatedType.SampleRequest && c.RelatedId == s.SampleRequestId)
                        .OrderBy(c => c.InternalConversationId).Select(c => (Guid?)c.InternalConversationId).FirstOrDefault() })
                .SingleOrDefaultAsync(ct);
            if (sample is null) continue;
            // NotificationService saves the marker and inbox/outbox in the same scoped DbContext transaction.
            // Concurrent publishers contend on the deterministic workflow-event primary key.
            var markerId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{Marker}:{sample.CompanyId:N}:{sample.SampleRequestId:N}")).AsSpan(0, 16));
            db.SampleRequestWorkflowEvents.Add(new SampleRequestWorkflowEvent { Id = markerId, CompanyId = sample.CompanyId,
                SampleRequestId = sample.SampleRequestId, EventType = Marker, OccurredAt = now, RecordedAt = now });
            await notifications.PublishAsync(new PublishNotificationRequest {
                CompanyId = sample.CompanyId, CreatedBy = sample.CreatedBy, CreatedByNameSnapshot = "Hệ thống",
                Topic = TopicNotifications.SampleRequestLabResponseDue, Severity = NotificationSeverity.Warning,
                Title = sample.ExternalId, AggregateId = sample.SampleRequestId, AggregateCode = sample.ExternalId,
                Message = $"Lab chưa phản hồi sau 24 giờ. Mẫu {sample.ColourCode} · {sample.Name}. Sale: {sample.Sale}. Khách hàng: {sample.Customer}. Tạo lúc {sample.CreatedDate:HH:mm dd/MM/yyyy}. Vui lòng cập nhật ngày dự kiến, ghi lưu ý Lab hoặc từ chối kèm lý do.",
                Link = $"/plm/sample-requests/lab-work?bucket=all&keyword={Uri.EscapeDataString(sample.ExternalId)}",
                PayloadJson = JsonSerializer.Serialize(new { sampleRequestId = sample.SampleRequestId, rootConversationId = sample.Conversation }),
                UseExactAudience = true, TargetUserIds = targets
            }, ct);
            if (++count == 50) break;
        }
        return count;
    }
}
