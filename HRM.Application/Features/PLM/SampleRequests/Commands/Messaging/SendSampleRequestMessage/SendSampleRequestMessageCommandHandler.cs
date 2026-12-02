using System.Text.Json;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Models;
using HRM.Application.Features.Notifications.Dtos;
using HRM.Application.Features.Notifications.Services;
using HRM.Application.Features.InternalMail.Dtos;
using HRM.Application.Features.InternalMail.Services;
using HRM.Application.Features.PLM.SampleRequests.Dtos.InternalMail;
using HRM.Application.Features.PLM.SampleRequests.DataChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.DirectPatchNotifications;
using HRM.Application.Features.PLM.SampleRequests.FormulaChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.PriceQuoteRequests;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Domain.Entities.InternalMailSchema;
using HRM.Domain.Enums.InternalMailEnums;
using HRM.Domain.Enums.Notifications;
using HRM.Domain.Enums.SampleRequests;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;

/// <summary>
/// Tao hoac tai su dung thread InternalMail trong ngu canh SampleRequest,
/// sau do phat Notification de nguoi nhan duoc bao co tin moi.
/// </summary>
internal sealed partial class SendSampleRequestMessageCommandHandler
    : IRequestHandler<SendSampleRequestMessageCommand, OperationResult<SendInternalMessageResultDto>>
{
    private const int MaxMessageLength = 2000;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IPLMWriteDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly InternalMailAreaAccessService _areas;
    private readonly INotificationService _notificationService;
    private readonly SampleRequestRecipientResolver _sampleRequestRecipientResolver;
    private readonly SampleRequestNotificationAudienceResolver _notificationAudience;
    private readonly InternalMailMentionResolver _mentions;

    public SendSampleRequestMessageCommandHandler(
        IPLMWriteDbContext dbContext,
        ICurrentUser currentUser,
        INotificationService notificationService,
        SampleRequestRecipientResolver sampleRequestRecipientResolver,
        InternalMailAreaAccessService areas,
        SampleRequestNotificationAudienceResolver notificationAudience,
        InternalMailMentionResolver mentions)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _areas = areas;
        _notificationService = notificationService;
        _sampleRequestRecipientResolver = sampleRequestRecipientResolver;
        _notificationAudience = notificationAudience;
        _mentions = mentions;
    }

    public async Task<OperationResult<SendInternalMessageResultDto>> Handle(
        SendSampleRequestMessageCommand request,
        CancellationToken cancellationToken)
    {
        if (request.SampleRequestId == Guid.Empty)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("SampleRequestId is invalid.");
        }

        if (request.ReminderAt.HasValue)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("Reminder is not supported yet.");
        }

        var message = request.Message?.Trim();
        if (string.IsNullOrWhiteSpace(message))
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("Message is required.");
        }

        if (message.Length > MaxMessageLength)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail($"Message cannot exceed {MaxMessageLength} characters.");
        }

        var workflowEvent = request.WorkflowEventId is { } eventId
            ? await _dbContext.SampleRequestWorkflowEvents.SingleOrDefaultAsync(x => x.Id == eventId &&
                x.SampleRequestId == request.SampleRequestId, cancellationToken) : null;
        if (request.WorkflowEventId.HasValue && workflowEvent is null)
            return OperationResult<SendInternalMessageResultDto>.Fail("Workflow event was not found.");
        if (request.DeferNotification && (!request.IsInitialMessage || workflowEvent is null))
            return OperationResult<SendInternalMessageResultDto>.Fail("Deferred notification requires a recorded initial summary.");
        if (request.RestoreInitialSummaryHistory && (!request.DeferNotification || !request.IsInitialMessage ||
            workflowEvent?.EventType != SampleRequestWorkflowEvents.Created))
            return OperationResult<SendInternalMessageResultDto>.Fail("Historical summary requires a recorded creation event and deferred notification.");
        var currentEmployeeId = workflowEvent?.RecordedByEmployeeId ?? _currentUser.EmployeeId;
        if (!currentEmployeeId.HasValue || currentEmployeeId.Value == Guid.Empty)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("Current employee is invalid.");
        }

        var companyId = workflowEvent?.CompanyId ?? _currentUser.CompanyId;
        if (!companyId.HasValue || companyId.Value == Guid.Empty)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("Current company is invalid.");
        }

        var sampleRequest = await _dbContext.SampleRequests
            .AsNoTracking()
            .Where(x =>
                x.SampleRequestId == request.SampleRequestId &&
                x.CompanyId == companyId.Value &&
                x.IsActive)
            .Select(x => new
            {
                x.SampleRequestId,
                x.ExternalId,
                x.CreatedDate,
                x.CompanyId,
                x.ManagerBy,
                x.LabReceivedByEmployeeId,
                x.RequestType,
                CustomerExternalId = x.Customer.ExternalId,
                ColourCode = x.Product.ColourCode,
                CategoryExternalId = x.Product.Category != null ? x.Product.Category.ExternalId : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (sampleRequest is null)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail("Sample request was not found.");
        }

        if (SampleRequestMessageRules.ShouldSuppressMessages(sampleRequest.RequestType, sampleRequest.CustomerExternalId))
        {
            return OperationResult<SendInternalMessageResultDto>.Ok(new SendInternalMessageResultDto
            {
                ConversationId = Guid.Empty,
                MessageId = Guid.Empty,
                NotificationId = Guid.Empty
            }, "Sample request does not require an internal message or notification.");
        }

        if (request.RequireExistingConversationSendAccess && !_areas.CanSendCompanyMessages &&
            !await _areas.SendableConversations().AnyAsync(c => c.CompanyId == companyId.Value &&
                c.RelatedType == InternalMailRelatedType.SampleRequest && c.RelatedId == sampleRequest.SampleRequestId,
                cancellationToken))
            return OperationResult<SendInternalMessageResultDto>.Fail("Conversation was not found.");

        var extraRecipientEmployeeIds = await ResolveExtraRecipientsAsync(
            request.ExtraRecipientEmployeeIds,
            sampleRequest.CompanyId,
            cancellationToken);

        if (!extraRecipientEmployeeIds.Success)
        {
            return OperationResult<SendInternalMessageResultDto>.Fail(extraRecipientEmployeeIds.Message ?? "Recipient is invalid.");
        }

        var useDefaultSilentWatchers = request.UseDefaultSilentWatchersWhenOmitted &&
            request.SilentWatcherEmployeeIds is null;
        IReadOnlyCollection<Guid> requestedSilentWatcherIds;
        if (useDefaultSilentWatchers)
        {
            requestedSilentWatcherIds = (await _sampleRequestRecipientResolver.ResolveDefaultSilentWatchersAsync(
                    sampleRequest.CompanyId,
                    currentEmployeeId.Value,
                    cancellationToken))
                .Select(x => x.EmployeeId)
                .ToArray();
        }
        else
        {
            var silentWatcherEmployeeIds = await ResolveExtraRecipientsAsync(
                request.SilentWatcherEmployeeIds,
                sampleRequest.CompanyId,
                cancellationToken);
            if (!silentWatcherEmployeeIds.Success)
            {
                return OperationResult<SendInternalMessageResultDto>.Fail(
                    silentWatcherEmployeeIds.Message ?? "Silent watcher is invalid.");
            }

            requestedSilentWatcherIds = silentWatcherEmployeeIds.Data ?? Array.Empty<Guid>();
        }

        if (requestedSilentWatcherIds.Contains(currentEmployeeId.Value))
        {
            return OperationResult<SendInternalMessageResultDto>.Fail(
                "The current employee cannot be a silent watcher.");
        }

        var conversation = await FindOrCreateConversationAsync(
            sampleRequest.SampleRequestId,
            sampleRequest.CompanyId,
            currentEmployeeId.Value,
            sampleRequest.ExternalId,
            sampleRequest.ColourCode,
            cancellationToken,
            request.RestoreInitialSummaryHistory ? sampleRequest.CreatedDate : null);
        if (conversation is null)
            return OperationResult<SendInternalMessageResultDto>.Fail("Conversation appeared during historical recovery; reload and retry.");

        // User pricing requests can contain quoted amounts in free text. Never publish them in General.
        // The trusted FormulaConfirmed workflow uses this topic too, but its technical notice has no price.
        if (request.Type == SampleRequestNotificationType.PriceQuoteRequest && request.WorkflowEventId is null)
            return await PublishPrivatePriceQuoteRequestAsync(conversation, request, currentEmployeeId.Value,
                message, cancellationToken);

        // Only a server-linked, persisted price event can select the private pricing group.
        // Public AreaCode/TopicOverride never grant this route.
        if (workflowEvent is not null && SampleRequestPriceFeedbackVisibility.IsPrivatePublication(workflowEvent.EventType))
        {
            if (!SampleRequestWorkflowPublicationRules.IsTrustedPublication(workflowEvent,
                    sampleRequest.SampleRequestId, sampleRequest.CompanyId, currentEmployeeId.Value,
                    await _dbContext.Employees.AsNoTracking().AnyAsync(e => e.EmployeeId == currentEmployeeId.Value &&
                        e.CompanyId == sampleRequest.CompanyId && e.IsActive, cancellationToken)))
                return OperationResult<SendInternalMessageResultDto>.Fail("Price publication requires a trusted workflow event.");
            return await PublishPrivatePriceFeedbackAsync(conversation, workflowEvent, message,
                request.TitleOverride ?? "Đã ghi nhận phản hồi giá của khách", cancellationToken);
        }

        var targetUserIds = new HashSet<Guid>(extraRecipientEmployeeIds.Data ?? Array.Empty<Guid>());
        var mentionResult = await _mentions.ResolveAsync(sampleRequest.CompanyId, conversation.InternalConversationId,
            request.MentionedEmployeeIds, cancellationToken);
        if (!mentionResult.Success)
            return OperationResult<SendInternalMessageResultDto>.Fail(mentionResult.Message!);
        var mentions = mentionResult.Data!;
        var mentionedIds = mentions.Select(m => m.EmployeeId).Where(id => id != currentEmployeeId.Value).ToArray();
        var topic = request.TopicOverride ?? ResolveTopic(request.Type);
        var audience = SampleRequestNotificationAudienceRules.For(topic, workflowEvent?.EventType);
        var labTeamIds = request.IsInitialMessage || audience.HasFlag(SampleRequestNotificationAudience.LabTeam)
            ? await _notificationAudience.ResolveAsync(sampleRequest.CompanyId, sampleRequest.SampleRequestId,
                TopicNotifications.SampleRequestMessageCreated, cancellationToken)
            : Array.Empty<Guid>();
        var notificationAudience = request.IsInitialMessage || audience == SampleRequestNotificationAudience.LabTeam ? labTeamIds
            : await _notificationAudience.ResolveAsync(sampleRequest.CompanyId,
                sampleRequest.SampleRequestId, request.TopicOverride ?? ResolveTopic(request.Type), cancellationToken,
                workflowEvent?.EventType);
        targetUserIds.UnionWith(notificationAudience);

        var defaultRecipients = await _sampleRequestRecipientResolver.ResolveDefaultMessageRecipientsAsync(
            sampleRequest.CompanyId,
            sampleRequest.CategoryExternalId,
            cancellationToken);

        foreach (var recipient in defaultRecipients.Where(x => x.Locked))
        {
            targetUserIds.Add(recipient.EmployeeId);
        }

        var salesGroupLeaderRecipients = await _sampleRequestRecipientResolver.ResolveSalesGroupLeaderRecipientsAsync(
            sampleRequest.CompanyId,
            currentEmployeeId.Value,
            cancellationToken);
        foreach (var recipient in salesGroupLeaderRecipients)
        {
            targetUserIds.Add(recipient.EmployeeId);
        }

        var salesGroupAdminRecipients = await _sampleRequestRecipientResolver.ResolveSalesGroupAdminRecipientsAsync(
            sampleRequest.CompanyId,
            currentEmployeeId.Value,
            cancellationToken);
        foreach (var recipient in salesGroupAdminRecipients)
        {
            targetUserIds.Add(recipient.EmployeeId);
        }

        var existingParticipantIds = await _dbContext.InternalConversationParticipants
            .AsNoTracking()
            .Where(x => x.InternalConversationId == conversation.InternalConversationId && x.IsActive)
            .Select(x => x.EmployeeId)
            .ToListAsync(cancellationToken);
        foreach (var employeeId in existingParticipantIds)
        {
            targetUserIds.Add(employeeId);
        }

        if (sampleRequest.ManagerBy != Guid.Empty)
        {
            targetUserIds.Add(sampleRequest.ManagerBy);
        }

        targetUserIds.Add(currentEmployeeId.Value);

        var silentWatcherIds = requestedSilentWatcherIds
            .Where(x => x != Guid.Empty && !labTeamIds.Contains(x))
            .Distinct()
            .ToArray();
        if (useDefaultSilentWatchers)
        {
            // LabAdmin hoặc người đã là recipient thường phải giữ vai trò recipient thường, không thành watcher.
            silentWatcherIds = silentWatcherIds
                .Where(x => !targetUserIds.Contains(x))
                .ToArray();
        }
        else if (silentWatcherIds.Any(targetUserIds.Contains))
        {
            return OperationResult<SendInternalMessageResultDto>.Fail(
                "A silent watcher cannot also be a message recipient.");
        }

        // Business publishers keep the existing root thread; private areas are explicitly addressed by conversation ID.
        var areaCode = InternalMailAreas.General;
        if (request.AreaCode is not null && request.AreaCode != areaCode)
            return OperationResult<SendInternalMessageResultDto>.Fail("Use the area's conversation endpoint to send private messages.");
        var trustedWorkflowPublication = SampleRequestWorkflowPublicationRules.IsTrustedPublication(workflowEvent,
            sampleRequest.SampleRequestId, sampleRequest.CompanyId, currentEmployeeId.Value,
            workflowEvent is not null && await _dbContext.Employees.AsNoTracking().AnyAsync(employee =>
                employee.EmployeeId == currentEmployeeId.Value && employee.CompanyId == sampleRequest.CompanyId && employee.IsActive,
                cancellationToken));
        if (!trustedWorkflowPublication && !await _areas.Recipients(sampleRequest.CompanyId, InternalMailAreas.General, conversation.InternalConversationId)
                .ContainsAsync(currentEmployeeId.Value, cancellationToken))
            return OperationResult<SendInternalMessageResultDto>.Fail("This product is outside your communication scope.");
        var eligible = await _areas.Recipients(sampleRequest.CompanyId, areaCode, conversation.InternalConversationId).ToHashSetAsync(cancellationToken);
        if (trustedWorkflowPublication && workflowEvent?.EventType == SampleRequestWorkflowEvents.LabDeclined)
        {
            var reviewers = await _dbContext.Employees.AsNoTracking()
                .Where(e => e.CompanyId == sampleRequest.CompanyId && e.IsActive &&
                    e.FullName == "Nguyễn Đức Hoàng Duy" && eligible.Contains(e.EmployeeId))
                .Select(e => new InternalMailMention(e.EmployeeId, e.FullName)).Take(2).ToArrayAsync(cancellationToken);
            var reviewLine = "Ban giám đốc cần xem xét.";
            if (reviewers.Length == 1)
            {
                mentions = reviewers;
                mentionedIds = reviewers.Select(e => e.EmployeeId).ToArray();
                targetUserIds.UnionWith(mentionedIds);
                reviewLine += $" @{reviewers[0].DisplayName}";
            }
            notificationAudience = notificationAudience.Append(sampleRequest.ManagerBy).Distinct().ToArray();
            message += $"\n{reviewLine}";
        }
        targetUserIds.IntersectWith(eligible);
        silentWatcherIds = silentWatcherIds.Where(eligible.Contains).ToArray();
        var participantIds = targetUserIds
            .Concat(silentWatcherIds)
            .Distinct()
            .ToArray();

        var replyToMessageId = request.ReplyToMessageId;
        if (replyToMessageId is { } replyId && replyId != Guid.Empty)
        {
            var replyExists = await _areas.Messages(areaCode)
                .AsNoTracking()
                .AnyAsync(x =>
                    x.InternalMessageId == replyId &&
                    x.InternalConversationId == conversation.InternalConversationId &&
                    !x.IsDeleted,
                    cancellationToken);
            if (!replyExists)
            {
                return OperationResult<SendInternalMessageResultDto>.Fail("Reply message was not found in this conversation.");
            }
        }

        await EnsureParticipantsAsync(
            conversation.InternalConversationId,
            currentEmployeeId.Value,
            targetUserIds,
            silentWatcherIds,
            defaultRecipients.Where(r => r.Source == SampleRequestRecipientSources.Default)
                .Select(r => r.EmployeeId)
                .Concat(labTeamIds.Where(eligible.Contains))
                .Concat(topic == TopicNotifications.SampleRequestDataChangeRequested
                    ? (extraRecipientEmployeeIds.Data ?? Array.Empty<Guid>()).Where(eligible.Contains)
                    : Array.Empty<Guid>())
                .Concat((request.TopicOverride == TopicNotifications.SampleRequestCustomerFeedbackRecorded
                    && sampleRequest.LabReceivedByEmployeeId is { } labEmployeeId
                    && notificationAudience.Contains(labEmployeeId) && eligible.Contains(labEmployeeId))
                    ? [labEmployeeId] : Array.Empty<Guid>()).ToArray(),
            cancellationToken);

        var now = request.RestoreInitialSummaryHistory ? sampleRequest.CreatedDate : DateTime.Now;
        var messageType = workflowEvent is null && request.Type == SampleRequestNotificationType.GeneralMessage
            ? InternalMessageType.Text
            : InternalMessageType.Action;

        // The initial summary already exists when its workflow job runs. Reuse it without touching
        // read states, activity timestamps or its original body; a retry must never create another message.
        var existingMessage = request.IsInitialMessage && workflowEvent is not null
            ? await _dbContext.InternalMessages.SingleOrDefaultAsync(x => x.InternalMessageId == workflowEvent.Id &&
                x.InternalConversationId == conversation.InternalConversationId, cancellationToken)
            : null;
        var internalMessage = existingMessage ?? new InternalMessage
        {
            InternalMessageId = workflowEvent?.Id ?? Guid.CreateVersion7(),
            InternalConversationId = conversation.InternalConversationId,
            SenderEmployeeId = currentEmployeeId.Value,
            MessageType = messageType,
            Body = message,
            ReplyToMessageId = replyToMessageId is { } parsedReplyId && parsedReplyId != Guid.Empty
                ? parsedReplyId
                : null,
            IsUrgent = request.IsUrgent,
            SentAt = now,
            IsEdited = false,
            IsDeleted = false
        };
        if (internalMessage.IsDeleted)
            return OperationResult<SendInternalMessageResultDto>.Fail("Initial summary was deleted.");

        var deliveryMode = SampleRequestNotificationDelivery.For(
            request.TopicOverride ?? ResolveTopic(request.Type), workflowEvent?.EventType,
            request.IsInitialMessage, request.IsUrgent || mentionedIds.Length > 0);
        if (existingMessage is null)
        {
            internalMessage.PayloadJson = JsonSerializer.Serialize(new SampleRequestThreadMessagePayload
            {
                ContentType = ResolveContentType(request),
                ConversationId = conversation.InternalConversationId,
                MessageId = internalMessage.InternalMessageId,
                SampleRequestId = sampleRequest.SampleRequestId,
                WorkflowEventId = workflowEvent?.Id,
                SampleRequestSampleTrialId = workflowEvent?.SampleRequestSampleTrialId,
                FormulaId = workflowEvent?.FormulaId,
                ExternalId = sampleRequest.ExternalId,
                Type = request.Type.ToString(),
                SaleMessage = message,
                IsUrgent = request.IsUrgent,
                SampleRequestAlertMode = deliveryMode,
                ReplyToMessageId = internalMessage.ReplyToMessageId,
                DataChangeRequest = request.DataChangeRequest,
                FormulaChangeRequest = request.FormulaChangeRequest,
                DirectPatchNotification = request.DirectPatchNotification,
                SampleReceiptAction = request.SampleReceiptAction,
                PriceQuoteRequest = request.PriceQuoteRequest
            }, PayloadJsonOptions);

            if (!request.IsInitialMessage)
                internalMessage.PayloadJson = InternalMailMentions.Write(internalMessage.PayloadJson, mentions);
            await _dbContext.InternalMessages.AddAsync(internalMessage, cancellationToken);

            conversation.LastMessageId = internalMessage.InternalMessageId;
            conversation.LastMessageAt = now;

            if (!request.RestoreInitialSummaryHistory)
            {
                await AddReadStatesAsync(
                    internalMessage.InternalMessageId,
                    currentEmployeeId.Value,
                    participantIds,
                    now,
                    cancellationToken);

                await UpdateParticipantStatesAsync(
                    conversation.InternalConversationId,
                    currentEmployeeId.Value,
                    now,
                    cancellationToken);
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        if (request.DeferNotification)
            return OperationResult<SendInternalMessageResultDto>.Ok(new SendInternalMessageResultDto
            {
                ConversationId = conversation.InternalConversationId,
                MessageId = internalMessage.InternalMessageId,
                NotificationId = Guid.Empty
            });

        var title = request.TitleOverride ?? BuildTitle(request.Type);
        var sampleRequestLink = request.LinkOverride ?? $"/plm/sample-requests/{sampleRequest.SampleRequestId}";

        var createdByName = await _dbContext.Employees
            .AsNoTracking()
            .Where(x => x.EmployeeId == currentEmployeeId.Value)
            .Select(x => x.FullName)
            .FirstOrDefaultAsync(cancellationToken);

        var notificationRecipients = await ResolveNotificationRecipientsAsync(
            conversation.InternalConversationId,
            currentEmployeeId.Value,
            request.IsInitialMessage ? request.NotificationRecipientEmployeeIdsOverride?.Union(labTeamIds.Where(eligible.Contains)).ToArray()
                : notificationAudience.Concat(extraRecipientEmployeeIds.Data ?? Array.Empty<Guid>())
                    .Where(eligible.Contains).Concat(mentionedIds).Distinct().ToArray(),
            cancellationToken);

        var targetNotificationIds = notificationRecipients.TargetEmployeeIds.Concat(mentionedIds).Distinct().ToArray();

        var notificationId = await _notificationService.PublishAsync(new PublishNotificationRequest
        {
            UseExactAudience = !request.IsInitialMessage,
            SuppressWebPush = deliveryMode == SampleRequestNotificationDelivery.Inbox,
            MentionedEmployeeIds = mentionedIds,
            CompanyId = sampleRequest.CompanyId,
            CreatedBy = currentEmployeeId.Value,
            CreatedByNameSnapshot = createdByName ?? _currentUser.UserName,
            Topic = request.TopicOverride ?? ResolveTopic(request.Type),
                    Severity = request.IsUrgent ? NotificationSeverity.Warning : NotificationSeverity.Info,
            Title = title,
            Message = $"{sampleRequest.ExternalId}: {internalMessage.Body}",
            Link = sampleRequestLink,
            AggregateId = sampleRequest.SampleRequestId,
            AggregateCode = sampleRequest.ExternalId,
            ConversationId = conversation.InternalConversationId,
            MessageId = internalMessage.InternalMessageId,
            PayloadJson = internalMessage.PayloadJson,
            TargetUserIds = targetNotificationIds,
            SilentUserIds = request.IsInitialMessage ? notificationRecipients.SilentEmployeeIds : Array.Empty<Guid>()
        }, cancellationToken);

        return OperationResult<SendInternalMessageResultDto>.Ok(new SendInternalMessageResultDto
        {
            ConversationId = conversation.InternalConversationId,
            MessageId = internalMessage.InternalMessageId,
            NotificationId = notificationId
        }, "Sent sample request message successfully.");
    }

    private async Task<OperationResult<IReadOnlyList<Guid>>> ResolveExtraRecipientsAsync(
        IReadOnlyList<Guid>? requestedEmployeeIds,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var employeeIds = requestedEmployeeIds?
            .Where(x => x != Guid.Empty)
            .Distinct()
            .ToArray() ?? Array.Empty<Guid>();

        if (employeeIds.Length == 0)
        {
            return OperationResult<IReadOnlyList<Guid>>.Ok(Array.Empty<Guid>());
        }

        var validEmployeeIds = await _dbContext.Employees
            .AsNoTracking()
            .Where(x =>
                x.CompanyId == companyId &&
                x.IsActive &&
                employeeIds.Contains(x.EmployeeId))
            .Select(x => x.EmployeeId)
            .ToListAsync(cancellationToken);

        if (validEmployeeIds.Count != employeeIds.Length)
        {
            return OperationResult<IReadOnlyList<Guid>>.Fail("Some recipients do not exist or are inactive.");
        }

        return OperationResult<IReadOnlyList<Guid>>.Ok(validEmployeeIds);
    }

    private async Task<InternalConversation?> FindOrCreateConversationAsync(
        Guid sampleRequestId,
        Guid companyId,
        Guid currentEmployeeId,
        string sampleRequestExternalId,
        string? colourCode,
        CancellationToken cancellationToken,
        DateTime? historicalCreatedAt = null)
    {
        var conversation = await _dbContext.InternalConversations
            .FirstOrDefaultAsync(x =>
                x.CompanyId == companyId &&
                x.IsActive &&
                x.RelatedType == InternalMailRelatedType.SampleRequest &&
                x.RelatedId == sampleRequestId,
                cancellationToken);

        if (conversation is not null)
        {
            // History recovery must not update membership on a root created by another request.
            return historicalCreatedAt.HasValue ? null : conversation;
        }

        conversation = new InternalConversation
        {
            InternalConversationId = Guid.CreateVersion7(),
            CompanyId = companyId,
            Subject = SampleRequestConversationSubjectService.BuildSubject(sampleRequestExternalId, colourCode),
            RelatedType = InternalMailRelatedType.SampleRequest,
            RelatedId = sampleRequestId,
            RelatedExternalId = sampleRequestExternalId,
            CreatedBy = currentEmployeeId,
            CreatedAt = historicalCreatedAt ?? DateTime.Now,
            LastMessageAt = historicalCreatedAt ?? DateTime.Now,
            IsActive = true
        };

        await _dbContext.InternalConversations.AddAsync(conversation, cancellationToken);

        // Conversation phai ton tai truoc khi gan LastMessageId de tranh chu trinh hai FK luc insert lan dau.
        await _dbContext.SaveChangesAsync(cancellationToken);

        return conversation;
    }

    private async Task EnsureParticipantsAsync(
        Guid conversationId,
        Guid senderEmployeeId,
        IReadOnlyCollection<Guid> memberParticipantIds,
        IReadOnlyCollection<Guid> silentWatcherIds,
        IReadOnlyCollection<Guid> labTeamRecipientIds,
        CancellationToken cancellationToken)
    {
        var memberIds = memberParticipantIds
            .Where(x => x != Guid.Empty)
            .ToHashSet();
        var silentWatcherIdSet = silentWatcherIds
            .Where(x => x != Guid.Empty && !memberIds.Contains(x))
            .ToHashSet();
        var participantIds = memberIds
            .Concat(silentWatcherIdSet)
            .ToHashSet();

        var existingParticipants = await _dbContext.InternalConversationParticipants.AsTracking()
            .Where(x => x.InternalConversationId == conversationId)
            .ToListAsync(cancellationToken);

        foreach (var participant in existingParticipants.Where(x => x.IsActive &&
            x.Role == InternalConversationParticipantRole.Watcher && labTeamRecipientIds.Contains(x.EmployeeId)))
        {
            participant.Role = InternalConversationParticipantRole.Member;
            participant.IsMuted = false;
        }

        foreach (var participant in existingParticipants.Where(x =>
                     !x.IsActive && participantIds.Contains(x.EmployeeId)))
        {
            participant.IsActive = true;
            participant.DeletedAt = null;
            participant.DeletedByEmployeeId = null;
            participant.IsArchived = false;
            participant.ArchivedAt = null;
            participant.Role = participant.EmployeeId == senderEmployeeId
                ? InternalConversationParticipantRole.Owner
                : silentWatcherIdSet.Contains(participant.EmployeeId)
                    ? InternalConversationParticipantRole.Watcher
                    : InternalConversationParticipantRole.Member;
            participant.IsMuted = silentWatcherIdSet.Contains(participant.EmployeeId);
        }

        var missingParticipantIds = participantIds
            .Where(x => x != Guid.Empty && !existingParticipants.Any(participant => participant.EmployeeId == x))
            .Distinct()
            .ToList();

        foreach (var employeeId in missingParticipantIds)
        {
            await _dbContext.InternalConversationParticipants.AddAsync(new InternalConversationParticipant
            {
                InternalConversationId = conversationId,
                EmployeeId = employeeId,
                Role = employeeId == senderEmployeeId
                    ? InternalConversationParticipantRole.Owner
                    : silentWatcherIdSet.Contains(employeeId)
                        ? InternalConversationParticipantRole.Watcher
                        : InternalConversationParticipantRole.Member,
                JoinedAt = DateTime.Now,
                IsArchived = false,
                IsMuted = silentWatcherIdSet.Contains(employeeId)
            }, cancellationToken);
        }
    }

    private async Task AddReadStatesAsync(
        Guid messageId,
        Guid senderEmployeeId,
        IReadOnlyCollection<Guid> participantIds,
        DateTime sentAt,
        CancellationToken cancellationToken)
    {
        foreach (var employeeId in participantIds.Where(x => x != Guid.Empty).Distinct())
        {
            await _dbContext.InternalMessageReadStates.AddAsync(new InternalMessageReadState
            {
                InternalMessageId = messageId,
                EmployeeId = employeeId,
                IsRead = employeeId == senderEmployeeId,
                ReadAt = employeeId == senderEmployeeId ? sentAt : null
            }, cancellationToken);
        }
    }

    private async Task UpdateParticipantStatesAsync(
        Guid conversationId,
        Guid senderEmployeeId,
        DateTime sentAt,
        CancellationToken cancellationToken)
    {
        await _dbContext.InternalConversationParticipants
            .Where(x =>
                x.InternalConversationId == conversationId &&
                x.EmployeeId == senderEmployeeId &&
                x.IsActive)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.LastReadAt, sentAt)
                .SetProperty(x => x.IsArchived, false)
                .SetProperty(x => x.ArchivedAt, (DateTime?)null),
                cancellationToken);

        await _dbContext.InternalConversationParticipants
            .Where(x =>
                x.InternalConversationId == conversationId &&
                x.EmployeeId != senderEmployeeId &&
                x.IsActive &&
                x.IsArchived)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.IsArchived, false)
                .SetProperty(x => x.ArchivedAt, (DateTime?)null),
                cancellationToken);
    }

    private static string BuildTitle(SampleRequestNotificationType type)
    {
        return type switch
        {
            SampleRequestNotificationType.PriceQuoteRequest => "Yêu cầu báo giá",
            SampleRequestNotificationType.ChangeRequest => "Yêu cầu thay đổi",
            SampleRequestNotificationType.UpdateRequest => "Yeu cau cap nhat mau",
            SampleRequestNotificationType.GeneralMessage => "Tin nhan ve yeu cau phoi mau",
            _ => "Tin nhan ve yeu cau phoi mau"
        };
    }

    private static string ResolveContentType(SendSampleRequestMessageCommand request)
    {
        if (request.DataChangeRequest is not null)
        {
            return SampleRequestDataChangePayloadTypes.Request;
        }

        if (request.FormulaChangeRequest is not null)
        {
            return SampleRequestFormulaChangePayloadTypes.Request;
        }

        if (request.DirectPatchNotification is not null)
        {
            return SampleRequestDirectPatchNotificationPayloadTypes.Notification;
        }

        if (request.PriceQuoteRequest is not null)
        {
            return SampleRequestPriceQuotePayloadTypes.Request;
        }

        return "InternalMailMessage";
    }

    private async Task<SampleRequestNotificationRecipients> ResolveNotificationRecipientsAsync(
        Guid conversationId,
        Guid senderEmployeeId,
        IReadOnlyCollection<Guid>? recipientEmployeeIdsOverride,
        CancellationToken cancellationToken)
    {
        var participants = await _dbContext.InternalConversationParticipants
            .AsNoTracking()
            .Where(x =>
                x.InternalConversationId == conversationId &&
                x.IsActive)
            .Select(x => new SampleRequestConversationParticipant(x.EmployeeId, x.IsMuted))
            .ToListAsync(cancellationToken);

        return SampleRequestNotificationRecipientRules.Resolve(
            senderEmployeeId,
            participants,
            recipientEmployeeIdsOverride);
    }

    private static TopicNotifications ResolveTopic(SampleRequestNotificationType type)
    {
        return type switch
        {
            SampleRequestNotificationType.PriceQuoteRequest => TopicNotifications.SampleRequestPriceQuoteRequested,
            SampleRequestNotificationType.ChangeRequest => TopicNotifications.SampleRequestChangeRequested,
            SampleRequestNotificationType.UpdateRequest => TopicNotifications.SampleRequestUpdateRequested,
            _ => TopicNotifications.SampleRequestMessageCreated
        };
    }
}
