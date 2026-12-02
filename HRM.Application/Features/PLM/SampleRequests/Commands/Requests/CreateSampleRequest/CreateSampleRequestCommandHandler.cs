using HRM.Application.Abstractions.Commons.ExternalIds;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Models;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Queries;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Application.Features.Notifications.Dtos;
using HRM.Application.Features.Notifications.Services;
using HRM.Domain.Entities.AttachmentSchema;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.Category;
using HRM.Domain.Enums.SampleRequests;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace HRM.Application.Features.PLM.SampleRequests.Commands.CreateSampleRequest;

internal sealed class CreateSampleRequestCommandHandler
    : IRequestHandler<CreateSampleRequestCommand, OperationResult<Guid>>
{
    private const int MaxInitialLabMessageLength = 2000;

    private readonly IPLMWriteDbContext _dbContext;
    private readonly IExternalIdService _externalIdService;
    private readonly ICurrentUser _currentUser;
    private readonly ISender _sender;
    private readonly bool _feedbackFollowUpEnabled;
    private readonly SampleRequestRecipientResolver? _recipients;
    private readonly INotificationService? _notifications;

    public CreateSampleRequestCommandHandler(
        IPLMWriteDbContext dbContext,
        IExternalIdService externalIdService,
        ICurrentUser currentUser,
        ISender sender,
        Microsoft.Extensions.Options.IOptions<SampleFeedbackFeatureOptions>? features = null,
        SampleRequestRecipientResolver? recipients = null,
        INotificationService? notifications = null)
    {
        _dbContext = dbContext;
        _externalIdService = externalIdService;
        _currentUser = currentUser;
        _sender = sender;
        _feedbackFollowUpEnabled = features?.Value.Enabled == true;
        _recipients = recipients;
        _notifications = notifications;
    }

    public async Task<OperationResult<Guid>> Handle(
        CreateSampleRequestCommand request,
        CancellationToken cancellationToken)
    {
        if (request.CustomerId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("CustomerId is invalid.");
        }

        var currentUserId = _currentUser.EmployeeId.GetValueOrDefault();
        var currentCompanyId = _currentUser.CompanyId.GetValueOrDefault();
        
        if (currentUserId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("Current employee is invalid.");
        }

        if (HRM.Application.Features.PLM.Shared.Rules.SemiFinishedRequestRules.IsSemiFinished(request.RequestType))
            return OperationResult<Guid>.Fail("Hồ sơ bán thành phẩm chỉ được tạo từ lệnh NVL nội bộ.");
        var initialLabMessage = TrimToNull(request.InitialLabMessage);
        var chipThenSample = request.ChipBeforeSample;
        if (chipThenSample && (string.Equals(request.RequestType, "private", StringComparison.OrdinalIgnoreCase) ||
            !SampleRequestCustomerPriceRules.IsColourSet(request.InfoType) || request.SampleQuantity is not > 0 ||
            !double.IsFinite(request.SampleQuantity.Value) || request.SampleQuantity > 999999999 ||
            !System.Text.RegularExpressions.Regex.IsMatch(request.InfoType ?? "", @"\(([1-9]|[12][0-9]|30)\)")))
            return OperationResult<Guid>.Fail("Choose 1–30 chip sets and a positive sample quantity within range.");
        if (!string.Equals(request.RequestType, "private", StringComparison.OrdinalIgnoreCase) &&
            !HRM.Application.Features.PLM.SampleRequests.Rules.SampleRequestCustomerPriceRules.IsQuotation(request.InfoType) &&
            !HRM.Application.Features.PLM.SampleRequests.Rules.SampleRequestCustomerPriceRules.IsColourSet(request.InfoType))
            return OperationResult<Guid>.Fail("Select Quotation or ColorSampleSet as the request type.");
        if (request.GRSConsumerType.HasValue && !Enum.IsDefined(request.GRSConsumerType.Value))
        {
            return OperationResult<Guid>.Fail("GRSConsumerType is invalid.");
        }

        if (initialLabMessage is { Length: > MaxInitialLabMessageLength })
        {
            return OperationResult<Guid>.Fail($"InitialLabMessage cannot exceed {MaxInitialLabMessageLength} characters.");
        }

        var customerExists = await _dbContext.Customers
            .AsNoTracking()
            .AnyAsync(x =>
                x.CustomerId == request.CustomerId &&
                x.CompanyId == currentCompanyId &&
                x.IsActive == true,
                cancellationToken);

        if (!customerExists)
        {
            return OperationResult<Guid>.Fail("Customer does not exist or is inactive.");
        }

        var managerByResult = await ResolveManagerByAsync(
            request.CustomerId,
            currentCompanyId,
            currentUserId,
            cancellationToken);

        if (!managerByResult.Success)
        {
            return OperationResult<Guid>.Fail(managerByResult.Message ?? "ManagerBy is invalid.");
        }

        // Persist the request and its summary together; notification transport is not part of success.
        await using var transaction = request.UseExistingTransaction ? null : await _dbContext.BeginTransactionAsync(cancellationToken);
        var productResult = await ResolveProductIdAsync(
            request,
            currentCompanyId,
            cancellationToken);

        if (!productResult.Success)
        {
            return OperationResult<Guid>.Fail(productResult.Message ?? "Product is invalid.");
        }

        var externalId = await _externalIdService.GenerateGlobalCodeAsync(
            currentCompanyId,
            DocumentPrefix.TP.ToString(),
            cancellationToken);

        var exists = await _dbContext.SampleRequests
            .AsNoTracking()
            .AnyAsync(x =>
                x.CompanyId == currentCompanyId &&
                x.ExternalId == externalId &&
                x.IsActive,
                cancellationToken);

        if (exists)
        {
            return OperationResult<Guid>.Fail($"Sample request {externalId} already exists.");
        }

        var productId = productResult.Data;
        var product = await ReadProductAsync(
            productId,
            currentCompanyId,
            cancellationToken);
        var initialStatus = SampleRequestCustomerPriceRules.ResolveSubmittedStatus(
            SampleRequestStatusTransitionRules.ResolveInitialStatus(product), request.InfoType);
        var waitingForLeader = _feedbackFollowUpEnabled && !string.Equals(request.RequestType, "private", StringComparison.OrdinalIgnoreCase)
            && await SampleFeedbackReview.CountAsync(_dbContext, currentCompanyId, request.CustomerId, cancellationToken)
                > CustomerFeedbackBacklog.MaximumWithoutReview;

        var status = waitingForLeader ? SampleFeedbackReview.Waiting : initialStatus;
        if (SampleRequestResinCode.IsRequired(status, _currentUser.IsInRole(ApplicationRoles.Sales.SaleUser)) && !SampleRequestResinCode.IsValid(product?.Code))
            return OperationResult<Guid>.Fail(SampleRequestResinCode.Error);

        if (request.FormulaId.HasValue)
        {
            var formulaExists = await _dbContext.Formulas
                .AsNoTracking()
                .AnyAsync(x =>
                    x.FormulaId == request.FormulaId.Value &&
                    x.ProductId == productId &&
                    x.IsActive,
                    cancellationToken);

            if (!formulaExists)
            {
                return OperationResult<Guid>.Fail("Formula does not exist or is inactive.");
            }
        }

        var sampleRequestId = Guid.CreateVersion7();
        var attachmentCollectionId = Guid.CreateVersion7();

        await _dbContext.AttachmentCollections.AddAsync(new AttachmentCollection
        {
            AttachmentCollectionId = attachmentCollectionId
        }, cancellationToken);

        await _dbContext.SampleRequests.AddAsync(new SampleRequest
        {
            SampleRequestId = sampleRequestId,
            ExternalId = externalId,
            CustomerId = request.CustomerId,
            ManagerBy = managerByResult.Data,
            ProductId = productId,
            AttachmentCollectionId = attachmentCollectionId,
            FormulaId = request.FormulaId,
            BranchId = request.BranchId,
            CompanyId = currentCompanyId,
            Status = status,
            RequestType = request.RequestType.Trim(),
            ExpectedQuantity = request.ExpectedQuantity,
            ExpectedPrice = request.ExpectedPrice,
            SampleQuantity = request.SampleQuantity,
            NumberDeliverySampleDate = request.NumberDeliverySampleDate,
            Package = request.Package.Trim(),
            BagWeight = request.BagWeight,
            CustomerProductCode = TrimToNull(request.CustomerProductCode),
            RequestDeliveryDate = request.RequestDeliveryDate,
            ExpectedDeliveryDate = request.ExpectedDeliveryDate,
            RequestTestSampleDate = request.RequestTestSampleDate,
            ExpectedPriceQuoteDate = request.ExpectedPriceQuoteDate,
            InfoType = TrimToNull(request.InfoType),
            OtherComment = TrimToNull(request.OtherComment),
            SaleComment = TrimToNull(request.SaleComment),
            AdditionalComment = TrimToNull(request.AdditionalComment),
            CreatedBy = currentUserId,
            CreatedDate = DateTime.Now,
            UpdatedBy = currentUserId,
            UpdatedDate = DateTime.Now,
            IsActive = true
        }, cancellationToken);

        var createdEvent = SampleRequestCustomerPriceAudit.CreateWorkflowMarker(
            sampleRequestId, currentCompanyId, currentUserId, DateTime.Now, initialStatus);
        _dbContext.SampleRequestWorkflowEvents.Add(createdEvent);
        if (chipThenSample)
            _dbContext.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(sampleRequestId,
                currentCompanyId, currentUserId, DateTime.Now,
                HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleFlowRules.ChipThenSampleRequested,
                note: $"{request.InfoType}; {request.SampleQuantity} kg."));
        var summary = initialLabMessage ?? BuildLabSummaryMessage(externalId, request);
        // Match the former workflow dispatcher limit for server-generated fallback summaries.
        if (summary.Length > MaxInitialLabMessageLength)
            summary = summary[..(MaxInitialLabMessageLength - 1)];
        var initialMessage = new SendSampleRequestMessageCommand
        {
            SampleRequestId = sampleRequestId,
            WorkflowEventId = createdEvent.Id,
            DeferNotification = true,
            Type = SampleRequestNotificationType.GeneralMessage,
            Message = summary,
            TitleOverride = "Yêu cầu phối mẫu mới",
            ExtraRecipientEmployeeIds = request.InitialLabRecipientEmployeeIds,
            SilentWatcherEmployeeIds = request.InitialLabSilentWatcherEmployeeIds,
            UseDefaultSilentWatchersWhenOmitted = true,
            IsInitialMessage = true
        };
        if (waitingForLeader)
        {
            var deferred = new DeferredSampleFeedbackReview(initialStatus, createdEvent.Id, summary,
                request.InitialLabRecipientEmployeeIds.ToArray(), request.InitialLabSilentWatcherEmployeeIds?.ToArray());
            _dbContext.SampleRequestWorkflowEvents.Add(SampleRequestWorkflowEvents.Create(sampleRequestId,
                currentCompanyId, currentUserId, DateTime.Now, SampleFeedbackReview.Deferred,
                note: System.Text.Json.JsonSerializer.Serialize(deferred)));
            await _dbContext.SaveChangesAsync(cancellationToken);
            if (_recipients is not null && _notifications is not null)
            {
                var leaders = await _recipients.ResolveSalesGroupLeaderRecipientsAsync(
                    currentCompanyId, managerByResult.Data, cancellationToken);
                if (leaders.Count > 0)
                    await _notifications.PublishAsync(new PublishNotificationRequest
                    {
                        CompanyId = currentCompanyId, CreatedBy = currentUserId,
                        Topic = HRM.Domain.Enums.Notifications.TopicNotifications.SampleRequestUpdated,
                        Title = "Cần duyệt yêu cầu phối mẫu",
                        Message = $"{externalId} · Khách còn từ 6 mẫu đã giao chưa phản hồi.",
                        Link = $"/plm/sample-requests/{sampleRequestId}", AggregateId = sampleRequestId, AggregateCode = externalId,
                        PayloadJson = """{"sampleRequestAlertMode":"inApp"}""",
                        UseExactAudience = true, TargetUserIds = leaders.Select(x => x.EmployeeId).ToArray()
                    }, cancellationToken);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return OperationResult<Guid>.Ok(sampleRequestId, "Đã gửi. Chờ Leader duyệt vì khách còn mẫu chưa phản hồi.");
        }
        await _dbContext.SaveChangesAsync(cancellationToken);
        var stored = await _sender.Send(initialMessage, cancellationToken);
        if (!stored.Success || stored.Data is null)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return OperationResult<Guid>.Fail(stored.Message ?? "Could not save the initial summary.");
        }
        // Suppressed internal requests deliberately have no conversation/message or notification job.
        if (stored.Data.MessageId != Guid.Empty)
        {
            createdEvent.MessageId = stored.Data.MessageId;
            createdEvent.ConversationId = stored.Data.ConversationId;
            HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleRequestWorkflowNotificationQueue.Queue(
                _dbContext, createdEvent, initialMessage);
        }
        await _dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return OperationResult<Guid>.Ok(sampleRequestId, "Created sample request successfully.");
    }




    // ============================================================= Helper Methods =============================================================
    private static string? TrimToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string BuildLabSummaryMessage(
        string externalId,
        CreateSampleRequestCommand request)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Yêu cầu phối mẫu mới {externalId}");
        Append(builder, "Loại yêu cầu", request.RequestType);
        Append(builder, "Số lượng dự kiến", request.ExpectedQuantity);
        Append(builder, "Giá dự kiến", request.ExpectedPrice);
        Append(builder, "Số lượng mẫu", request.SampleQuantity);
        Append(builder, "Số ngày giao mẫu", request.NumberDeliverySampleDate);
        Append(builder, "Quy cách đóng gói", request.Package);
        Append(builder, "Trọng lượng bao", request.BagWeight);
        Append(builder, "Mã sản phẩm KH", request.CustomerProductCode);
        Append(builder, "Ngày yêu cầu giao", request.RequestDeliveryDate);
        Append(builder, "Ngày giao dự kiến", request.ExpectedDeliveryDate);
        Append(builder, "Ngày yêu cầu test mẫu", request.RequestTestSampleDate);
        Append(builder, "Ngày dự kiến báo giá", request.ExpectedPriceQuoteDate);
        Append(builder, "Loại thông tin", request.InfoType);
        Append(builder, "Ghi chú Sale", request.SaleComment);
        Append(builder, "Ghi chú khác", request.OtherComment);
        Append(builder, "Ghi chú bổ sung", request.AdditionalComment);

        Append(builder, "Tên sản phẩm", request.ProductName);
        Append(builder, "Mã màu", request.ColourCode);
        Append(builder, "Tên màu", request.ColourName);
        Append(builder, "Phụ gia", request.Additive);
        Append(builder, "Tỷ lệ sử dụng", request.UsageRate);
        Append(builder, "Yêu cầu sản phẩm", request.ProductRequirement);
        Append(builder, "Ghi chú Lab", request.LabComment);
        Append(builder, "GRS", request.GRS ?? false);
        Append(builder, "Loại GRS", request.GRSConsumerType);

        var message = builder.ToString().Trim();
        return message.Length <= 2000
            ? message
            : string.Concat(message.AsSpan(0, 1997), "...");
    }

    private static void Append(StringBuilder builder, string label, object? value)
    {
        var text = FormatValue(value);
        if (!string.IsNullOrWhiteSpace(text))
        {
            builder.AppendLine($"{label}: {text}");
        }
    }

    private static string? FormatValue(object? value)
    {
        return value switch
        {
            null => null,
            string text => string.IsNullOrWhiteSpace(text) ? null : text.Trim(),
            DateTime date => date.ToString("yyyy-MM-dd"),
            bool flag => flag ? "Có" : "Không",
            _ => value.ToString()
        };
    }

    private async Task<OperationResult<Guid>> ResolveManagerByAsync(
        Guid customerId,
        Guid companyId,
        Guid currentEmployeeId,
        CancellationToken cancellationToken)
    {
        var assignmentEmployeeId = await _dbContext.CustomerAssignments
            .AsNoTracking()
            .Where(x =>
                x.IsActive &&
                x.CustomerId == customerId &&
                x.CompanyId == companyId)
            .OrderByDescending(x => x.EmployeeId == currentEmployeeId)
            .ThenByDescending(x => x.UpdatedDate)
            .Select(x => x.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);

        if (assignmentEmployeeId != Guid.Empty)
        {
            return OperationResult<Guid>.Ok(assignmentEmployeeId);
        }

        var now = DateTime.Now;
        var activeClaims = _dbContext.CustomerClaims
            .AsNoTracking()
            .Where(x =>
                x.IsActive &&
                x.CustomerId == customerId &&
                x.CompanyId == companyId &&
                x.ExpiresAt > now);

        var claimCount = await activeClaims.CountAsync(cancellationToken);
        if (claimCount == 0)
        {
            return OperationResult<Guid>.Fail("Customer has no active assignment or claim.");
        }

        var claimEmployeeId = claimCount > 1
            ? await activeClaims
                .Where(x => x.EmployeeId == currentEmployeeId)
                .Select(x => x.EmployeeId)
                .FirstOrDefaultAsync(cancellationToken)
            : await activeClaims
                .Select(x => x.EmployeeId)
                .FirstOrDefaultAsync(cancellationToken);

        return claimEmployeeId == Guid.Empty
            ? OperationResult<Guid>.Fail("Customer has multiple active claims but none belongs to current user.")
            : OperationResult<Guid>.Ok(claimEmployeeId);
    }

    /// <summary>
    /// Kiểm tra tồn tại của product và tạo product
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    private async Task<OperationResult<Guid>> ResolveProductIdAsync(
        CreateSampleRequestCommand request,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        if (request.ProductId is { } productId && productId != Guid.Empty)
        {
            var existingProductCategoryExternalId = await _dbContext.Products
                .AsNoTracking()
                .Where(x =>
                    x.ProductId == productId &&
                    x.CompanyId == companyId &&
                    x.IsActive)
                .Select(x => x.Category!.ExternalId)
                .FirstOrDefaultAsync(cancellationToken);

            if (existingProductCategoryExternalId is null)
            {
                return OperationResult<Guid>.Fail("Product does not exist or is inactive.");
            }

            return SampleRequestProductCategoryRules.IsCanonical(existingProductCategoryExternalId)
                ? OperationResult<Guid>.Ok(productId)
                : OperationResult<Guid>.Fail("Bạn đang chọn loại sản phẩm củ.");
        }

        if (request.CategoryId is null || request.CategoryId == Guid.Empty)
        {
            return OperationResult<Guid>.Fail("Product CategoryId is invalid.");
        }

        var requestedCategoryExternalId = await _dbContext.Categories
            .AsNoTracking()
            .Where(x =>
                x.CategoryId == request.CategoryId.Value &&
                x.CompanyId == companyId &&
                x.IsActive == true &&
                x.Types == "Product")
            .Select(x => x.ExternalId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!SampleRequestProductCategoryRules.IsCanonical(requestedCategoryExternalId))
        {
            return OperationResult<Guid>.Fail("Bạn đang chọn loại sản phẩm củ.");
        }

        var newProduct = new Product
        {
            ProductId = Guid.CreateVersion7(),
            CompanyId = companyId,
            IsActive = true
        };

        ApplyProductValues(newProduct, request);

        if (request.ColourCode is not null)
        {
            var colourCodeResult = await SampleRequestColourCodeGenerator.ResolveAsync(
                _dbContext,
                request.ColourCode,
                excludedProductId: newProduct.ProductId,
                currentColourCode: null,
                cancellationToken);

            if (!colourCodeResult.Success)
            {
                return OperationResult<Guid>.Fail(colourCodeResult.Message ?? "ColourCode is invalid.");
            }

            newProduct.ColourCode = colourCodeResult.Data?.ColourCode;

            if (!string.IsNullOrWhiteSpace(colourCodeResult.Data?.AdditiveCode))
            {
                newProduct.Additive = colourCodeResult.Data.AdditiveCode;
            }
        }

        if (!string.IsNullOrWhiteSpace(newProduct.ColourCode))
        {
            var duplicated = await _dbContext.Products
                .AsNoTracking()
                .AnyAsync(x =>
                    x.ProductId != newProduct.ProductId &&
                    x.ColourCode == newProduct.ColourCode &&
                    x.IsActive,
                    cancellationToken);

            if (duplicated)
            {
                return OperationResult<Guid>.Fail("ColourCode already exists.");
            }
        }

        await _dbContext.Products.AddAsync(newProduct, cancellationToken);

        return OperationResult<Guid>.Ok(newProduct.ProductId);
    }

    private async Task<Product?> ReadProductAsync(
        Guid productId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        return _dbContext.Products.Local
            .FirstOrDefault(x => x.ProductId == productId && x.CompanyId == companyId && x.IsActive)
            ?? await _dbContext.Products
                .AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    x.ProductId == productId &&
                    x.CompanyId == companyId &&
                    x.IsActive,
                    cancellationToken);

    }


    private static void ApplyProductValues(
        Product product,
        CreateSampleRequestCommand request)
    {
        product.Name = TrimToNull(request.ProductName);
        product.ColourName = TrimToNull(request.ColourName);
        product.Additive = TrimToNull(request.Additive);
        product.UsageRate = request.UsageRate;
        product.DeltaE = TrimToNull(request.DeltaE);
        product.Requirement = TrimToNull(request.ProductRequirement);
        product.ExpiryType = TrimToNull(request.ExpiryType);
        product.StorageCondition = request.StorageCondition;
        product.LabComment = TrimToNull(request.LabComment);
        product.Procedure = TrimToNull(request.Procedure);
        product.RecycleRate = request.RecycleRate;
        product.TaicalRate = request.TaicalRate;
        product.Application = TrimToNull(request.Application);
        product.ProductUsage = TrimToNull(request.ProductUsage);
        product.PolymerMatchedIn = TrimToNull(request.PolymerMatchedIn);
        product.Code = TrimToNull(request.ProductCode);
        product.EndUser = TrimToNull(request.EndUser);
        product.FoodSafety = request.FoodSafety;
        product.RohsStandard = request.RohsStandard;
        product.ReachStandard = request.ReachStandard;
        product.MaxTemp = request.MaxTemp;
        product.WeatherResistance = TrimToNull(request.WeatherResistance);
        product.LightCondition = TrimToNull(request.LightCondition);
        product.VisualTest = TrimToNull(request.VisualTest);
        product.ReturnSample = request.ReturnSample;
        product.IsRecycle = request.IsRecycle ?? false;
        product.GRS = request.GRS ?? false;
        product.GRSConsumerType = request.GRSConsumerType;
        product.OtherComment = TrimToNull(request.ProductOtherComment);
        product.CategoryId = request.CategoryId!.Value;
        product.Weight = request.Weight;
        product.Unit = TrimToNull(request.Unit);
    }
}
