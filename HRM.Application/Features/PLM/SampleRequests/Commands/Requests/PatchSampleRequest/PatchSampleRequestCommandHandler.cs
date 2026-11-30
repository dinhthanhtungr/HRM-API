using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.PLM.CustomerLabels.Services;
using System.Text.Json;
using System.Text.RegularExpressions;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Models;
using HRM.Application.Commons.Patching;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.InternalMail.Dtos;
using HRM.Application.Features.CRM.Quotations.Services;
using HRM.Application.Features.PLM.SampleRequests.Commands;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.DataChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.Dtos.InternalMail;
using HRM.Application.Features.PLM.SampleRequests.FormulaChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Domain.Enums.Notifications;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.InternalMailEnums;
using HRM.Domain.Enums.Products;
using HRM.Domain.Enums.SampleRequests;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SampleRequests.Commands.PatchSampleRequest;

internal sealed class PatchSampleRequestCommandHandler
    : IRequestHandler<PatchSampleRequestCommand, OperationResult<Guid>>
{
    private const string DataChangeApprovalAuditReason = "SampleRequestDataChangeApproval";
    private const string DirectPatchAuditReason = "SampleRequestDirectPatch";
    private const int MaxCancellationReasonLength = 2000;
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlySet<string> SampleRequestClearFields = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "sample_request.expected_quantity",
        "sample_request.expected_price",
        "sample_request.sample_quantity",
        "sample_request.number_delivery_sample_date",
        "sample_request.customer_product_code",
        "sample_request.request_delivery_date",
        "sample_request.lab_received_date",
        "sample_request.expected_delivery_date",
        "sample_request.real_delivery_date",
        "sample_request.request_test_sample_date",
        "sample_request.response_delivery_date",
        "sample_request.expected_price_quote_date",
        "sample_request.real_price_quote_date",
        "sample_request.info_type",
        "sample_request.other_comment",
        "sample_request.sale_comment",
        "sample_request.additional_comment",
        "sample_request.formula_id"
    };

    private static readonly IReadOnlySet<string> ProductClearFields = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "product.colour_code",
        "product.name",
        "product.colour_name",
        "product.additive",
        "product.usage_rate",
        "product.delta_e",
        "product.requirement",
        "product.expiry_type",
        "product.storage_condition",
        "product.lab_comment",
        "product.procedure",
        "product.recycle_rate",
        "product.taical_rate",
        "product.application",
        "product.product_usage",
        "product.polymer_matched_in",
        "product.code",
        "product.end_user",
        "product.food_safety",
        "product.rohs_standard",
        "product.reach_standard",
        "product.max_temp",
        "product.weather_resistance",
        "product.light_condition",
        "product.visual_test",
        "product.return_sample",
        "product.grs_consumer_type",
        "product.weight",
        "product.unit",
        "product.other_comment"
    };

    private readonly IPLMWriteDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly ICustomerVisibilityService _visibilityService;
    private readonly SampleRequestConversationSubjectService _conversationSubjectService;
    private readonly DraftQuotationProductSnapshotSyncService _draftQuotationProductSnapshotSyncService;
    private readonly ISender _sender;
    private readonly ICurrentUserPermissionService _permissions;
    private readonly CustomerLabelColorCodeSyncService _labelCodeSync;

    public PatchSampleRequestCommandHandler(
        IPLMWriteDbContext dbContext,
        ICurrentUser currentUser,
        ICustomerVisibilityService visibilityService,
        SampleRequestConversationSubjectService conversationSubjectService,
        DraftQuotationProductSnapshotSyncService draftQuotationProductSnapshotSyncService,
        ISender sender,
        ICurrentUserPermissionService permissions,
        CustomerLabelColorCodeSyncService? labelCodeSync = null)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _visibilityService = visibilityService;
        _conversationSubjectService = conversationSubjectService;
        _draftQuotationProductSnapshotSyncService = draftQuotationProductSnapshotSyncService;
        _sender = sender;
        _permissions = permissions;
        _labelCodeSync = labelCodeSync ?? new CustomerLabelColorCodeSyncService(dbContext);
    }


    public async Task<OperationResult<Guid>> Handle(
        PatchSampleRequestCommand request,
        CancellationToken cancellationToken)
    {


        if (request.SampleRequestId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("SampleRequestId is invalid.");
        }

        var companyId = _currentUser.CompanyId;
        if (!companyId.HasValue || companyId.Value == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("Current company is invalid.");
        }

        var clearFields = NormalizeClearFields(request.ClearFields);
        var changesUsageOrExpiry = request.UsageRate.HasValue || request.ExpiryType is not null ||
            clearFields.Contains("product.usage_rate") || clearFields.Contains("product.expiry_type");
        if (changesUsageOrExpiry &&
            !_currentUser.IsInAnyRole(ApplicationRoleSets.PLM.ProductUsageAndExpiryEditors))
        {
            return OperationResult<Guid>.Fail(
                "Chỉ Developer, LabUser và President được thay đổi tỷ lệ sử dụng và loại hạn dùng.");
        }
        if (request.GRSConsumerType.HasValue && !Enum.IsDefined(request.GRSConsumerType.Value))
        {
            return OperationResult<Guid>.Fail("GRSConsumerType is invalid.");
        }

        var clearValidationError = ValidateClearFields(request, clearFields);
        if (clearValidationError is not null)
        {
            return OperationResult<Guid>.Fail(clearValidationError);
        }

        var changesLabProgress = request.LabReceivedDate.HasValue ||
            request.IsDelayed.HasValue ||
            clearFields.Contains("sample_request.lab_received_date");
        if ((request.LabReceivedDate.HasValue || clearFields.Contains("sample_request.lab_received_date")) &&
            !_permissions.HasPermission(ApplicationPermissions.PLM.ReceiveLabStandard))
            return OperationResult<Guid>.Fail("Only an authorized Lab user can record laboratory standard receipt.");
        if (changesLabProgress &&
            (request.IsDataChangeApproval ||
             (!_currentUser.IsInAnyRole(ApplicationRoleSets.PLM.SampleRequestLabProgressEditors) &&
              !(!request.IsDelayed.HasValue && _permissions.HasPermission(ApplicationPermissions.PLM.ReceiveLabStandard)))))
        {
            return OperationResult<Guid>.Fail("Only Lab, Developer or President can update Lab receipt and delay.");
        }
        if (request.LabReceivedDate.HasValue &&
            (request.LabReceivedDate.Value > DateTime.Now.AddMinutes(5) ||
             request.LabReceivedDate.Value == DateTime.MinValue))
        {
            return OperationResult<Guid>.Fail("LabReceivedDate is invalid or in the future.");
        }
        if (changesLabProgress &&
            (!_currentUser.EmployeeId.HasValue || _currentUser.EmployeeId.Value == Guid.Empty))
        {
            return OperationResult<Guid>.Fail("Current employee is invalid.");
        }

        var sampleRequestVisibilityScope = await _visibilityService.BuildScopeAsync(cancellationToken);
        // Mọi SaleUser trong cùng công ty được PATCH hồ sơ nội bộ KH_VIETAUS.
        // Chỉ mở đúng internal-customer flag; ownership của khách thường và mọi business guard vẫn giữ nguyên.
        sampleRequestVisibilityScope = SampleRequestMutationVisibilityRules.Resolve(
            sampleRequestVisibilityScope,
            _currentUser.IsInRole(ApplicationRoles.Sales.SaleUser));
        var sampleRequest = await _visibilityService.ApplySampleRequestVisibility(
                _dbContext.SampleRequests.Where(x => x.SampleRequestId == request.SampleRequestId),
                _dbContext.Customers.AsNoTracking(),
                sampleRequestVisibilityScope)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

        if (sampleRequest is null)
        {
            return OperationResult<Guid>.Fail("Sample request was not found.");
        }
        if (await Services.Workflow.SampleRequestLabPauseRules.IsPausedAsync(_dbContext, companyId.Value, sampleRequest.SampleRequestId, cancellationToken))
            return OperationResult<Guid>.Fail(Services.Workflow.SampleRequestLabPauseRules.PausedMessage);

        if (HRM.Application.Features.PLM.Shared.Rules.SemiFinishedRequestRules.IsSemiFinished(sampleRequest.RequestType)
            || HRM.Application.Features.PLM.Shared.Rules.SemiFinishedRequestRules.IsSemiFinished(request.RequestType))
            return OperationResult<Guid>.Fail("Hồ sơ bán thành phẩm chỉ được cập nhật qua luồng NVL nội bộ.");
        if (sampleRequest.Status == "LabDeclined")
            return OperationResult<Guid>.Fail("Use an additional-work request to resume a Lab-declined request.");
        if (sampleRequest.Status == Services.Workflow.SampleFeedbackReview.Waiting)
            return OperationResult<Guid>.Fail("Yêu cầu đang chờ Leader duyệt vì khách còn mẫu chưa phản hồi.");
        var priceStatusError = SampleRequestCustomerPriceRules.ValidateStatusPatch(sampleRequest.Status, request.Status);
        if (priceStatusError is not null) return OperationResult<Guid>.Fail(priceStatusError);
        if (IsStatus(request.Status, SampleRequestStatus.Cancelled) &&
            !await SampleSaleWorkflowAccess.CustomersAllowedForCancellation(_dbContext.Customers.AsNoTracking(),
                _currentUser, _permissions, sampleRequestVisibilityScope)
                .AnyAsync(c => c.CustomerId == sampleRequest.CustomerId, cancellationToken))
            return OperationResult<Guid>.Fail("Only the customer's responsible Sale or an authorized customer Sale manager can cancel this request.");
        if (IsStatus(request.Status, SampleRequestStatus.Cancelled))
        {
            if (IsStatus(sampleRequest.Status, SampleRequestStatus.Completed))
                return OperationResult<Guid>.Fail("Completed sample requests cannot be cancelled.");
            if (string.IsNullOrWhiteSpace(request.CancellationReason))
                return OperationResult<Guid>.Fail("CancellationReason is required to cancel a sample request.");
            if (request.CancellationReason.Trim().Length > MaxCancellationReasonLength)
                return OperationResult<Guid>.Fail($"CancellationReason cannot exceed {MaxCancellationReasonLength} characters.");
            if (_currentUser.EmployeeId is not { } cancellationActor || cancellationActor == Guid.Empty)
                return OperationResult<Guid>.Fail("Current employee is invalid.");
        }
        var quotationToColourSet = SampleRequestCustomerPriceRules.IsQuotation(sampleRequest.InfoType) &&
            request.InfoType is not null && SampleRequestCustomerPriceRules.IsColourSet(request.InfoType);
        var convertedSampleKg = clearFields.Contains("sample_request.sample_quantity")
            ? 0 : request.SampleQuantity ?? sampleRequest.SampleQuantity ?? 0;
        if (quotationToColourSet)
        {
            if (!Services.Workflow.SampleFlowRules.IsOpen(sampleRequest.Status))
                return OperationResult<Guid>.Fail("Use Change plan to request chips on a closed quotation.");
            if (!_currentUser.IsAuthenticated || _currentUser.EmployeeId is not { } conversionActor ||
                !await _dbContext.Employees.AsNoTracking().AnyAsync(e => e.EmployeeId == conversionActor && e.CompanyId == companyId.Value && e.IsActive, cancellationToken))
                return OperationResult<Guid>.Fail("Current employee is not active in this company.");
            var sets = Regex.Match(request.InfoType!.Trim(), @"\((\d+)\)$", RegexOptions.CultureInvariant);
            if (!sets.Success || !int.TryParse(sets.Groups[1].Value, out var count) || count is < 1 or > 30 ||
                !double.IsFinite(convertedSampleKg) || convertedSampleKg is < 0 or > 999999999)
                return OperationResult<Guid>.Fail("Enter 1 to 30 chip sets and a valid non-negative sample quantity.");
            if (await _dbContext.SampleRequestSampleTrials.AnyAsync(t => t.SampleRequestId == sampleRequest.SampleRequestId &&
                t.IsActive && t.SentDate != null, cancellationToken))
                return OperationResult<Guid>.Fail("Use Change plan on this request after sample delivery.");
        }
        var changesPriceConditions = request.InfoType is not null || request.SampleQuantity.HasValue || request.ExpectedPrice.HasValue ||
            clearFields.Contains("sample_request.info_type") || clearFields.Contains("sample_request.sample_quantity") ||
            clearFields.Contains("sample_request.expected_price");
        if (!await Services.Workflow.SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken) &&
            ((request.SampleQuantity.HasValue && request.SampleQuantity != sampleRequest.SampleQuantity) ||
             clearFields.Contains("sample_request.sample_quantity")) &&
            await _dbContext.SampleRequestSampleTrials.AnyAsync(x => x.SampleRequestId == sampleRequest.SampleRequestId && x.IsActive && x.SentDate != null, cancellationToken))
            return OperationResult<Guid>.Fail("Use the request-trial-sample workflow action after chip delivery.");
        var changesRealPriceQuoteDate = request.RealPriceQuoteDate.HasValue || clearFields.Contains("sample_request.real_price_quote_date");
        if (changesRealPriceQuoteDate &&
            (!SampleSaleWorkflowAccess.CanActFor(_currentUser, _permissions, sampleRequest.ManagerBy, sampleRequestVisibilityScope) ||
             _currentUser.EmployeeId is not { } quoteActor || !await _dbContext.Employees.AsNoTracking().AnyAsync(
                 x => x.EmployeeId == quoteActor && x.CompanyId == companyId.Value && x.IsActive, cancellationToken)))
            return OperationResult<Guid>.Fail("You cannot record the quotation date for this Sale owner.");

        var managedPriceWorkflow = changesPriceConditions && await SampleRequestCustomerPriceAudit.IsManagedAsync(
            _dbContext, companyId.Value, sampleRequest.SampleRequestId, cancellationToken);
        if (managedPriceWorkflow &&
            (clearFields.Contains("sample_request.info_type") ||
             (request.InfoType is not null && !SampleRequestCustomerPriceRules.IsColourSet(request.InfoType) &&
              !SampleRequestCustomerPriceRules.IsQuotation(request.InfoType))))
            return OperationResult<Guid>.Fail("Select Quotation or ColorSampleSet as the request type.");
        if (managedPriceWorkflow && !quotationToColourSet && request.InfoType is not null &&
            SampleRequestCustomerPriceRules.IsQuotation(request.InfoType) != SampleRequestCustomerPriceRules.IsQuotation(sampleRequest.InfoType))
            return OperationResult<Guid>.Fail("Create a revised request to change between Quotation and ColorSampleSet.");
        var latestPriceAudit = managedPriceWorkflow
            ? await SampleRequestCustomerPriceAudit.LatestAsync(_dbContext, companyId.Value, sampleRequest.SampleRequestId, cancellationToken)
            : null;
        if (latestPriceAudit is not null && SampleRequestCustomerPriceAudit.Read(latestPriceAudit).IsActive &&
            ((!quotationToColourSet && ((request.InfoType is not null && request.InfoType.Trim() != sampleRequest.InfoType) ||
             (request.SampleQuantity.HasValue && request.SampleQuantity != sampleRequest.SampleQuantity) ||
             clearFields.Contains("sample_request.info_type") || clearFields.Contains("sample_request.sample_quantity"))) ||
             (request.ExpectedPrice.HasValue && request.ExpectedPrice != sampleRequest.ExpectedPrice) ||
             clearFields.Contains("sample_request.expected_price")))
            return OperationResult<Guid>.Fail("Revoke customer price confirmation before changing accepted request conditions; use a revised request after sample delivery.");

        if (changesLabProgress)
        {
            var employeeExists = await _dbContext.Employees.AsNoTracking().AnyAsync(
                x => x.EmployeeId == _currentUser.EmployeeId!.Value &&
                     x.CompanyId == companyId.Value && x.IsActive,
                cancellationToken);
            if (!employeeExists)
            {
                return OperationResult<Guid>.Fail("Current employee was not found in this company.");
            }
        }

        if (!request.IsDataChangeApproval &&
            SampleRequestLabApprovalRules.RequiresLabApproval(request) &&
            !_currentUser.IsInAnyRole(ApplicationRoleSets.PLM.ProductTechnicalEditors))
        {
            return OperationResult<Guid>.Fail(
                "Food safety, RoHS and REACH changes must be submitted for Lab approval.");
        }

        var selectsSentSampleFormula =
            request.FormulaId is { } requestedFormulaId &&
            requestedFormulaId != Guid.Empty &&
            IsStatus(sampleRequest.Status, SampleRequestStatus.SampleSent);

        // Chọn Formula Lab vừa đề xuất là xác nhận cuối cùng khi hồ sơ đang chờ cập nhật Formula.
        var acceptsFormulaUpdateByFormulaSelection =
            request.FormulaId is { } formulaUpdateFormulaId &&
            formulaUpdateFormulaId != Guid.Empty &&
            IsStatus(sampleRequest.Status, SampleRequestStatus.FormulaUpdateRequested);

        var requiresFormulaSelectionAuthorization =
            selectsSentSampleFormula || acceptsFormulaUpdateByFormulaSelection;

        if (selectsSentSampleFormula &&
            !await Services.Workflow.SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken))
            return OperationResult<Guid>.Fail("Use the workflow completion action or customer feedback; formula selection cannot complete a sent request.");

        if (IsStatus(request.Status, SampleRequestStatus.SampleSent) ||
            (IsStatus(request.Status, SampleRequestStatus.Completed) &&
             !acceptsFormulaUpdateByFormulaSelection))
        {
            return OperationResult<Guid>.Fail(
                "Use the Formula send-sample action or sample-trial customer feedback action for this lifecycle status.");
        }

        if (acceptsFormulaUpdateByFormulaSelection &&
            request.Status is not null &&
            !IsStatus(request.Status, SampleRequestStatus.Completed))
        {
            return OperationResult<Guid>.Fail(
                "Selecting the proposed formula for a FormulaUpdateRequested request can only complete its approval lifecycle.");
        }

        var originalStatus = sampleRequest.Status;

        if (request.ExpectedUpdatedDate.HasValue &&
            sampleRequest.UpdatedDate.HasValue &&
            sampleRequest.UpdatedDate.Value.Ticks != request.ExpectedUpdatedDate.Value.Ticks)
        {
            return OperationResult<Guid>.Fail("Sample request was changed by another user. Please reload before saving.");
        }

        if (request.CustomerId.HasValue)
        {
            PatchHelper.SetGuidIfValid(
                request.CustomerId,
                () => sampleRequest.CustomerId,
                value => sampleRequest.CustomerId = value);
        }

        if (request.ManagerBy.HasValue)
        {
            PatchHelper.SetGuidIfValid(
                request.ManagerBy,
                () => sampleRequest.ManagerBy,
                value => sampleRequest.ManagerBy = value);
        }

        if (request.ProductId is { } productId && productId != Guid.Empty)
        {
            var productCategoryExternalId = await _dbContext.Products
                .AsNoTracking()
                .Where(x =>
                    x.ProductId == productId &&
                    x.CompanyId == companyId.Value &&
                    x.IsActive)
                .Select(x => x.Category!.ExternalId)
                .FirstOrDefaultAsync(cancellationToken);

            if (productCategoryExternalId is null)
            {
                return OperationResult<Guid>.Fail("Product does not exist or is inactive.");
            }

            if (!SampleRequestProductCategoryRules.IsCanonical(productCategoryExternalId))
            {
                return OperationResult<Guid>.Fail("Bạn đang chọn loại sản phẩm củ.");
            }

            sampleRequest.ProductId = productId;
        }

        if (request.FormulaId is { } formulaId && formulaId != Guid.Empty)
        {
            var formula = await _dbContext.Formulas
                .AsNoTracking()
                .Where(x =>
                    x.FormulaId == formulaId &&
                    x.CompanyId == companyId.Value &&
                    x.IsActive)
                .Select(x => new { x.FormulaId, x.ProductId })
                .FirstOrDefaultAsync(cancellationToken);

            if (formula is null)
            {
                return OperationResult<Guid>.Fail("Formula does not exist or is inactive.");
            }

            if (formula.ProductId != sampleRequest.ProductId)
            {
                return OperationResult<Guid>.Fail("Formula does not belong to this sample request product.");
            }

            if (requiresFormulaSelectionAuthorization)
            {
                var isFormulaSelector =
                    _currentUser.IsInAnyRole(ApplicationRoleSets.PLM.FormulaSelectors);
                var isLabUser =
                    selectsSentSampleFormula &&
                    _currentUser.IsInRole(ApplicationRoles.Lab.LabUser);
                string? customerExternalId = null;

                if (!isFormulaSelector && isLabUser)
                {
                    customerExternalId = await _dbContext.Customers
                        .AsNoTracking()
                        .Where(x =>
                            x.CustomerId == sampleRequest.CustomerId &&
                            x.CompanyId == companyId.Value &&
                            x.IsActive == true)
                        .Select(x => x.ExternalId)
                        .FirstOrDefaultAsync(cancellationToken);
                }

                if (!SampleRequestFormulaSelectionRules.CanSelectFormula(
                        isFormulaSelector,
                        isLabUser,
                        sampleRequest.RequestType,
                        customerExternalId))
                {
                    return OperationResult<Guid>.Fail(
                        "You are not allowed to select a formula for this sample request.");
                }

                if (_currentUser.EmployeeId is not { } employeeId || employeeId == Guid.Empty)
                {
                    return OperationResult<Guid>.Fail("Current employee is invalid.");
                }

                var canAccessSampleRequest = await _visibilityService.ApplySampleRequestVisibility(
                        _dbContext.SampleRequests.AsNoTracking(),
                        _dbContext.Customers.AsNoTracking(),
                        sampleRequestVisibilityScope)
                    .AnyAsync(
                        x => x.SampleRequestId == sampleRequest.SampleRequestId,
                        cancellationToken);
                if (!canAccessSampleRequest)
                {
                    return OperationResult<Guid>.Fail(
                        "Sample request was not found or is outside your customer scope.");
                }

                if (acceptsFormulaUpdateByFormulaSelection)
                {
                    var pendingFormulaUpdateValidationError = await ValidatePendingFormulaUpdateSelectionAsync(
                        sampleRequest.SampleRequestId,
                        companyId.Value,
                        formulaId,
                        cancellationToken);
                    if (pendingFormulaUpdateValidationError is not null)
                    {
                        return OperationResult<Guid>.Fail(pendingFormulaUpdateValidationError);
                    }
                }

                // Hồ sơ legacy giữ hành vi chọn công thức để hoàn thành; không tạo phản hồi khách giả.

            }

            sampleRequest.FormulaId = formula.FormulaId;
        }

        var auditCorrelationId = Guid.CreateVersion7();
        var auditChangedAt = DateTime.Now;
        var oldSampleRequestSnapshot = SampleRequestDataChangeAuditHelper.BuildSampleRequestAuditSnapshot(sampleRequest);
        var previousLabReceivedDate = sampleRequest.LabReceivedDate;

        if (request.IsDataChangeApproval)
        {
            ApplyApprovedSampleRequestPatch(sampleRequest, request);
            ApplySampleRequestClearFields(sampleRequest, clearFields);

            await SampleRequestDataChangeAuditHelper.AddSampleRequestAuditIfChangedAsync(
                _dbContext,
                sampleRequest,
                _currentUser.EmployeeId,
                auditChangedAt,
                auditCorrelationId,
                oldSampleRequestSnapshot,
                DataChangeApprovalAuditReason,
                cancellationToken);
        }
        else
        {
            ApplySampleRequestPatch(sampleRequest, request);
            ApplySampleRequestClearFields(sampleRequest, clearFields);
            if (request.LabReceivedDate.HasValue)
            {
                PatchHelper.SetNullable(request.LabReceivedDate,
                    () => sampleRequest.LabReceivedDate,
                    value => sampleRequest.LabReceivedDate = value);
                sampleRequest.LabReceivedByEmployeeId = _currentUser.EmployeeId;
            }
            if (request.IsDelayed.HasValue)
            {
                sampleRequest.IsDelayed = request.IsDelayed.Value;
            }
        }

        Product? patchedProduct = null;
        var productColourCodeChanged = false;

        // Xác định có phải cập nhật thông tin product không, rồi mới thao tác cập nhật
        if (ShouldPatchProduct(request))
        {
            var product = await _dbContext.Products
                .FirstOrDefaultAsync(
                    x =>
                        x.ProductId == sampleRequest.ProductId &&
                        x.CompanyId == companyId.Value &&
                        x.IsActive,
                    cancellationToken);

            if (product is null)
            {
                return OperationResult<Guid>.Fail("Product does not exist or is inactive.");
            }

            if (request.CategoryId is { } categoryId && categoryId != Guid.Empty)
            {
                var categoryExternalId = await _dbContext.Categories
                    .AsNoTracking()
                    .Where(x =>
                        x.CategoryId == categoryId &&
                        x.CompanyId == companyId.Value &&
                        x.IsActive == true &&
                        x.Types == "Product")
                    .Select(x => x.ExternalId)
                    .FirstOrDefaultAsync(cancellationToken);

                if (!SampleRequestProductCategoryRules.IsCanonical(categoryExternalId))
                {
                    return OperationResult<Guid>.Fail("Bạn đang chọn loại sản phẩm củ.");
                }
            }

            var oldProductSnapshot = SampleRequestDataChangeAuditHelper.BuildProductAuditSnapshot(product);
            var originalColourCode = product.ColourCode;

            ApplyProductPatch(product, request);
            ApplyProductClearFields(product, clearFields);

            if (request.ColourCode is not null)
            {
                var colourCodeResult = await SampleRequestColourCodeGenerator.ResolveAsync(
                    _dbContext,
                    request.ColourCode,
                    excludedProductId: product.ProductId,
                    currentColourCode: product.ColourCode,
                    cancellationToken);

                if (!colourCodeResult.Success)
                {
                    return OperationResult<Guid>.Fail(colourCodeResult.Message ?? "ColourCode is invalid.");
                }

                var resolvedColourCode = colourCodeResult.Data?.ColourCode;
                if (string.IsNullOrWhiteSpace(resolvedColourCode))
                {
                    return OperationResult<Guid>.Fail("ColourCode is invalid.");
                }

                product.ColourCode = resolvedColourCode;

                if (!string.IsNullOrWhiteSpace(colourCodeResult.Data?.AdditiveCode))
                {
                    product.Additive = colourCodeResult.Data.AdditiveCode;
                }
            }

            patchedProduct = product;
            productColourCodeChanged = !string.Equals(
                originalColourCode,
                product.ColourCode,
                StringComparison.Ordinal);

            if (!string.IsNullOrWhiteSpace(product.ColourCode))
            {
                var duplicated = await _dbContext.Products
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.ProductId != product.ProductId &&
                        x.ColourCode == product.ColourCode &&
                        x.IsActive,
                        cancellationToken);

                if (duplicated)
                {
                    return OperationResult<Guid>.Fail("ColourCode already exists.");
                }
            }

            if (request.IsDataChangeApproval)
            {
                await SampleRequestDataChangeAuditHelper.AddProductAuditIfChangedAsync(
                    _dbContext,
                    product,
                    _currentUser.EmployeeId,
                    auditChangedAt,
                    auditCorrelationId,
                    oldProductSnapshot,
                    DataChangeApprovalAuditReason,
                    cancellationToken);
            }
            else
            {
                await SampleRequestDataChangeAuditHelper.AddProductAuditIfChangedAsync(
                    _dbContext,
                    product,
                    _currentUser.EmployeeId,
                    auditChangedAt,
                    auditCorrelationId,
                    oldProductSnapshot,
                    DirectPatchAuditReason,
                    cancellationToken);
            }
        }

        var startedProcessing = false;

        if (selectsSentSampleFormula && await Services.Workflow.SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken))
        {
            SampleRequestStatusTransitionRules.MarkCustomerApproved(sampleRequest);
        }
        else if (acceptsFormulaUpdateByFormulaSelection)
        {
            SampleRequestStatusTransitionRules.MarkCustomerApproved(sampleRequest);
            await MarkPendingFormulaUpdateApprovedAsync(
                sampleRequest.SampleRequestId,
                companyId.Value,
                request.FormulaId!.Value,
                _currentUser.EmployeeId!.Value,
                auditChangedAt,
                cancellationToken);
        }
        else
        {
            startedProcessing = ApplyStatusRules(sampleRequest, patchedProduct, request);
        }

        var completedByFormulaSelection =
            request.FormulaId is { } completedFormulaId &&
            completedFormulaId != Guid.Empty &&
            (IsStatus(originalStatus, SampleRequestStatus.FormulaUpdateRequested) ||
             (await Services.Workflow.SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken) &&
              IsStatus(originalStatus, SampleRequestStatus.SampleSent))) &&
            IsStatus(sampleRequest.Status, SampleRequestStatus.Completed);

        var cancelledByPatch =
            !IsStatus(originalStatus, SampleRequestStatus.Cancelled) &&
            IsStatus(sampleRequest.Status, SampleRequestStatus.Cancelled);

        if (sampleRequest.LabReceivedDate is { } receivedAt && receivedAt != previousLabReceivedDate &&
            _currentUser.EmployeeId is { } receiverId)
        {
            var receivedEvent = SampleRequestWorkflowEvents.Create(sampleRequest.SampleRequestId, companyId.Value,
                receiverId, auditChangedAt, SampleRequestWorkflowEvents.StandardReceived, receivedAt);
            _dbContext.SampleRequestWorkflowEvents.Add(receivedEvent);
            HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleRequestWorkflowNotificationQueue.Queue(_dbContext, receivedEvent);
        }
        if (cancelledByPatch && _currentUser.EmployeeId is { } cancellingEmployee)
        {
            var cancelledEvent = SampleRequestWorkflowEvents.Create(sampleRequest.SampleRequestId, companyId.Value,
                cancellingEmployee, auditChangedAt, SampleRequestWorkflowEvents.RequestCancelled,
                note: request.CancellationReason!.Trim());
            _dbContext.SampleRequestWorkflowEvents.Add(cancelledEvent);
            HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleRequestWorkflowNotificationQueue.Queue(_dbContext, cancelledEvent,
                new SendSampleRequestMessageCommand
                {
                    SampleRequestId = sampleRequest.SampleRequestId,
                    Type = SampleRequestNotificationType.GeneralMessage,
                    Message = $"Yêu cầu phối mẫu {sampleRequest.ExternalId} đã hủy. {cancelledEvent.Note}",
                    TopicOverride = TopicNotifications.SampleRequestCancelled,
                    TitleOverride = "Yêu cầu phối mẫu đã hủy"
                });
        }

        if (quotationToColourSet && !await Services.Workflow.SampleFollowUpRules.IsLegacyAsync(_dbContext, sampleRequest, cancellationToken))
        {
            // Expanding a quotation adds delivery work on the same TP; it does not erase its price obligation.
            if (!await _dbContext.SampleRequestWorkflowEvents.AsNoTracking().AnyAsync(e => e.CompanyId == companyId.Value &&
                e.SampleRequestId == sampleRequest.SampleRequestId && e.EventType == Services.Workflow.SampleFlowRules.QuotationRequired, cancellationToken))
                _dbContext.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(sampleRequest.SampleRequestId,
                    companyId.Value, _currentUser.EmployeeId!.Value, auditChangedAt, Services.Workflow.SampleFlowRules.QuotationRequired,
                    formulaId: sampleRequest.FormulaId));
            _dbContext.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(sampleRequest.SampleRequestId,
                companyId.Value, _currentUser.EmployeeId!.Value, auditChangedAt,
                convertedSampleKg > 0 ? Services.Workflow.SampleFlowRules.ChipThenSampleRequested : Services.Workflow.SampleFlowRules.ChipRequested,
                note: $"{sampleRequest.InfoType}; {convertedSampleKg} kg", formulaId: sampleRequest.FormulaId));
        }

        if (!request.IsDataChangeApproval)
        {
            await SampleRequestDataChangeAuditHelper.AddSampleRequestAuditIfChangedAsync(
                _dbContext,
                sampleRequest,
                _currentUser.EmployeeId,
                auditChangedAt,
                auditCorrelationId,
                oldSampleRequestSnapshot,
                DirectPatchAuditReason,
                cancellationToken);
        }

        sampleRequest.UpdatedBy = _currentUser.EmployeeId;
        sampleRequest.UpdatedDate = DateTime.Now;

        if (request.FormulaId is { } selectedFormulaId &&
            selectedFormulaId != Guid.Empty)
        {
            await UpdateSelectedFormulaAsync(
                sampleRequest.ProductId,
                selectedFormulaId,
                companyId.Value,
                completeSelectedFormula: completedByFormulaSelection,
                cancellationToken);
        }

        if (patchedProduct is not null || request.ProductId.HasValue)
        {
            var colourCode = patchedProduct?.ColourCode;
            if (colourCode is null && request.ProductId.HasValue)
            {
                colourCode = await _dbContext.Products
                    .AsNoTracking()
                    .Where(x =>
                        x.ProductId == sampleRequest.ProductId &&
                        x.CompanyId == companyId.Value &&
                        x.IsActive)
                    .Select(x => x.ColourCode)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            await _conversationSubjectService.SyncSubjectAsync(
                sampleRequest.SampleRequestId,
                sampleRequest.CompanyId,
                sampleRequest.ExternalId,
                colourCode,
                cancellationToken);
        }

        if (productColourCodeChanged && patchedProduct is not null)
        {
            await _labelCodeSync.SyncAsync(patchedProduct.ProductId, companyId.Value, patchedProduct.ColourCode, cancellationToken);
            await _draftQuotationProductSnapshotSyncService.SyncColourCodeAsync(
                patchedProduct.ProductId,
                companyId.Value,
                patchedProduct.ColourCode,
                _currentUser.EmployeeId,
                sampleRequest.UpdatedDate.Value,
                cancellationToken);
        }

        if (!request.DeferSaveChanges)
        {
            // Keep the tracked database snapshot, especially the original UpdatedDate concurrency token.
            // Updating the whole graph here can attach unrelated navigation entities as modified.
            try { await _dbContext.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException)
            {
                return OperationResult<Guid>.Fail("Sample request changed concurrently. Reload before saving.");
            }

            if (startedProcessing)
            {
                var sendResult = await SendStartedProcessingMessageAsync(
                    sampleRequest.SampleRequestId,
                    sampleRequest.ExternalId,
                    patchedProduct!.ColourCode,
                    patchedProduct.Name,
                    cancellationToken);

                if (!sendResult.Success)
                {
                    return OperationResult<Guid>.Ok(
                        sampleRequest.SampleRequestId,
                        $"Updated sample request successfully, but could not send start-processing notification: {sendResult.Message}");
                }
            }

            if (completedByFormulaSelection)
            {
                var sendResult = await SendFormulaCompletedMessageAsync(
                    sampleRequest.SampleRequestId,
                    sampleRequest.ExternalId,
                    request.FormulaId!.Value,
                    cancellationToken);

                if (!sendResult.Success)
                {
                    return OperationResult<Guid>.Ok(
                        sampleRequest.SampleRequestId,
                        $"Updated sample request successfully, but could not send formula-completed notification: {sendResult.Message}");
                }
            }

        }

        return OperationResult<Guid>.Ok(
            sampleRequest.SampleRequestId,
            "Updated sample request successfully.");
    }

    private async Task<string?> ValidatePendingFormulaUpdateSelectionAsync(
        Guid sampleRequestId,
        Guid companyId,
        Guid selectedFormulaId,
        CancellationToken cancellationToken)
    {
        var payloads = await _dbContext.InternalMessages
            .AsNoTracking()
            .Where(x =>
                !x.IsDeleted &&
                x.Conversation.CompanyId == companyId &&
                x.Conversation.IsActive &&
                x.Conversation.RelatedType == InternalMailRelatedType.SampleRequest &&
                x.Conversation.RelatedId == sampleRequestId)
            .Select(x => x.PayloadJson)
            .ToListAsync(cancellationToken);

        var pendingFormulaUpdate = payloads
            .Select(DeserializeThreadPayload)
            .Select(x => x?.FormulaChangeRequest)
            .FirstOrDefault(x =>
                x is not null &&
                string.Equals(
                    x.Status,
                    SampleRequestFormulaChangeStatuses.Pending,
                    StringComparison.OrdinalIgnoreCase));

        return pendingFormulaUpdate is not null && pendingFormulaUpdate.RequestedFormulaId != selectedFormulaId
            ? "Selected formula does not match the pending formula update request."
            : null;
    }

    private async Task MarkPendingFormulaUpdateApprovedAsync(
        Guid sampleRequestId,
        Guid companyId,
        Guid selectedFormulaId,
        Guid employeeId,
        DateTime decidedAt,
        CancellationToken cancellationToken)
    {
        var messages = await _dbContext.InternalMessages
            .Where(x =>
                !x.IsDeleted &&
                x.Conversation.CompanyId == companyId &&
                x.Conversation.IsActive &&
                x.Conversation.RelatedType == InternalMailRelatedType.SampleRequest &&
                x.Conversation.RelatedId == sampleRequestId)
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            var payload = DeserializeThreadPayload(message.PayloadJson);
            var formulaChange = payload?.FormulaChangeRequest;
            if (formulaChange is null ||
                formulaChange.RequestedFormulaId != selectedFormulaId ||
                !string.Equals(
                    formulaChange.Status,
                    SampleRequestFormulaChangeStatuses.Pending,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            formulaChange.Status = SampleRequestFormulaChangeStatuses.Approved;
            formulaChange.DecidedByEmployeeId = employeeId;
            formulaChange.DecidedAt = decidedAt;
            formulaChange.DecisionReason = null;
            message.PayloadJson = JsonSerializer.Serialize(payload, PayloadJsonOptions);
            message.IsEdited = true;
            message.EditedAt = decidedAt;
            message.EditedByEmployeeId = employeeId;
            return;
        }
    }

    private static SampleRequestThreadMessagePayload? DeserializeThreadPayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SampleRequestThreadMessagePayload>(payloadJson, PayloadJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void ApplySampleRequestPatch(
        SampleRequest sampleRequest,
        PatchSampleRequestCommand request)
    {
        PatchTrimmedIfPresent(request.Status, () => sampleRequest.Status, value => SampleRequestStatusTransitionRules.ApplyDirectPatchStatus(sampleRequest, value));
        PatchTrimmedIfPresent(request.RequestType, () => sampleRequest.RequestType, value => sampleRequest.RequestType = value ?? string.Empty);
        PatchNullableIfHasValue(request.ExpectedQuantity, () => sampleRequest.ExpectedQuantity, value => sampleRequest.ExpectedQuantity = value);
        PatchNullableIfHasValue(request.ExpectedPrice, () => sampleRequest.ExpectedPrice, value => sampleRequest.ExpectedPrice = value);
        PatchNullableIfHasValue(request.SampleQuantity, () => sampleRequest.SampleQuantity, value => sampleRequest.SampleQuantity = value);
        PatchNullableIfHasValue(request.NumberDeliverySampleDate, () => sampleRequest.NumberDeliverySampleDate, value => sampleRequest.NumberDeliverySampleDate = value);
        PatchTrimmedIfPresent(request.Package, () => sampleRequest.Package, value => sampleRequest.Package = value ?? string.Empty);
        PatchHelper.SetIfHasValue(request.BagWeight, () => sampleRequest.BagWeight, value => sampleRequest.BagWeight = value);
        PatchTrimmedIfPresent(request.CustomerProductCode, () => sampleRequest.CustomerProductCode, value => sampleRequest.CustomerProductCode = value);
        PatchNullableIfHasValue(request.RequestDeliveryDate, () => sampleRequest.RequestDeliveryDate, value => sampleRequest.RequestDeliveryDate = value);
        PatchNullableIfHasValue(request.ExpectedDeliveryDate, () => sampleRequest.ExpectedDeliveryDate, value => sampleRequest.ExpectedDeliveryDate = value);
        PatchNullableIfHasValue(request.RealDeliveryDate, () => sampleRequest.RealDeliveryDate, value => sampleRequest.RealDeliveryDate = value);
        PatchNullableIfHasValue(request.RequestTestSampleDate, () => sampleRequest.RequestTestSampleDate, value => sampleRequest.RequestTestSampleDate = value);
        PatchNullableIfHasValue(request.ResponseDeliveryDate, () => sampleRequest.ResponseDeliveryDate, value => sampleRequest.ResponseDeliveryDate = value);
        PatchNullableIfHasValue(request.ExpectedPriceQuoteDate, () => sampleRequest.ExpectedPriceQuoteDate, value => sampleRequest.ExpectedPriceQuoteDate = value);
        PatchNullableIfHasValue(request.RealPriceQuoteDate, () => sampleRequest.RealPriceQuoteDate, value => sampleRequest.RealPriceQuoteDate = value);
        PatchTrimmedIfPresent(request.InfoType, () => sampleRequest.InfoType, value => sampleRequest.InfoType = value);
        PatchTrimmedIfPresent(request.OtherComment, () => sampleRequest.OtherComment, value => sampleRequest.OtherComment = value);
        PatchTrimmedIfPresent(request.SaleComment, () => sampleRequest.SaleComment, value => sampleRequest.SaleComment = value);
        PatchTrimmedIfPresent(request.AdditionalComment, () => sampleRequest.AdditionalComment, value => sampleRequest.AdditionalComment = value);
    }

    private static void ApplyApprovedSampleRequestPatch(
        SampleRequest sampleRequest,
        PatchSampleRequestCommand request)
    {
        if (request.RequestType is not null)
        {
            PatchHelper.SetTrimmed(request.RequestType, () => sampleRequest.RequestType, value => sampleRequest.RequestType = value ?? string.Empty);
        }

        if (request.ExpectedQuantity.HasValue)
        {
            PatchHelper.SetNullable(request.ExpectedQuantity, () => sampleRequest.ExpectedQuantity, value => sampleRequest.ExpectedQuantity = value);
        }

        if (request.ExpectedPrice.HasValue)
        {
            PatchHelper.SetNullable(request.ExpectedPrice, () => sampleRequest.ExpectedPrice, value => sampleRequest.ExpectedPrice = value);
        }

        if (request.SampleQuantity.HasValue)
        {
            PatchHelper.SetNullable(request.SampleQuantity, () => sampleRequest.SampleQuantity, value => sampleRequest.SampleQuantity = value);
        }

        if (request.Package is not null)
        {
            PatchHelper.SetTrimmed(request.Package, () => sampleRequest.Package, value => sampleRequest.Package = value ?? string.Empty);
        }

        if (request.BagWeight.HasValue)
        {
            PatchHelper.SetIfHasValue(request.BagWeight, () => sampleRequest.BagWeight, value => sampleRequest.BagWeight = value);
        }

        if (request.CustomerProductCode is not null)
        {
            PatchHelper.SetTrimmed(request.CustomerProductCode, () => sampleRequest.CustomerProductCode, value => sampleRequest.CustomerProductCode = value);
        }

        if (request.RequestDeliveryDate.HasValue)
        {
            PatchHelper.SetNullable(request.RequestDeliveryDate, () => sampleRequest.RequestDeliveryDate, value => sampleRequest.RequestDeliveryDate = value);
        }

        if (request.ExpectedDeliveryDate.HasValue)
        {
            PatchHelper.SetNullable(request.ExpectedDeliveryDate, () => sampleRequest.ExpectedDeliveryDate, value => sampleRequest.ExpectedDeliveryDate = value);
        }

        if (request.RequestTestSampleDate.HasValue)
        {
            PatchHelper.SetNullable(request.RequestTestSampleDate, () => sampleRequest.RequestTestSampleDate, value => sampleRequest.RequestTestSampleDate = value);
        }

        if (request.ExpectedPriceQuoteDate.HasValue)
        {
            PatchHelper.SetNullable(request.ExpectedPriceQuoteDate, () => sampleRequest.ExpectedPriceQuoteDate, value => sampleRequest.ExpectedPriceQuoteDate = value);
        }

        if (request.InfoType is not null)
        {
            PatchHelper.SetTrimmed(request.InfoType, () => sampleRequest.InfoType, value => sampleRequest.InfoType = value);
        }

        if (request.OtherComment is not null)
        {
            PatchHelper.SetTrimmed(request.OtherComment, () => sampleRequest.OtherComment, value => sampleRequest.OtherComment = value);
        }

        if (request.SaleComment is not null)
        {
            PatchHelper.SetTrimmed(request.SaleComment, () => sampleRequest.SaleComment, value => sampleRequest.SaleComment = value);
        }

        if (request.AdditionalComment is not null)
        {
            PatchHelper.SetTrimmed(request.AdditionalComment, () => sampleRequest.AdditionalComment, value => sampleRequest.AdditionalComment = value);
        }
    }

    private void ApplyProductPatch(
        Product product,
        PatchSampleRequestCommand request)
    {
        PatchTrimmedIfPresent(request.ProductName, () => product.Name, value => product.Name = value);
        PatchTrimmedIfPresent(request.ColourName, () => product.ColourName, value => product.ColourName = value);
        PatchTrimmedIfPresent(request.Additive, () => product.Additive, value => product.Additive = value);
        if (!request.IsDataChangeApproval || request.UsageRate.HasValue)
        {
            PatchNullableIfHasValue(request.UsageRate, () => product.UsageRate, value => product.UsageRate = value);
        }
        PatchTrimmedIfPresent(request.DeltaE, () => product.DeltaE, value => product.DeltaE = value);
        PatchTrimmedIfPresent(request.ProductRequirement, () => product.Requirement, value => product.Requirement = value);
        PatchTrimmedIfPresent(request.ExpiryType, () => product.ExpiryType, value => product.ExpiryType = value);
        if (!request.IsDataChangeApproval || request.StorageCondition.HasValue)
        {
            PatchNullableIfHasValue(request.StorageCondition, () => product.StorageCondition, value => product.StorageCondition = value);
        }
        PatchTrimmedIfPresent(request.LabComment, () => product.LabComment, value => product.LabComment = value);
        PatchTrimmedIfPresent(request.Procedure, () => product.Procedure, value => product.Procedure = value);
        if (!request.IsDataChangeApproval || request.RecycleRate.HasValue)
        {
            PatchNullableIfHasValue(request.RecycleRate, () => product.RecycleRate, value => product.RecycleRate = value);
        }
        if (!request.IsDataChangeApproval || request.TaicalRate.HasValue)
        {
            PatchNullableIfHasValue(request.TaicalRate, () => product.TaicalRate, value => product.TaicalRate = value);
        }
        PatchTrimmedIfPresent(request.Application, () => product.Application, value => product.Application = value);
        PatchTrimmedIfPresent(request.ProductUsage, () => product.ProductUsage, value => product.ProductUsage = value);
        PatchTrimmedIfPresent(request.PolymerMatchedIn, () => product.PolymerMatchedIn, value => product.PolymerMatchedIn = value);
        PatchTrimmedIfPresent(request.ProductCode, () => product.Code, value => product.Code = value);
        PatchTrimmedIfPresent(request.EndUser, () => product.EndUser, value => product.EndUser = value);
        if (!request.IsDataChangeApproval || request.FoodSafety.HasValue)
        {
            PatchNullableIfHasValue(request.FoodSafety, () => product.FoodSafety, value => product.FoodSafety = value);
        }
        if (!request.IsDataChangeApproval || request.RohsStandard.HasValue)
        {
            PatchNullableIfHasValue(request.RohsStandard, () => product.RohsStandard, value => product.RohsStandard = value);
        }
        if (!request.IsDataChangeApproval || request.ReachStandard.HasValue)
        {
            PatchNullableIfHasValue(request.ReachStandard, () => product.ReachStandard, value => product.ReachStandard = value);
        }
        if (!request.IsDataChangeApproval || request.MaxTemp.HasValue)
        {
            PatchNullableIfHasValue(request.MaxTemp, () => product.MaxTemp, value => product.MaxTemp = value);
        }
        PatchTrimmedIfPresent(request.WeatherResistance, () => product.WeatherResistance, value => product.WeatherResistance = value);
        PatchTrimmedIfPresent(request.LightCondition, () => product.LightCondition, value => product.LightCondition = value);
        PatchTrimmedIfPresent(request.VisualTest, () => product.VisualTest, value => product.VisualTest = value);
        if (!request.IsDataChangeApproval || request.ReturnSample.HasValue)
        {
            PatchNullableIfHasValue(request.ReturnSample, () => product.ReturnSample, value => product.ReturnSample = value);
        }
        PatchHelper.SetIfHasValue(request.IsRecycle, () => product.IsRecycle, value => product.IsRecycle = value);
        PatchHelper.SetIfHasValue(request.GRS, () => product.GRS, value => product.GRS = value);
        PatchNullableIfHasValue(request.GRSConsumerType, () => product.GRSConsumerType, value => product.GRSConsumerType = value);
        PatchTrimmedIfPresent(request.ProductOtherComment, () => product.OtherComment, value => product.OtherComment = value);
        PatchHelper.SetGuidIfValid(request.CategoryId, () => product.CategoryId, value => product.CategoryId = value);
        if (!request.IsDataChangeApproval || request.Weight.HasValue)
        {
            PatchNullableIfHasValue(request.Weight, () => product.Weight, value => product.Weight = value);
        }
        PatchTrimmedIfPresent(request.Unit, () => product.Unit, value => product.Unit = value);

        var now = DateTime.Now;
        var employeeId = _currentUser.EmployeeId;

        if (employeeId.HasValue && !product.CreatedBy.HasValue)
        {
            product.CreatedBy = employeeId.Value;
            product.CreatedDate = now;
        }

        if (employeeId.HasValue)
        {
            product.UpdatedBy = employeeId.Value;
            product.UpdatedDate = now;
        }
    }

    private async Task UpdateSelectedFormulaAsync(
        Guid productId,
        Guid formulaId,
        Guid companyId,
        bool completeSelectedFormula,
        CancellationToken cancellationToken)
    {
        var formulas = await _dbContext.Formulas
            .Where(x =>
                x.ProductId == productId &&
                x.CompanyId == companyId &&
                x.IsActive)
            .ToListAsync(cancellationToken);

        var now = DateTime.Now;
        foreach (var formula in formulas)
        {
            formula.IsSelect = formula.FormulaId == formulaId;
            if (formula.FormulaId == formulaId && completeSelectedFormula)
            {
                formula.Status = FormulaStatus.Completed.ToString();
                formula.UpdatedBy = _currentUser.EmployeeId;
                formula.UpdatedDate = now;
            }
        }
    }




    // ================================================= Helper ======================================================

    private static bool ApplyStatusRules(
    SampleRequest sampleRequest,
    Product? patchedProduct,
    PatchSampleRequestCommand request)
    {
        if (SampleRequestStatusTransitionRules.TryStartProcessing(sampleRequest, patchedProduct))
        {
            return true;
        }

        // Formula selection is not customer feedback and never completes a sent request.

        return false;
    }

    private Task<OperationResult<SendInternalMessageResultDto>> SendStartedProcessingMessageAsync(
        Guid sampleRequestId,
        string sampleRequestExternalId,
        string? colourCode,
        string? productName,
        CancellationToken cancellationToken)
    {
        return _sender.Send(new SendSampleRequestMessageCommand
        {
            SampleRequestId = sampleRequestId,
            Type = SampleRequestNotificationType.GeneralMessage,
            Message = BuildStartedProcessingMessage(sampleRequestExternalId, colourCode, productName),
            TopicOverride = TopicNotifications.SampleRequestUpdated,
            TitleOverride = "Lab đã bắt đầu xử lý yêu cầu phối mẫu"
        }, cancellationToken);
    }

    private static string BuildStartedProcessingMessage(
        string sampleRequestExternalId,
        string? colourCode,
        string? productName)
    {
        var normalizedColourCode = string.IsNullOrWhiteSpace(colourCode) ? "Chưa có" : colourCode.Trim();
        var normalizedProductName = string.IsNullOrWhiteSpace(productName) ? "Chưa có" : productName.Trim();

        return $"Lab đã bắt đầu xử lý yêu cầu phối mẫu {sampleRequestExternalId}.\nMã màu: {normalizedColourCode}\nTên sản phẩm: {normalizedProductName}";
    }

    private async Task<OperationResult<SendInternalMessageResultDto>> SendFormulaCompletedMessageAsync(
        Guid sampleRequestId,
        string sampleRequestExternalId,
        Guid formulaId,
        CancellationToken cancellationToken)
    {
        var formulaExternalId = await _dbContext.Formulas
            .AsNoTracking()
            .Where(x => x.FormulaId == formulaId)
            .Select(x => x.ExternalId)
            .FirstOrDefaultAsync(cancellationToken);

        var formulaCode = string.IsNullOrWhiteSpace(formulaExternalId)
            ? formulaId.ToString()
            : formulaExternalId.Trim();

        return await _sender.Send(new SendSampleRequestMessageCommand
        {
            SampleRequestId = sampleRequestId,
            Type = SampleRequestNotificationType.GeneralMessage,
            Message = $"Công thức {formulaCode} của yêu cầu phối mẫu {sampleRequestExternalId} đã hoàn thành, sẵn sàng lên đơn hàng.",
            TopicOverride = TopicNotifications.SampleRequestFormulaCompleted,
            TitleOverride = "Công thức hoàn thành, sẵn sàng cho báo giá"
        }, cancellationToken);
    }

    private Task<OperationResult<SendInternalMessageResultDto>> SendCancelledMessageAsync(
        Guid sampleRequestId,
        string sampleRequestExternalId,
        CancellationToken cancellationToken)
    {
        return _sender.Send(new SendSampleRequestMessageCommand
        {
            SampleRequestId = sampleRequestId,
            Type = SampleRequestNotificationType.GeneralMessage,
            Message = $"Yêu cầu phối mẫu {sampleRequestExternalId} đã được hủy hoặc khách hàng không tiếp tục làm mẫu.",
            TopicOverride = TopicNotifications.SampleRequestCancelled,
            TitleOverride = "Yêu cầu phối mẫu đã hủy"
        }, cancellationToken);
    }

    /// <summary>
    /// Xác định trạng thái hiện tại có khớp với trạng thái mong đợi hay không.
    /// </summary>
    /// <param name="currentStatus"></param>
    /// <param name="expectedStatus"></param>
    /// <returns></returns>
    private static bool IsStatus(string? currentStatus, SampleRequestStatus expectedStatus)
    {
        return SampleRequestStatusTransitionRules.IsStatus(currentStatus, expectedStatus);
    }

    private static bool PatchNullableIfHasValue<T>(
        T? incoming,
        Func<T?> current,
        Action<T?> apply)
        where T : struct
    {
        return incoming.HasValue &&
            PatchHelper.SetNullable(incoming, current, apply);
    }

    private static bool PatchTrimmedIfPresent(
        string? incoming,
        Func<string?> current,
        Action<string?> apply)
    {
        return incoming is not null &&
            PatchHelper.SetTrimmed(incoming, current, apply);
    }

    private static IReadOnlySet<string> NormalizeClearFields(IReadOnlyList<string>? clearFields)
    {
        if (clearFields is null || clearFields.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return clearFields
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string? ValidateClearFields(
        PatchSampleRequestCommand request,
        IReadOnlySet<string> clearFields)
    {
        foreach (var fieldCode in clearFields)
        {
            if (!SampleRequestClearFields.Contains(fieldCode) &&
                !ProductClearFields.Contains(fieldCode))
            {
                return $"Clear field '{fieldCode}' is not supported.";
            }

            if (HasValueForClearField(request, fieldCode))
            {
                return $"Field '{fieldCode}' cannot be sent with a value and clearFields at the same time.";
            }
        }

        return null;
    }

    private static bool HasValueForClearField(
        PatchSampleRequestCommand request,
        string fieldCode)
    {
        return fieldCode.ToLowerInvariant() switch
        {
            "sample_request.expected_quantity" => request.ExpectedQuantity.HasValue,
            "sample_request.expected_price" => request.ExpectedPrice.HasValue,
            "sample_request.sample_quantity" => request.SampleQuantity.HasValue,
            "sample_request.number_delivery_sample_date" => request.NumberDeliverySampleDate.HasValue,
            "sample_request.customer_product_code" => request.CustomerProductCode is not null,
            "sample_request.request_delivery_date" => request.RequestDeliveryDate.HasValue,
            "sample_request.lab_received_date" => request.LabReceivedDate.HasValue,
            "sample_request.expected_delivery_date" => request.ExpectedDeliveryDate.HasValue,
            "sample_request.real_delivery_date" => request.RealDeliveryDate.HasValue,
            "sample_request.request_test_sample_date" => request.RequestTestSampleDate.HasValue,
            "sample_request.response_delivery_date" => request.ResponseDeliveryDate.HasValue,
            "sample_request.expected_price_quote_date" => request.ExpectedPriceQuoteDate.HasValue,
            "sample_request.real_price_quote_date" => request.RealPriceQuoteDate.HasValue,
            "sample_request.info_type" => request.InfoType is not null,
            "sample_request.other_comment" => request.OtherComment is not null,
            "sample_request.sale_comment" => request.SaleComment is not null,
            "sample_request.additional_comment" => request.AdditionalComment is not null,
            "sample_request.formula_id" => request.FormulaId.HasValue,

            "product.colour_code" => request.ColourCode is not null,
            "product.name" => request.ProductName is not null,
            "product.colour_name" => request.ColourName is not null,
            "product.additive" => request.Additive is not null,
            "product.usage_rate" => request.UsageRate.HasValue,
            "product.delta_e" => request.DeltaE is not null,
            "product.requirement" => request.ProductRequirement is not null,
            "product.expiry_type" => request.ExpiryType is not null,
            "product.storage_condition" => request.StorageCondition.HasValue,
            "product.lab_comment" => request.LabComment is not null,
            "product.procedure" => request.Procedure is not null,
            "product.recycle_rate" => request.RecycleRate.HasValue,
            "product.taical_rate" => request.TaicalRate.HasValue,
            "product.application" => request.Application is not null,
            "product.product_usage" => request.ProductUsage is not null,
            "product.polymer_matched_in" => request.PolymerMatchedIn is not null,
            "product.code" => request.ProductCode is not null,
            "product.end_user" => request.EndUser is not null,
            "product.food_safety" => request.FoodSafety.HasValue,
            "product.rohs_standard" => request.RohsStandard.HasValue,
            "product.reach_standard" => request.ReachStandard.HasValue,
            "product.max_temp" => request.MaxTemp.HasValue,
            "product.weather_resistance" => request.WeatherResistance is not null,
            "product.light_condition" => request.LightCondition is not null,
            "product.visual_test" => request.VisualTest is not null,
            "product.return_sample" => request.ReturnSample.HasValue,
            "product.grs" => request.GRS.HasValue,
            "product.grs_consumer_type" => request.GRSConsumerType.HasValue,
            "product.weight" => request.Weight.HasValue,
            "product.unit" => request.Unit is not null,
            "product.other_comment" => request.ProductOtherComment is not null,
            _ => false
        };
    }

    private static void ApplySampleRequestClearFields(
        SampleRequest sampleRequest,
        IReadOnlySet<string> clearFields)
    {
        foreach (var fieldCode in clearFields.Where(SampleRequestClearFields.Contains))
        {
            switch (fieldCode.ToLowerInvariant())
            {
                case "sample_request.expected_quantity":
                    PatchHelper.SetNullable<double>(null, () => sampleRequest.ExpectedQuantity, value => sampleRequest.ExpectedQuantity = value);
                    break;
                case "sample_request.expected_price":
                    PatchHelper.SetNullable<decimal>(null, () => sampleRequest.ExpectedPrice, value => sampleRequest.ExpectedPrice = value);
                    break;
                case "sample_request.sample_quantity":
                    PatchHelper.SetNullable<double>(null, () => sampleRequest.SampleQuantity, value => sampleRequest.SampleQuantity = value);
                    break;
                case "sample_request.number_delivery_sample_date":
                    PatchHelper.SetNullable<int>(null, () => sampleRequest.NumberDeliverySampleDate, value => sampleRequest.NumberDeliverySampleDate = value);
                    break;
                case "sample_request.customer_product_code":
                    PatchHelper.SetNullableRef<string>(null, () => sampleRequest.CustomerProductCode, value => sampleRequest.CustomerProductCode = value);
                    break;
                case "sample_request.request_delivery_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.RequestDeliveryDate, value => sampleRequest.RequestDeliveryDate = value);
                    break;
                case "sample_request.lab_received_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.LabReceivedDate, value => sampleRequest.LabReceivedDate = value);
                    sampleRequest.LabReceivedByEmployeeId = null;
                    break;
                case "sample_request.expected_delivery_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.ExpectedDeliveryDate, value => sampleRequest.ExpectedDeliveryDate = value);
                    break;
                case "sample_request.real_delivery_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.RealDeliveryDate, value => sampleRequest.RealDeliveryDate = value);
                    break;
                case "sample_request.request_test_sample_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.RequestTestSampleDate, value => sampleRequest.RequestTestSampleDate = value);
                    break;
                case "sample_request.response_delivery_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.ResponseDeliveryDate, value => sampleRequest.ResponseDeliveryDate = value);
                    break;
                case "sample_request.expected_price_quote_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.ExpectedPriceQuoteDate, value => sampleRequest.ExpectedPriceQuoteDate = value);
                    break;
                case "sample_request.real_price_quote_date":
                    PatchHelper.SetNullable<DateTime>(null, () => sampleRequest.RealPriceQuoteDate, value => sampleRequest.RealPriceQuoteDate = value);
                    break;
                case "sample_request.info_type":
                    PatchHelper.SetNullableRef<string>(null, () => sampleRequest.InfoType, value => sampleRequest.InfoType = value);
                    break;
                case "sample_request.other_comment":
                    PatchHelper.SetNullableRef<string>(null, () => sampleRequest.OtherComment, value => sampleRequest.OtherComment = value);
                    break;
                case "sample_request.sale_comment":
                    PatchHelper.SetNullableRef<string>(null, () => sampleRequest.SaleComment, value => sampleRequest.SaleComment = value);
                    break;
                case "sample_request.additional_comment":
                    PatchHelper.SetNullableRef<string>(null, () => sampleRequest.AdditionalComment, value => sampleRequest.AdditionalComment = value);
                    break;
                case "sample_request.formula_id":
                    PatchHelper.SetNullable<Guid>(null, () => sampleRequest.FormulaId, value => sampleRequest.FormulaId = value);
                    break;
            }
        }
    }

    private static void ApplyProductClearFields(
        Product product,
        IReadOnlySet<string> clearFields)
    {
        foreach (var fieldCode in clearFields.Where(ProductClearFields.Contains))
        {
            switch (fieldCode.ToLowerInvariant())
            {
                case "product.colour_code":
                    PatchHelper.SetNullableRef<string>(null, () => product.ColourCode, value => product.ColourCode = value);
                    break;
                case "product.name":
                    PatchHelper.SetNullableRef<string>(null, () => product.Name, value => product.Name = value);
                    break;
                case "product.colour_name":
                    PatchHelper.SetNullableRef<string>(null, () => product.ColourName, value => product.ColourName = value);
                    break;
                case "product.additive":
                    PatchHelper.SetNullableRef<string>(null, () => product.Additive, value => product.Additive = value);
                    break;
                case "product.usage_rate":
                    PatchHelper.SetNullable<double>(null, () => product.UsageRate, value => product.UsageRate = value);
                    break;
                case "product.delta_e":
                    PatchHelper.SetNullableRef<string>(null, () => product.DeltaE, value => product.DeltaE = value);
                    break;
                case "product.requirement":
                    PatchHelper.SetNullableRef<string>(null, () => product.Requirement, value => product.Requirement = value);
                    break;
                case "product.expiry_type":
                    PatchHelper.SetNullableRef<string>(null, () => product.ExpiryType, value => product.ExpiryType = value);
                    break;
                case "product.storage_condition":
                    PatchHelper.SetNullable<bool>(null, () => product.StorageCondition, value => product.StorageCondition = value);
                    break;
                case "product.lab_comment":
                    PatchHelper.SetNullableRef<string>(null, () => product.LabComment, value => product.LabComment = value);
                    break;
                case "product.procedure":
                    PatchHelper.SetNullableRef<string>(null, () => product.Procedure, value => product.Procedure = value);
                    break;
                case "product.recycle_rate":
                    PatchHelper.SetNullable<double>(null, () => product.RecycleRate, value => product.RecycleRate = value);
                    break;
                case "product.taical_rate":
                    PatchHelper.SetNullable<double>(null, () => product.TaicalRate, value => product.TaicalRate = value);
                    break;
                case "product.application":
                    PatchHelper.SetNullableRef<string>(null, () => product.Application, value => product.Application = value);
                    break;
                case "product.product_usage":
                    PatchHelper.SetNullableRef<string>(null, () => product.ProductUsage, value => product.ProductUsage = value);
                    break;
                case "product.polymer_matched_in":
                    PatchHelper.SetNullableRef<string>(null, () => product.PolymerMatchedIn, value => product.PolymerMatchedIn = value);
                    break;
                case "product.code":
                    PatchHelper.SetNullableRef<string>(null, () => product.Code, value => product.Code = value);
                    break;
                case "product.end_user":
                    PatchHelper.SetNullableRef<string>(null, () => product.EndUser, value => product.EndUser = value);
                    break;
                case "product.food_safety":
                    PatchHelper.SetNullable<bool>(null, () => product.FoodSafety, value => product.FoodSafety = value);
                    break;
                case "product.rohs_standard":
                    PatchHelper.SetNullable<bool>(null, () => product.RohsStandard, value => product.RohsStandard = value);
                    break;
                case "product.reach_standard":
                    PatchHelper.SetNullable<bool>(null, () => product.ReachStandard, value => product.ReachStandard = value);
                    break;
                case "product.max_temp":
                    PatchHelper.SetNullable<double>(null, () => product.MaxTemp, value => product.MaxTemp = value);
                    break;
                case "product.weather_resistance":
                    PatchHelper.SetNullableRef<string>(null, () => product.WeatherResistance, value => product.WeatherResistance = value);
                    break;
                case "product.light_condition":
                    PatchHelper.SetNullableRef<string>(null, () => product.LightCondition, value => product.LightCondition = value);
                    break;
                case "product.visual_test":
                    PatchHelper.SetNullableRef<string>(null, () => product.VisualTest, value => product.VisualTest = value);
                    break;
                case "product.return_sample":
                    PatchHelper.SetNullable<bool>(null, () => product.ReturnSample, value => product.ReturnSample = value);
                    break;
                case "product.grs_consumer_type":
                    PatchHelper.SetNullable<GRSConsumerType>(null, () => product.GRSConsumerType, value => product.GRSConsumerType = value);
                    break;
                case "product.weight":
                    PatchHelper.SetNullable<double>(null, () => product.Weight, value => product.Weight = value);
                    break;
                case "product.unit":
                    PatchHelper.SetNullableRef<string>(null, () => product.Unit, value => product.Unit = value);
                    break;
                case "product.other_comment":
                    PatchHelper.SetNullableRef<string>(null, () => product.OtherComment, value => product.OtherComment = value);
                    break;
            }
        }
    }

    /// <summary>
    /// Xác định có phải cập nhật thông tin product hay không
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    private static bool ShouldPatchProduct(PatchSampleRequestCommand request)
    {
        return HasProductClearField(request) ||
            request.ColourCode is not null ||
            request.ProductName is not null ||
            request.ColourName is not null ||
            request.Additive is not null ||
            request.UsageRate.HasValue ||
            request.DeltaE is not null ||
            request.ProductRequirement is not null ||
            request.ExpiryType is not null ||
            request.StorageCondition.HasValue ||
            request.Application is not null ||
            request.ProductUsage is not null ||
            request.PolymerMatchedIn is not null ||
            request.ProductCode is not null ||
            request.EndUser is not null ||
            request.FoodSafety.HasValue ||
            request.RohsStandard.HasValue ||
            request.ReachStandard.HasValue ||
            request.MaxTemp.HasValue ||
            request.WeatherResistance is not null ||
            request.LightCondition is not null ||
            request.VisualTest is not null ||
            request.ReturnSample.HasValue ||
            request.LabComment is not null ||
            request.Procedure is not null ||
            request.RecycleRate.HasValue ||
            request.TaicalRate.HasValue ||
            request.IsRecycle.HasValue ||
            request.GRS.HasValue ||
            request.GRSConsumerType.HasValue ||
            request.CategoryId.HasValue ||
            request.Weight.HasValue ||
            request.Unit is not null ||
            request.ProductOtherComment is not null;
    }

    private static bool HasProductClearField(PatchSampleRequestCommand request)
    {
        return NormalizeClearFields(request.ClearFields)
            .Any(ProductClearFields.Contains);
    }

}
