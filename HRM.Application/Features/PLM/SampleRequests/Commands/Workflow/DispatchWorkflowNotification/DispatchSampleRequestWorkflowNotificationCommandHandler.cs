using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Persistence.CRM.CustomerCare;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.Formulas.Services;
using HRM.Application.Features.InternalMail.Dtos;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.Notifications;
using HRM.Domain.Enums.SampleRequests;
using HRM.Domain.Enums.InternalMailEnums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands.DispatchWorkflowNotification;

internal sealed class DispatchSampleRequestWorkflowNotificationCommandHandler(IPLMWriteDbContext db, ISender sender, FormulaPricingReviewService pricingReview, ICRMReadDbContext crm)
    : IRequestHandler<DispatchSampleRequestWorkflowNotificationCommand, OperationResult<Guid>>
{
    public async Task<OperationResult<Guid>> Handle(DispatchSampleRequestWorkflowNotificationCommand request, CancellationToken ct)
    {
        var job = await db.OutboxMessages.SingleOrDefaultAsync(x => x.Id == request.OutboxId &&
            x.Type == SampleRequestWorkflowNotificationQueue.OutboxType && x.ProcessedAt == null, ct);
        if (job is null) return Fail(WorkflowNotificationFailureCode.JobUnavailable);
        var payload = JsonSerializer.Deserialize<WorkflowNotificationPayload>(job.PayloadJson);
        if (payload is null) return Fail(WorkflowNotificationFailureCode.InvalidPayload);
        var evt = await db.SampleRequestWorkflowEvents.SingleOrDefaultAsync(x => x.Id == payload.EventId &&
            x.CompanyId == payload.CompanyId, ct);
        if (evt is null || evt.RecordedByEmployeeId is not { } actor ||
            !await db.Employees.AnyAsync(x => x.EmployeeId == actor && x.CompanyId == evt.CompanyId && x.IsActive, ct))
            return Fail(WorkflowNotificationFailureCode.EventActorUnavailable);
        if (evt.NotificationId.HasValue) return OperationResult<Guid>.Ok(evt.Id);
        // Consume old queued outcome-only notices without creating a redundant pricing message.
        if (!SampleRequestWorkflowPublicationRules.ShouldPublishMessage(evt))
            return OperationResult<Guid>.Ok(evt.Id);
        var source = await db.SampleRequests.AsNoTracking()
            .Where(x => x.SampleRequestId == evt.SampleRequestId && x.CompanyId == evt.CompanyId)
            .SingleOrDefaultAsync(ct);
        if (evt.EventType == SampleFlowRules.DeliveryReady)
        {
            if (source?.IsActive != true) return OperationResult<Guid>.Ok(evt.Id);
            var readiness = await SampleFlowStateReader.ReadAsync(db, crm, source, true, false, ct);
            if (!readiness.HasPendingDeliveryPlan || !readiness.AllowedActions.Contains("Send") ||
                readiness.FormulaId != evt.FormulaId)
                return OperationResult<Guid>.Ok(evt.Id);
        }
        // Successful no-op also consumes previously queued tracking notices for legacy records.
        if (source is not null && !SampleRequestWorkflowPublicationRules.ShouldDispatch(source.CreatedDate, evt.EventType) &&
            !await db.SampleRequestWorkflowEvents.AnyAsync(e => e.CompanyId == evt.CompanyId && e.SampleRequestId == evt.SampleRequestId &&
                e.EventType == SampleFollowUpRules.Started && e.RecordedAt <= evt.RecordedAt, ct))
            return OperationResult<Guid>.Ok(evt.Id);

        // Never repoint an old General message to a new pricing copy: that would sever its visibility link.
        // Keep persisted history untouched and require an explicit operational review instead.
        if (SampleRequestPriceFeedbackVisibility.IsPrivatePublication(evt.EventType) && evt.MessageId is { } historicalMessageId &&
            !await db.InternalMessages.AsNoTracking().AnyAsync(m => m.InternalMessageId == historicalMessageId &&
                m.Conversation.CompanyId == evt.CompanyId && m.Conversation.IsActive &&
                m.Conversation.RelatedType == InternalMailRelatedType.ConversationPricing &&
                db.InternalConversations.Any(root => root.InternalConversationId == m.Conversation.RelatedId &&
                    root.CompanyId == evt.CompanyId && root.IsActive &&
                    root.RelatedType == InternalMailRelatedType.SampleRequest && root.RelatedId == evt.SampleRequestId), ct))
            return Fail(WorkflowNotificationFailureCode.HistoricalPricePublicationRequiresReview);

        var title = evt.EventType switch
        {
            SampleFlowRules.StandardPriceApproved => "BGD đã duyệt giá chuẩn",
            SampleRequestWorkflowEvents.LabNote => "Lưu ý từ Lab gửi Sale",
            "LabFormulaConfirmed" => "Lab đã xác nhận công thức",
            "LabStandardReceived" => "Lab đã nhận mẫu chuẩn",
            "CustomerPriceAccepted" => "Khách đã đồng ý giá",
            "CustomerPriceAcceptanceRevoked" => "Đã thu hồi ghi nhận đồng ý giá",
            "SampleSent" => "Lab đã gửi mẫu",
            "CustomerFeedbackRecorded" => "Đã ghi nhận phản hồi khách",
            DeliveryOptions.RecordSampleBatchFeedbackCommandHandler.EventType => "Đã ghi nhận phản hồi mẫu theo đợt",
            SampleFlowRules.PriceFeedbackShared => "Đã ghi nhận phản hồi của khách",
            SampleFlowRules.DeliveryReady => "Lab đã có thể gửi chip hoặc mẫu",
            SampleFlowRules.QuotationFinalized => "Lab đã hoàn thành công thức báo giá",
            SampleFlowRules.ChipFinalized => "Lab đã chốt công thức theo mẫu khách chọn",
            SampleFlowRules.ChipReopened => "Lab đã mở lại công thức chip",
            SampleFlowRules.KgRequested => "Sale yêu cầu chạy mẫu theo kg",
            SampleFlowRules.ChipRequested => "Sale yêu cầu gửi chip",
            SampleFlowRules.ChipThenSampleRequested => "Sale yêu cầu chip và mẫu kg",
            SampleRequestWorkflowEvents.LabDeclined => "Lab từ chối yêu cầu",
            SampleRequestLabPauseRules.Rejected => "Lab từ chối — tạm dừng yêu cầu",
            SampleRequestLabPauseRules.Resumed => "Sale mở lại yêu cầu",
            SampleFlowRules.LabFinalizationRequested => "Sale nhắn Lab chốt công thức để lên đơn",
            SampleFlowRules.ChipFinalizationRequested => "Sale nhờ Lab chốt công thức chip để lên đơn",
            SampleFlowRules.ChipFollowUpDeferred => "Sale tiếp tục theo dõi khách sau khi duyệt chip",
            SampleFlowRules.CompletionDeferred => "Sale thu lại yêu cầu hoàn thành và tiếp tục theo dõi khách",
            SampleFlowRules.LowerPriceRequested => "Sale yêu cầu Lab phát triển phương án giá thấp hơn",
            SampleFlowRules.PriceFollowUpDeferred => "Sale tiếp tục chờ khách phản hồi giá",
            SampleFlowRules.CompletedWithoutTrial => "Sale đã hoàn thành yêu cầu",
            SampleFlowRules.PriceRejected => "Khách chưa đồng ý giá",
            SampleFlowRules.PriceNoResponse => "Chưa có phản hồi giá của khách",
            _ => "Cập nhật yêu cầu phối mẫu"
        };
        var sharedFeedback = evt.EventType == SampleFlowRules.PriceFeedbackShared;
        var topic = evt.EventType == SampleRequestWorkflowEvents.LabNote ? TopicNotifications.SampleRequestLabNoteRecorded : sharedFeedback ? TopicNotifications.SampleRequestCustomerFeedbackRecorded : payload.Topic ?? (evt.EventType == "CustomerFeedbackRecorded"
            ? TopicNotifications.SampleRequestCustomerFeedbackRecorded
            : TopicNotifications.SampleRequestMessageCreated);
        var trial = evt.SampleRequestSampleTrialId is { } trialId
            ? await db.SampleRequestSampleTrials.AsNoTracking().Where(x => x.SampleRequestSampleTrialId == trialId &&
                x.SampleRequestId == evt.SampleRequestId).Select(x => (int?)x.TrialNo).SingleOrDefaultAsync(ct) : null;
        var priceEvent = SampleRequestPriceFeedbackVisibility.IsPrivatePublication(evt.EventType);
        // Private notes/reference stay in the pricing group; explicit companion notes alone go to General.
        var parent = sharedFeedback && evt.RelatedEventId.HasValue
            ? await db.SampleRequestWorkflowEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == evt.RelatedEventId &&
                x.CompanyId == evt.CompanyId && x.SampleRequestId == evt.SampleRequestId, ct) : null;
        var formulaId = evt.FormulaId ?? parent?.FormulaId;
        var productId = source?.ProductId;
        var formulaCode = formulaId.HasValue ? await db.Formulas.AsNoTracking().Where(x => x.FormulaId == formulaId &&
            x.CompanyId == evt.CompanyId && (!productId.HasValue || x.ProductId == productId))
            .Select(x => x.ExternalId).SingleOrDefaultAsync(ct) : null;
        string? next = null;
        var actionable = false;
        if (sharedFeedback && !payload.FeedbackNoteUpdated && source?.IsActive == true && SampleFlowRules.IsOpen(source.Status))
        {
            var flow = await SampleFlowStateReader.ReadAsync(db, crm, source, true, false, ct);
            actionable = flow.HasPendingDeliveryPlan && flow.AllowedActions.Contains("Send");
            if (flow.HasPendingDeliveryPlan)
            {
                if (flow.RequestedKg is > 0)
                {
                    var events = await db.SampleRequestWorkflowEvents.AsNoTracking()
                        .Where(x => x.CompanyId == evt.CompanyId && x.SampleRequestId == evt.SampleRequestId)
                        .OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id).ToListAsync(ct);
                    var trials = await db.SampleRequestSampleTrials.AsNoTracking().Where(x =>
                        x.SampleRequestId == evt.SampleRequestId && x.IsActive).ToListAsync(ct);
                    var includeChip = ChipThenSampleRules.NeedsChipRecord(source, flow.FormulaId, events, trials);
                    next = $"Lab cần gửi mẫu {flow.RequestedKg:0.####} kg{(includeChip ? " kèm chip" : "")}.";
                }
                else if (flow.DeliveryKind == "ColorChip")
                {
                    next = "Lab cần gửi chip.";
                }
                if (next is not null && !actionable)
                    next = next.TrimEnd('.') + " khi đủ điều kiện gửi.";
            }
        }
        if (!payload.FeedbackNoteUpdated && source?.IsActive == true && SampleFlowRules.IsOpen(source.Status) &&
            !sharedFeedback && !priceEvent &&
            evt.EventType is SampleFlowRules.QuotationFinalized or SampleFlowRules.ChipFinalized)
        {
            var flow = await SampleFlowStateReader.ReadAsync(db, crm, source, false, false, ct);
            next = WorkflowMessageText.Next(flow.Stage);
        }
        if (evt.EventType == SampleRequestWorkflowEvents.FeedbackRecorded && source?.IsActive == true &&
            SampleFlowRules.IsOpen(source.Status))
        {
            var flow = await SampleFlowStateReader.ReadAsync(db, crm, source, true, false, ct);
            if (flow.Stage is "ReworkChip" or "ReworkSample")
            {
                actionable = true;
                title = flow.Stage == "ReworkChip" ? "Lab cần làm lại công thức theo phản hồi chip" : "Lab cần làm lại công thức theo phản hồi mẫu";
            }
        }
        if (evt.EventType == SampleFlowRules.CompletedWithoutTrial && !string.IsNullOrWhiteSpace(source?.ExternalId))
            title = "Yêu cầu đã hoàn thành · " + source.ExternalId;
        var text = WorkflowMessageText.Build(evt, parent, title, formulaCode, next, payload.FeedbackNoteUpdated, payload.Message, trial);
        title = text.Title;
        var body = text.Body;
        if (evt.EventType == SampleFlowRules.StandardPriceApproved)
        {
            var approver = await db.Employees.AsNoTracking().Where(e => e.EmployeeId == actor && e.CompanyId == evt.CompanyId)
                .Select(e => e.FullName).SingleOrDefaultAsync(ct);
            body = $"{payload.Message}\nCông thức: {formulaCode}\nNgười duyệt: {approver}";
        }
        if (body.Length > 2000) body = body[..1999];
        OperationResult<SendInternalMessageResultDto> result;
        if (evt.EventType == "LabFormulaConfirmed" && evt.FormulaId is { } confirmedFormulaId)
        {
            var formula = await db.Formulas.AsNoTracking().SingleOrDefaultAsync(x => x.FormulaId == confirmedFormulaId &&
                x.CompanyId == evt.CompanyId && x.IsActive, ct);
            if (formula is null) return Fail(WorkflowNotificationFailureCode.FormulaUnavailable);
            result = await pricingReview.SendAsync(evt.SampleRequestId, formula.ProductId, evt.CompanyId,
                formula.FormulaId, formula.ExternalId, formula.Name, payload.MaterialsChanged, ct, evt.Id);
        }
        else result = await sender.Send(new SendSampleRequestMessageCommand
        {
            SampleRequestId = evt.SampleRequestId, WorkflowEventId = evt.Id,
            Type = payload.Type, Message = body, TopicOverride = topic,
            IsUrgent = actionable,
            LinkOverride = evt.EventType switch
            {
                SampleFlowRules.LabFinalizationRequested or SampleFlowRules.ChipFinalizationRequested
                    or SampleFlowRules.ChipFinalized or SampleFlowRules.QuotationFinalized
                    => $"/plm/sample-requests/{evt.SampleRequestId}?tab=formulas",
                SampleFlowRules.DeliveryReady or SampleFlowRules.ChipRequested or SampleFlowRules.KgRequested
                    or SampleFlowRules.ChipThenSampleRequested or SampleFlowRules.PriceFeedbackShared
                    => $"/plm/sample-requests/{evt.SampleRequestId}?focus=workflow",
                SampleRequestWorkflowEvents.FeedbackRecorded when actionable
                    => $"/plm/sample-requests/{evt.SampleRequestId}?tab=formulas",
                _ => null
            },
            TitleOverride = priceEvent || sharedFeedback || (evt.EventType == SampleRequestWorkflowEvents.FeedbackRecorded && actionable)
                ? title : payload.Title ?? title,
            IsInitialMessage = payload.IsInitialMessage,
            NotificationRecipientEmployeeIdsOverride = payload.Recipients,
            ExtraRecipientEmployeeIds = payload.ExtraRecipients ?? [],
            SilentWatcherEmployeeIds = payload.SilentWatchers,
            UseDefaultSilentWatchersWhenOmitted = payload.UseDefaultSilentWatchers
        }, ct);
        if (!result.Success || result.Data is null)
            return Fail(WorkflowNotificationFailureRules.FromMessage(result.Message));
        if (result.Data.MessageId != Guid.Empty)
        {
            evt.MessageId = result.Data.MessageId;
            evt.ConversationId = result.Data.ConversationId;
            evt.NotificationId = result.Data.NotificationId == Guid.Empty ? null : result.Data.NotificationId;
        }
        if (source?.IsActive == true &&
            evt.EventType is SampleRequestWorkflowEvents.FormulaConfirmed or SampleFlowRules.StandardPriceApproved
                or SampleFlowRules.QuotationFinalized or SampleFlowRules.ChipFinalized or SampleRequestLabPauseRules.Resumed)
            await QueueReadyDeliveryAsync(source, evt, actor, ct);

        await db.SaveChangesAsync(ct);
        return OperationResult<Guid>.Ok(evt.Id);
    }

    private async Task QueueReadyDeliveryAsync(
        SampleRequest source,
        SampleRequestWorkflowEvent trigger, Guid actor, CancellationToken ct)
    {
        var flow = await SampleFlowStateReader.ReadAsync(db, crm, source, true, false, ct);
        if (!flow.HasPendingDeliveryPlan || !flow.AllowedActions.Contains("Send")) return;
        var events = await db.SampleRequestWorkflowEvents.AsNoTracking()
            .Where(e => e.CompanyId == trigger.CompanyId && e.SampleRequestId == trigger.SampleRequestId)
            .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).ToListAsync(ct);
        // Let a later handoff describe the current action instead of replaying an outdated trigger.
        if (events.TakeWhile(e => e.Id != trigger.Id).Any(e => e.EventType is
            SampleFlowRules.PriceFeedbackShared or SampleFlowRules.DeliveryReady or
            SampleFlowRules.KgRequested or SampleFlowRules.ChipRequested or SampleFlowRules.ChipThenSampleRequested or
            SampleRequestWorkflowEvents.FormulaConfirmed or SampleFlowRules.StandardPriceApproved or
            SampleFlowRules.QuotationFinalized or SampleFlowRules.ChipFinalized or SampleRequestLabPauseRules.Resumed)) return;

        var plan = ChipThenSampleRules.LatestPlan(events);
        var delivery = "chip";
        if (flow.RequestedKg is > 0)
        {
            var trials = await db.SampleRequestSampleTrials.AsNoTracking()
                .Where(t => t.SampleRequestId == trigger.SampleRequestId && t.IsActive).ToListAsync(ct);
            var includeChip = ChipThenSampleRules.NeedsChipRecord(source, flow.FormulaId, events, trials);
            delivery = $"mẫu {flow.RequestedKg:0.####} kg{(includeChip ? " kèm chip" : "")}";
        }

        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"sample-delivery-ready:{source.SampleRequestId:N}:{plan?.Id:N}:{flow.FormulaId:N}")).AsSpan(0, 16));
        if (events.Any(e => e.Id == id)) return;
        var ready = SampleRequestWorkflowEvents.Create(source.SampleRequestId, trigger.CompanyId, actor,
            DateTime.Now, SampleFlowRules.DeliveryReady, formulaId: flow.FormulaId);
        ready.Id = id;
        ready.RelatedEventId = trigger.Id;
        db.SampleRequestWorkflowEvents.Add(ready);
        SampleRequestWorkflowNotificationQueue.Queue(db, ready, new SendSampleRequestMessageCommand
        {
            Message = $"Đã sẵn sàng gửi {delivery}.",
            TitleOverride = $"Sẵn sàng gửi {delivery}"
        });
    }
    private static OperationResult<Guid> Fail(WorkflowNotificationFailureCode code)
        => OperationResult<Guid>.Fail(code.ToString());
}
