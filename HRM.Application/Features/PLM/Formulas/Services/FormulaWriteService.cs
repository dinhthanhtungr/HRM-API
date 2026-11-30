using HRM.Application.Abstractions.Commons.ExternalIds;
using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Features.PLM.MaterialProcessing.Services;
using HRM.Application.Features.PLM.Formulas.Commands.UpdateFormulaStatus;
using HRM.Application.Features.PLM.Formulas.Dtos.Commons;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.DataChangeRequests;
using HRM.Application.Features.PLM.SampleRequests.SampleTrials;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Entities.MaterialSchema;
using HRM.Domain.Enums.Category;
using HRM.Domain.Enums.Formulas;
using HRM.Domain.Enums.Manufacturings;
using HRM.Domain.Enums.Materials;
using HRM.Domain.Enums.Products;
using HRM.Domain.Enums.SampleRequests;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.Formulas.Services;

internal sealed class FormulaWriteService
{
    private const decimal MaxQuantity = 999999999999.9999999999m;
    private const decimal MaxPrice = 9999999999999999.999999m;
    // Temporary: allow existing unavailable materials while formulas are still being developed.
    // Set to true to restore purchase-availability validation on formula writes.
    private const bool EnforceMaterialPurchaseAvailabilityOnFormulaWrite = false;

    private readonly IPLMWriteDbContext _dbContext;
    private readonly IExternalIdService _externalIdService;

    public FormulaWriteService(
        IPLMWriteDbContext dbContext,
        IExternalIdService externalIdService)
    {
        _dbContext = dbContext;
        _externalIdService = externalIdService;
    }

    public async Task<string> ResolveExternalIdAsync(
        Guid companyId,
        string? requestedExternalId,
        Guid? excludedFormulaId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedExternalId))
        {
            return await _externalIdService.GenerateMonthlyCodeAsync(
                companyId,
                DocumentPrefix.VU.ToString(),
                cancellationToken);
        }

        var externalId = requestedExternalId.Trim();
        if (externalId.Length > 50)
        {
            throw new InvalidOperationException("Formula external id must not exceed 50 characters.");
        }

        var duplicated = await _dbContext.Formulas
            .AsNoTracking()
            .AnyAsync(x =>
                x.CompanyId == companyId &&
                x.ExternalId == externalId &&
                (!excludedFormulaId.HasValue || x.FormulaId != excludedFormulaId.Value),
                cancellationToken);

        if (duplicated)
        {
            throw new InvalidOperationException("Formula external id already exists.");
        }

        return externalId;
    }

    public static string NormalizeRequiredName(string? name)
    {
        var normalizedName = name?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new InvalidOperationException("Formula name is required.");
        }

        if (normalizedName.Length > 200)
        {
            throw new InvalidOperationException("Formula name must not exceed 200 characters.");
        }

        return normalizedName;
    }

    public async Task<string> ResolveNameAsync(
        Guid companyId,
        Guid productId,
        string? requestedName,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            return NormalizeRequiredName(requestedName);
        }

        var existingNames = await _dbContext.Formulas
            .AsNoTracking()
            .Where(x =>
                x.CompanyId == companyId &&
                x.ProductId == productId &&
                x.IsActive)
            .Select(x => x.Name)
            .ToListAsync(cancellationToken);

        var nextNumber = existingNames
            .Select(TryParseGeneratedNameNumber)
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .DefaultIfEmpty(0)
            .Max() + 1;

        return $"F{nextNumber:000}";
    }

    public async Task<Product> LoadProductAsync(
        Guid companyId,
        Guid productId,
        CancellationToken cancellationToken)
    {
        if (productId == Guid.Empty)
        {
            throw new InvalidOperationException("ProductId is required.");
        }

        var product = await _dbContext.Products
            .FirstOrDefaultAsync(x =>
                x.ProductId == productId &&
                x.CompanyId == companyId &&
                x.IsActive,
                cancellationToken);

        return product ?? throw new InvalidOperationException("Product was not found or is inactive.");
    }

    public async Task ReplaceMaterialsAsync(
        Formula formula,
        IReadOnlyList<UpsertFormulaMaterialRequest>? requests,
        Guid companyId,
        CancellationToken cancellationToken,
        Guid? actingEmployeeId = null)
    {
        if (requests is null)
        {
            return;
        }

        var activeRows = await _dbContext.FormulaMaterials
            .Where(x => x.FormulaId == formula.FormulaId && x.IsActive)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        var hasSentKg = await _dbContext.SampleRequestSampleTrials.AsNoTracking().AnyAsync(x => x.IsActive &&
            x.FormulaId == formula.FormulaId && x.SampleRequest.CompanyId == companyId &&
            x.DeliveredSampleQuantityKg > 0 && x.SentDate != null, cancellationToken);
        var chipOnlyDelivery = !hasSentKg && string.Equals(formula.Status, FormulaStatus.SampleSent.ToString(), StringComparison.OrdinalIgnoreCase) &&
            await FormulaLastDeliveryReader.ReadCompositionEditableAsync(_dbContext, companyId,
                formula.FormulaId, formula.Status, cancellationToken);
        if (hasSentKg || !FormulaMaterialMutationRules.CanReplaceMaterials(formula.Status, chipOnlyDelivery))
        {
            var currentComposition = activeRows
                .Select(x => new FormulaMaterialCompositionItem(
                    x.itemType,
                    x.MaterialId ?? x.ProductId ?? Guid.Empty,
                    x.Quantity))
                .ToArray();
            var requestedComposition = requests
                .Select(x => new FormulaMaterialCompositionItem(
                    x.ItemType,
                    x.ItemId,
                    RoundQuantity(x.Quantity)))
                .ToArray();
            var hasCompositionChanges = FormulaMaterialMutationRules.HasCompositionChanges(
                currentComposition,
                requestedComposition);

            if (hasSentKg && hasCompositionChanges)
                throw new InvalidOperationException("This formula has been sent in kg. Create a new formula and sample request to change its composition.");
            FormulaMaterialMutationRules.EnsureCanReplaceMaterials(
                formula.Status,
                hasCompositionChanges, chipOnlyDelivery);

            // FE có thể gửi lại nguyên danh sách trên form đầy đủ. Ở status bị khóa,
            // payload giống dữ liệu hiện tại là no-op để các field header vẫn được lưu.
            return;
        }

        foreach (var row in activeRows)
        {
            row.IsActive = false;
        }

        var materialIds = requests.Where(x => IsMaterialType(x.ItemType))
            .Select(x => x.ItemId).Distinct().ToArray();
        var materialSnapshots = new Dictionary<Guid, ItemSnapshot>();
        if (materialIds.Length > 1)
        {
            materialSnapshots = await AvailableMaterials(companyId)
                .Where(x => materialIds.Contains(x.MaterialId))
                .Select(x => new
                {
                    x.MaterialId,
                    Snapshot = new ItemSnapshot(x.CategoryId, x.Name ?? "", x.ExternalId ?? "", x.Unit)
                })
                .ToDictionaryAsync(x => x.MaterialId, x => x.Snapshot, cancellationToken);
        }

        var lineNo = 1;
        foreach (var request in requests)
        {
            var row = await BuildMaterialRowAsync(
                formula,
                request,
                companyId,
                lineNo,
                cancellationToken, actingEmployeeId, materialSnapshots);

            await _dbContext.FormulaMaterials.AddAsync(row, cancellationToken);
            lineNo++;
        }

        formula.TotalPrice = requests.Sum(x => RoundPrice(x.Quantity * (x.UnitPrice ?? 0m)));
    }

    /// <summary>
    /// Applies the editable Formula fields and optional material replacement without saving.
    /// The caller owns the transaction and creates any required Formula version afterwards.
    /// </summary>
    public async Task ApplyFormulaUpdateAsync(
        Formula formula,
        UpsertFormulaRequest request,
        Guid companyId,
        Guid employeeId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (!FormulaMaterialMutationRules.CanReplaceMaterials(formula.Status) &&
            ((request.ProductId.HasValue && request.ProductId != formula.ProductId) ||
             (request.ExternalId is not null && request.ExternalId.Trim() != formula.ExternalId) ||
             (request.Name is not null && request.Name.Trim() != formula.Name) ||
             (request.StepOfProduct.HasValue && request.StepOfProduct != formula.StepOfProduct) ||
             (request.IsSelect.HasValue && request.IsSelect != formula.IsSelect)))
            throw new InvalidOperationException("A sent or finalized formula is locked. Use the appropriate workflow action.");
        // Validate/handle materials first so a locked composition change cannot leave
        // other tracked fields mutated in the current request scope.
        await ReplaceMaterialsAsync(formula, request.Materials, companyId, cancellationToken, employeeId);

        if (request.ProductId is { } productId && productId != Guid.Empty)
        {
            var product = await LoadProductAsync(companyId, productId, cancellationToken);
            formula.ProductId = product.ProductId;
            formula.Product = product;
        }

        formula.ExternalId = await ResolveExternalIdAsync(
            companyId,
            request.ExternalId,
            formula.FormulaId,
            cancellationToken);
        formula.Name = NormalizeRequiredName(request.Name);
        formula.Note = TrimToNull(request.Note);
        ValidateStepOfProduct(request.StepOfProduct);
        formula.StepOfProduct = request.StepOfProduct;
        formula.EffectiveDate = request.EffectiveDate;
        formula.IsSelect = request.IsSelect ?? formula.IsSelect;
        formula.UpdatedBy = employeeId;
        formula.UpdatedDate = now;
    }

    public static void ValidateStepOfProduct(StepOfProduct? stepOfProduct)
    {
        if (stepOfProduct.HasValue && !Enum.IsDefined(stepOfProduct.Value))
        {
            throw new InvalidOperationException("StepOfProduct is invalid.");
        }
    }

    public async Task<IReadOnlyList<SampleRequestSampleSentTarget>> MarkSampleRequestsAsSampleSentAsync(
        Guid formulaId,
        Guid formulaProductId,
        Guid companyId,
        Guid employeeId,
        DateTime now,
        Guid sentByEmployeeId,
        DateTime sentDate,
        Guid? sampleRequestId,
        CancellationToken cancellationToken)
    {
        var sampleRequests = sampleRequestId.HasValue
            ? await LoadTargetSampleRequestsAsync(
                formulaId,
                formulaProductId,
                companyId,
                sampleRequestId.Value,
                cancellationToken)
            : await _dbContext.SampleRequests
                .Where(x =>
                    x.FormulaId == formulaId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    x.Status != SampleRequestStatus.SampleSent.ToString())
                .ToListAsync(cancellationToken);

        foreach (var sampleRequest in sampleRequests)
        {
            var oldStatus = sampleRequest.Status;
            SampleRequestStatusTransitionRules.MarkSampleSent(sampleRequest);
            sampleRequest.SendBy = sentByEmployeeId;
            sampleRequest.SendDate = sentDate;
            sampleRequest.UpdatedBy = employeeId;
            sampleRequest.UpdatedDate = now;
            await SampleRequestDataChangeAuditHelper.AddStatusTransitionAuditIfChangedAsync(
                _dbContext.AuditLogs,
                sampleRequest,
                oldStatus,
                employeeId,
                now,
                "FormulaSampleSent",
                cancellationToken);
        }

        return sampleRequests
            .Select(x => new SampleRequestSampleSentTarget(x.SampleRequestId, x.ExternalId))
            .ToArray();
    }

    public async Task<SampleRequestSampleTrial> EnsureSampleSentTrialAsync(
        SampleRequest sampleRequest,
        Guid formulaId,
        string formulaExternalId,
        Guid companyId,
        Guid currentEmployeeId,
        DateTime now,
        decimal deliveredSampleQuantityKg,
        CancellationToken cancellationToken)
    {
        var trial = await _dbContext.SampleRequestSampleTrials
            .Where(x =>
                x.SampleRequestId == sampleRequest.SampleRequestId &&
                x.IsActive &&
                x.Status == SampleTrialStatus.Draft &&
                (!x.FormulaId.HasValue || x.FormulaId == formulaId))
            .OrderByDescending(x => x.TrialNo)
            .FirstOrDefaultAsync(cancellationToken);

        if (trial is null)
        {
            var nextTrialNo = (await _dbContext.SampleRequestSampleTrials
                .Where(x => x.SampleRequestId == sampleRequest.SampleRequestId)
                .Select(x => (int?)x.TrialNo)
                .MaxAsync(cancellationToken) ?? 0) + 1;

            trial = new SampleRequestSampleTrial
            {
                SampleRequestSampleTrialId = Guid.CreateVersion7(),
                SampleRequestId = sampleRequest.SampleRequestId,
                TrialNo = nextTrialNo,
                CreatedBy = currentEmployeeId,
                CreatedDate = now,
                IsActive = true
            };

            await _dbContext.SampleRequestSampleTrials.AddAsync(trial, cancellationToken);
        }

        FormulaSampleSentRules.PrepareTrialForDelivery(
            trial,
            formulaId,
            formulaExternalId,
            currentEmployeeId,
            now,
            deliveredSampleQuantityKg);

        SampleRequestSampleTrialMutationRules.PopulateSnapshots(trial, sampleRequest);
        return trial;
    }

    public async Task<IReadOnlyList<SampleRequestFormulaCompletedTarget>> MarkSampleRequestsAsFormulaCompletedAsync(
        Guid formulaId,
        Guid formulaProductId,
        Guid companyId,
        Guid employeeId,
        DateTime now,
        Guid? sampleRequestId,
        CancellationToken cancellationToken)
    {
        var sampleRequests = sampleRequestId.HasValue
            ? await LoadTargetSampleRequestsAsync(
                formulaId,
                formulaProductId,
                companyId,
                sampleRequestId.Value,
                cancellationToken)
            : await _dbContext.SampleRequests
                .Where(x =>
                    x.FormulaId == formulaId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    x.Status != SampleRequestStatus.Completed.ToString())
                .ToListAsync(cancellationToken);

        foreach (var sampleRequest in sampleRequests)
        {
            var oldStatus = sampleRequest.Status;
            sampleRequest.FormulaId = formulaId;
            SampleRequestStatusTransitionRules.MarkCustomerApproved(sampleRequest);
            sampleRequest.UpdatedBy = employeeId;
            sampleRequest.UpdatedDate = now;
            await SampleRequestDataChangeAuditHelper.AddStatusTransitionAuditIfChangedAsync(
                _dbContext.AuditLogs,
                sampleRequest,
                oldStatus,
                employeeId,
                now,
                "FormulaCustomerApproved",
                cancellationToken);
        }

        var productFormulas = await _dbContext.Formulas
            .Where(x =>
                x.CompanyId == companyId &&
                x.ProductId == formulaProductId &&
                x.IsActive)
            .ToListAsync(cancellationToken);

        foreach (var productFormula in productFormulas)
        {
            productFormula.IsSelect = productFormula.FormulaId == formulaId;
            if (productFormula.FormulaId == formulaId)
            {
                productFormula.Status = FormulaStatus.Completed.ToString();
                productFormula.UpdatedBy = employeeId;
                productFormula.UpdatedDate = now;
            }
        }

        return sampleRequests
            .Select(x => new SampleRequestFormulaCompletedTarget(x.SampleRequestId, x.ExternalId))
            .ToArray();
    }

    private async Task<List<SampleRequest>> LoadTargetSampleRequestsAsync(
        Guid formulaId,
        Guid formulaProductId,
        Guid companyId,
        Guid sampleRequestId,
        CancellationToken cancellationToken)
    {
        if (sampleRequestId == Guid.Empty)
        {
            throw new InvalidOperationException("SampleRequestId is invalid.");
        }

        var sampleRequest = await _dbContext.SampleRequests
            .Include(x => x.Customer)
            .Include(x => x.Product)
            .ThenInclude(x => x.Category)
            .FirstOrDefaultAsync(x =>
                x.SampleRequestId == sampleRequestId &&
                x.CompanyId == companyId &&
                x.IsActive,
                cancellationToken);

        if (sampleRequest is null)
        {
            throw new InvalidOperationException("Sample request was not found or is inactive.");
        }

        if (sampleRequest.ProductId != formulaProductId)
        {
            throw new InvalidOperationException("Formula does not belong to this sample request product.");
        }

        if (string.Equals(sampleRequest.Status, SampleRequestStatus.Completed.ToString(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sampleRequest.Status, SampleRequestStatus.Cancelled.ToString(), StringComparison.OrdinalIgnoreCase) ||
            sampleRequest.Status == "LabDeclined" ||
            string.Equals(sampleRequest.Status, SampleRequestStatus.FormulaUpdateRequested.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("This sample request cannot receive a new sample in its current status.");
        }

        if (sampleRequest.FormulaId.HasValue &&
            sampleRequest.FormulaId.Value != Guid.Empty &&
            sampleRequest.FormulaId.Value != formulaId &&
            string.Equals(sampleRequest.Status, SampleRequestStatus.Completed.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Completed sample request cannot be relinked through formula status update.");
        }

        return [sampleRequest];
    }

    private static string? TrimToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<FormulaMaterial> BuildMaterialRowAsync(
        Formula formula,
        UpsertFormulaMaterialRequest request,
        Guid companyId,
        int fallbackLineNo,
        CancellationToken cancellationToken, Guid? actingEmployeeId,
        IReadOnlyDictionary<Guid, ItemSnapshot> materialSnapshots)
    {
        ValidateMaterialRequest(request);

        var lineNo = fallbackLineNo;
        var unitPrice = RoundPrice(request.UnitPrice ?? 0m);
        var quantity = RoundQuantity(request.Quantity);
        var totalPrice = RoundPrice(quantity * unitPrice);

        var materialId = IsMaterialType(request.ItemType) ? request.ItemId : (Guid?)null;
        var productId = IsProductType(request.ItemType) ? request.ItemId : (Guid?)null;

        var previewProduct = IsProductType(request.ItemType)
            ? await ProcessingPreviewIdentity.ResolveAsync(_dbContext, request.ItemId, companyId,
                (actingEmployeeId ?? formula.UpdatedBy ?? formula.CreatedBy).GetValueOrDefault(), DateTime.Now, cancellationToken) : null;
        if (previewProduct is not null) productId = previewProduct.ProductId;
        ItemSnapshot? materialSnapshot = null;
        if (materialId is Guid requestedMaterialId && !materialSnapshots.TryGetValue(requestedMaterialId, out materialSnapshot))
        {
            materialSnapshot = await FindMaterialSnapshotAsync(requestedMaterialId, companyId, cancellationToken);
            if (materialSnapshot is null)
            {
                var prepared = await ProcessingPreviewIdentity.ResolveMaterialAsync(_dbContext, requestedMaterialId, companyId,
                    (actingEmployeeId ?? formula.UpdatedBy ?? formula.CreatedBy).GetValueOrDefault(), DateTime.Now, cancellationToken);
                if (prepared is not null)
                {
                    materialId = prepared.MaterialId;
                    materialSnapshot = new ItemSnapshot(prepared.CategoryId, prepared.Name ?? "", prepared.ExternalId ?? "", prepared.Unit);
                }
            }
        }
        var snapshot = previewProduct is not null
            ? new ItemSnapshot(previewProduct.CategoryId, previewProduct.Name ?? "", previewProduct.ColourCode ?? "", previewProduct.Unit)
            : materialSnapshot ?? await ResolveItemSnapshotAsync(request, companyId, cancellationToken);

        return new FormulaMaterial
        {
            FormulaMaterialId = Guid.CreateVersion7(),
            FormulaId = formula.FormulaId,
            MaterialId = materialId,
            ProductId = productId,
            CategoryId = snapshot.CategoryId,
            Quantity = quantity,
            UnitPrice = unitPrice,
            TotalPrice = totalPrice,
            itemType = request.ItemType,

            MaterialNameSnapshot = snapshot.Name,
            MaterialExternalIdSnapshot = snapshot.ExternalId,
            Unit = snapshot.Unit,
            IsActive = true,
            LineNo = lineNo,
            Formula = formula
        };
    }

    private static void ValidateMaterialRequest(UpsertFormulaMaterialRequest request)
    {
        if (request.ItemId == Guid.Empty)
        {
            throw new InvalidOperationException("Formula material item id is required.");
        }

        if (!Enum.IsDefined(typeof(ItemType), request.ItemType))
        {
            throw new InvalidOperationException("Formula material item type is invalid.");
        }

        if (request.Quantity <= 0 || request.Quantity > MaxQuantity)
        {
            throw new InvalidOperationException("Formula material quantity is invalid.");
        }

        if (request.UnitPrice is < 0 or > MaxPrice)
        {
            throw new InvalidOperationException("Formula material unit price is invalid.");
        }
    }

    private IQueryable<Material> AvailableMaterials(Guid companyId) =>
        _dbContext.Materials.AsNoTracking().Where(x =>
            x.CompanyId == companyId &&
            x.IsActive == true &&
            (!EnforceMaterialPurchaseAvailabilityOnFormulaWrite ||
             x.PurchaseAvailability == null ||
             x.PurchaseAvailability.Status != MaterialPurchaseStatus.Unavailable));

    private async Task<ItemSnapshot> ResolveItemSnapshotAsync(
        UpsertFormulaMaterialRequest request,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        if (IsMaterialType(request.ItemType))
        {
            throw new InvalidOperationException(
                EnforceMaterialPurchaseAvailabilityOnFormulaWrite
                    ? "Formula material was not found, is inactive, or is no longer available for purchase."
                    : "Formula material was not found or is inactive.");
        }

        var product = await _dbContext.Products
            .AsNoTracking()
            .Where(x =>
                x.ProductId == request.ItemId &&
                x.CompanyId == companyId &&
                x.IsActive)
            .Select(x => new ItemSnapshot(
                x.CategoryId,
                x.Name ?? string.Empty,
                x.ColourCode ?? x.Code ?? string.Empty,
                x.Unit))
            .FirstOrDefaultAsync(cancellationToken);

        return product ?? throw new InvalidOperationException("Formula product item was not found or is inactive.");
    }

    private Task<ItemSnapshot?> FindMaterialSnapshotAsync(Guid materialId, Guid companyId, CancellationToken ct) =>
        AvailableMaterials(companyId).Where(x => x.MaterialId == materialId)
            .Select(x => new ItemSnapshot(x.CategoryId, x.Name ?? "", x.ExternalId ?? "", x.Unit))
            .FirstOrDefaultAsync(ct);

    private static bool IsMaterialType(ItemType itemType)
    {
        return itemType is ItemType.Material or ItemType.MaterialFailure;
    }

    private static bool IsProductType(ItemType itemType)
    {
        return itemType is ItemType.Product or ItemType.ProductFailure;
    }

    private static decimal RoundQuantity(decimal value)
    {
        return Math.Round(value, 10, MidpointRounding.AwayFromZero);
    }

    private static decimal RoundPrice(decimal value)
    {
        return Math.Round(value, 6, MidpointRounding.AwayFromZero);
    }

    private static int? TryParseGeneratedNameNumber(string? name)
    {
        var normalizedName = name?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedName) ||
            normalizedName.Length < 2 ||
            normalizedName[0] != 'F')
        {
            return null;
        }

        var numberText = normalizedName[1..];
        return numberText.All(char.IsDigit) &&
            int.TryParse(numberText, out var number)
            ? number
            : null;
    }

    public static FormulaWriteResultDto ToResult(
        Formula formula,
        int updatedSampleRequestCount = 0,
        Guid? sampleRequestSampleTrialId = null)
    {
        return new FormulaWriteResultDto
        {
            FormulaId = formula.FormulaId,
            SampleRequestSampleTrialId = sampleRequestSampleTrialId,
            ExternalId = formula.ExternalId,
            Status = formula.Status,
            UpdatedSampleRequestCount = updatedSampleRequestCount,
            UpdatedDate = formula.UpdatedDate
        };
    }

    public sealed record SampleRequestSampleSentTarget(
        Guid SampleRequestId,
        string ExternalId);

    public sealed record SampleRequestFormulaCompletedTarget(
        Guid SampleRequestId,
        string ExternalId);

    private sealed record ItemSnapshot(
        Guid CategoryId,
        string Name,
        string ExternalId,
        string? Unit);
}
