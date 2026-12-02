using HRM.Application.Abstractions.Commons.Time;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.InternalMail.Dtos;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.DataChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.SampleTrials;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Domain.Enums.Notifications;
using HRM.Domain.Enums.SampleRequests;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands.RecordSampleRequestSampleTrialCustomerFeedback;

internal sealed class RecordSampleRequestSampleTrialCustomerFeedbackCommandHandler
    : IRequestHandler<RecordSampleRequestSampleTrialCustomerFeedbackCommand, OperationResult<Guid>>
{
    private const int MaxCustomerReplyStatusLength = 100;
    private const int MaxCustomerReplyNoteLength = 5000;

    private readonly IPLMWriteDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly ICustomerVisibilityService _visibilityService;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISender _sender;
    private readonly ICurrentUserPermissionService _permissions;

    public RecordSampleRequestSampleTrialCustomerFeedbackCommandHandler(
        IPLMWriteDbContext dbContext,
        ICurrentUser currentUser,
        ICustomerVisibilityService visibilityService,
        IDateTimeProvider dateTimeProvider,
        ISender sender, ICurrentUserPermissionService permissions)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _visibilityService = visibilityService;
        _dateTimeProvider = dateTimeProvider;
        _sender = sender;
        _permissions = permissions;
    }

    public async Task<OperationResult<Guid>> Handle(
        RecordSampleRequestSampleTrialCustomerFeedbackCommand request,
        CancellationToken cancellationToken)
    {
        if (request.SampleRequestId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("SampleRequestId is invalid.");
        }

        if (!_currentUser.IsAuthenticated || !_permissions.HasPermission(ApplicationPermissions.PLM.ManageSampleSaleWorkflow))
        {
            return OperationResult<Guid>.Fail("You are not allowed to record customer feedback for sample trials.");
        }

        if (_currentUser.EmployeeId is not { } employeeId || employeeId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("Current employee is invalid.");
        }

        if (!IsAllowedFeedbackStatus(request.Status))
        {
            return OperationResult<Guid>.Fail("Status must be WaitingCustomerFeedback, Approved, Failed or Cancelled.");
        }

        var replyStatus = TrimToNull(request.CustomerReplyStatus);
        var replyNote = TrimToNull(request.CustomerReplyNote);
        if (request.Status == SampleTrialStatus.Cancelled && replyNote is null)
            return OperationResult<Guid>.Fail("A cancellation reason is required in CustomerReplyNote.");
        if (replyStatus is { Length: > MaxCustomerReplyStatusLength })
        {
            return OperationResult<Guid>.Fail($"CustomerReplyStatus cannot exceed {MaxCustomerReplyStatusLength} characters.");
        }

        if (replyNote is { Length: > MaxCustomerReplyNoteLength })
        {
            return OperationResult<Guid>.Fail($"CustomerReplyNote cannot exceed {MaxCustomerReplyNoteLength} characters.");
        }

        if (request.Status is SampleTrialStatus.Approved or SampleTrialStatus.Failed or SampleTrialStatus.Cancelled &&
            string.IsNullOrWhiteSpace(replyStatus))
        {
            return OperationResult<Guid>.Fail("CustomerReplyStatus is required for final customer feedback.");
        }

        var scope = await _visibilityService.BuildScopeAsync(cancellationToken);
        var visibleSampleRequests = _visibilityService.ApplySampleRequestVisibility(
            _dbContext.SampleRequests.AsQueryable(),
            _dbContext.Customers.AsNoTracking(),
            scope);

        var sampleRequest = await visibleSampleRequests
            .AsTracking()
            .FirstOrDefaultAsync(x => x.SampleRequestId == request.SampleRequestId, cancellationToken);
        if (sampleRequest is null)
            return OperationResult<Guid>.Fail("Sample request was not found or is outside your scope.");
        if (await Services.Workflow.SampleRequestLabPauseRules.IsPausedAsync(_dbContext, scope.CompanyId, sampleRequest.SampleRequestId, cancellationToken))
            return OperationResult<Guid>.Fail(Services.Workflow.SampleRequestLabPauseRules.PausedMessage);
        var canAct = request.Status == SampleTrialStatus.Cancelled
            ? await SampleSaleWorkflowAccess.CustomersAllowedForCancellation(_dbContext.Customers.AsNoTracking(), _currentUser, _permissions, scope)
                .AnyAsync(c => c.CustomerId == sampleRequest.CustomerId, cancellationToken)
            : SampleSaleWorkflowAccess.CanActFor(_currentUser, _permissions, sampleRequest.ManagerBy, scope);
        if (!canAct)
        {
            return OperationResult<Guid>.Fail("Sample request was not found or is outside your scope.");
        }

        if (!await _dbContext.Employees.AsNoTracking().AnyAsync(x => x.EmployeeId == employeeId && x.CompanyId == scope.CompanyId && x.IsActive, cancellationToken))
            return OperationResult<Guid>.Fail("Current employee is not active in this company.");

        var trial = await _dbContext.SampleRequestSampleTrials
            .Include(x => x.Formula)
            .Where(x =>
                x.SampleRequestId == sampleRequest.SampleRequestId &&
                x.IsActive)
            .OrderByDescending(x => x.TrialNo)
            .FirstOrDefaultAsync(cancellationToken);
        if (trial is null)
        {
            return OperationResult<Guid>.Fail("No active sample trial is waiting for customer feedback.");
        }

        if (await _dbContext.SampleRequestWorkflowEvents.AsNoTracking().AnyAsync(e => e.CompanyId == scope.CompanyId && e.SampleRequestId == sampleRequest.SampleRequestId &&
            e.SampleRequestSampleTrialId == trial.SampleRequestSampleTrialId && e.EventType == SampleRequestWorkflowEvents.SampleSent && e.RelatedEventId != null &&
            _dbContext.SampleRequestWorkflowEvents.Any(b => b.Id == e.RelatedEventId && b.EventType == DeliveryOptions.SampleDeliveryRules.BatchSent), cancellationToken))
            return OperationResult<Guid>.Fail("Record this option through its delivery batch.");
        if (request.ExpectedUpdatedDate.HasValue && trial.UpdatedDate != request.ExpectedUpdatedDate.Value)
        {
            return OperationResult<Guid>.Fail("Sample trial was changed by another user. Reload before saving.");
        }

        if (!CanRecordFromCurrentStatus(trial.Status, request.Status))
        {
            return OperationResult<Guid>.Fail("Customer feedback can only be recorded for a sample that is awaiting customer feedback.");
        }

        var feedbackValidationError = SampleTrialFeedbackRules.Validate(sampleRequest.Status, trial.Status, request.Status);
        if (feedbackValidationError is not null)
            return OperationResult<Guid>.Fail(feedbackValidationError);

        var currentWorkflow = !await SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken);
        if (trial.DeliveryKind == SampleDeliveryKind.ColorChip && currentWorkflow &&
            request.Status is SampleTrialStatus.Approved or SampleTrialStatus.Failed &&
            await _dbContext.SampleRequestSampleTrials.AnyAsync(x => x.IsActive && x.FormulaId == trial.FormulaId &&
                x.SampleRequest.CompanyId == sampleRequest.CompanyId && x.DeliveredSampleQuantityKg > 0 && x.SentDate != null, cancellationToken))
            return OperationResult<Guid>.Fail("This formula has already been sent in kg and cannot be reopened by chip feedback.");

        if (request.Status == SampleTrialStatus.Approved)
        {
            var approvalValidationError = SampleRequestSampleTrialApprovalRules.Validate(
                trial,
                trial.FormulaId ?? Guid.Empty);
            if (approvalValidationError is not null)
            {
                return OperationResult<Guid>.Fail(approvalValidationError);
            }
        }

        var now = _dateTimeProvider.Now;
        var oldSampleRequestStatus = sampleRequest.Status;
        var replyDate = request.CustomerReplyDate ?? now;
        trial.Status = request.Status;
        trial.CustomerReplyStatus = replyStatus;
        trial.CustomerReplyDate = replyDate;
        trial.CustomerReplyByEmployeeId = employeeId;
        trial.CustomerReplyNote = replyNote;
        trial.UpdatedBy = employeeId;
        trial.UpdatedDate = now;

        var formulaExternalId = trial.Formula?.ExternalId ?? string.Empty;
        if (request.Status == SampleTrialStatus.Approved)
        {
            var productFormulas = await _dbContext.Formulas
                .Where(x =>
                    x.ProductId == sampleRequest.ProductId &&
                    x.CompanyId == scope.CompanyId &&
                    x.IsActive)
                .ToListAsync(cancellationToken);

            var completeRequest = true;
            if (currentWorkflow && trial.DeliveryKind == SampleDeliveryKind.TrialSample)
            {
                var priceEvents = await _dbContext.SampleRequestWorkflowEvents.AsNoTracking().Where(e => e.CompanyId == scope.CompanyId &&
                    e.SampleRequestId == sampleRequest.SampleRequestId).OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).ToListAsync(cancellationToken);
                completeRequest = KgSampleCompletionRules.HasRequiredPriceAcceptance(sampleRequest, priceEvents);
            }
            SampleRequestSampleTrialApprovalRules.ApplyApproved(
                sampleRequest,
                trial,
                productFormulas,
                employeeId,
                now,
                replyStatus!,
                replyNote,
                replyDate, currentWorkflow, completeRequest);
        }
        else if (request.Status == SampleTrialStatus.Failed && SampleTrialFeedbackRules.CanReopen(sampleRequest.Status))
        {
            if (trial.DeliveryKind == SampleDeliveryKind.ColorChip && currentWorkflow)
                SampleFlowRules.ApplyChipReply(sampleRequest, trial, SampleTrialStatus.Failed, employeeId, now);
            else
            {
                SampleRequestStatusTransitionRules.MarkCustomerFailed(sampleRequest);
                if (currentWorkflow && trial.DeliveryKind == SampleDeliveryKind.TrialSample && trial.Formula is not null)
                {
                    trial.Formula.Status = HRM.Domain.Enums.Products.FormulaStatus.Rework.ToString();
                    trial.Formula.UpdatedBy = employeeId;
                    trial.Formula.UpdatedDate = now;
                }
            }
        }
        else if (request.Status == SampleTrialStatus.Cancelled)
        {
            SampleRequestStatusTransitionRules.MarkCustomerCancelled(sampleRequest);
        }

        sampleRequest.UpdatedBy = employeeId;
        sampleRequest.UpdatedDate = now;
        await SampleRequestDataChangeAuditHelper.AddStatusTransitionAuditIfChangedAsync(
            _dbContext.AuditLogs,
            sampleRequest,
            oldSampleRequestStatus,
            employeeId,
            now,
            "SampleTrialCustomerFeedback",
            cancellationToken);
        var feedbackEvent = SampleRequestWorkflowEvents.Create(sampleRequest.SampleRequestId, scope.CompanyId,
            employeeId, now, SampleRequestWorkflowEvents.FeedbackRecorded, replyDate, replyNote,
            trial.FormulaId, trial.SampleRequestSampleTrialId);
        _dbContext.SampleRequestWorkflowEvents.Add(feedbackEvent);
        HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleRequestWorkflowNotificationQueue.Queue(_dbContext, feedbackEvent,
            new SendSampleRequestMessageCommand
            {
                SampleRequestId = sampleRequest.SampleRequestId,
                Type = SampleRequestNotificationType.GeneralMessage,
                Message = $"Phản hồi khách hàng cho yêu cầu {sampleRequest.ExternalId}, lần thử {trial.TrialNo}. Công thức: {formulaExternalId}. Kết quả: {replyStatus}. {replyNote}",
                TopicOverride = request.Status == SampleTrialStatus.Cancelled ? TopicNotifications.SampleRequestCancelled : TopicNotifications.SampleRequestCustomerFeedbackRecorded,
                TitleOverride = request.Status == SampleTrialStatus.Cancelled ? "Yêu cầu phối mẫu đã hủy" : "Phản hồi khách hàng về mẫu đã gửi"
            });
        await _dbContext.SaveChangesAsync(cancellationToken);

        return OperationResult<Guid>.Ok(trial.SampleRequestSampleTrialId, "Recorded customer feedback successfully.");
    }

    private Task<OperationResult<SendInternalMessageResultDto>> SendFeedbackMessageAsync(
        Guid sampleRequestId,
        string sampleRequestExternalId,
        int trialNo,
        string formulaExternalId,
        SampleTrialStatus status,
        string? customerReplyStatus,
        string? customerReplyNote,
        CancellationToken cancellationToken)
    {
        var outcome = status switch
        {
            SampleTrialStatus.Approved => "Khach hang da chap nhan mau. Cong thuc da duoc hoan thanh.",
            SampleTrialStatus.Failed => "Khach hang chua dat mau. Lab vui long phat trien va gui lai mau.",
            SampleTrialStatus.Cancelled => "Khach hang da dung/tu choi yeu cau mau.",
            _ => "Sale da ghi nhan phan hoi cua khach hang dang cho xu ly."
        };

        var note = string.IsNullOrWhiteSpace(customerReplyNote) ? string.Empty : $" Ghi chu: {customerReplyNote}";
        return _sender.Send(new SendSampleRequestMessageCommand
        {
            SampleRequestId = sampleRequestId,
            Type = SampleRequestNotificationType.GeneralMessage,
            Message = $"Phan hoi khach hang cho yeu cau phoi mau {sampleRequestExternalId}, lan thu {trialNo}. Cong thuc: {formulaExternalId}. Trang thai: {customerReplyStatus}. {outcome}{note}",
            TopicOverride = status == SampleTrialStatus.Cancelled
                ? TopicNotifications.SampleRequestCancelled
                : TopicNotifications.SampleRequestCustomerFeedbackRecorded,
            TitleOverride = status == SampleTrialStatus.Cancelled
                ? "Yêu cầu phối mẫu đã hủy"
                : "Phan hoi khach hang ve mau da gui"
        }, cancellationToken);
    }

    private static bool IsAllowedFeedbackStatus(SampleTrialStatus status)
        => status is SampleTrialStatus.WaitingCustomerFeedback or
            SampleTrialStatus.Approved or
            SampleTrialStatus.Failed or
            SampleTrialStatus.Cancelled;

    private static bool CanRecordFromCurrentStatus(SampleTrialStatus currentStatus, SampleTrialStatus requestedStatus)
    {
        if (currentStatus is SampleTrialStatus.SampleSent or SampleTrialStatus.PriceQuote)
        {
            return true;
        }

        return currentStatus == SampleTrialStatus.WaitingCustomerFeedback &&
            requestedStatus is SampleTrialStatus.Approved or SampleTrialStatus.Failed or SampleTrialStatus.Cancelled;
    }

    private static string? TrimToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
