using System.Linq.Expressions;
using HRM.Domain.Entities.ManufacturingSchema;

namespace HRM.Application.Features.PLM.Manufacturing.Services.Audit;

internal static class MfgAuditActivityFields
{
    internal static readonly string[] Visible = ["Status", "Note", "LabNote", "PlpuNote", "Requirement", "QcCheck", "ColorName",
        "TotalQuantity", "TotalQuantityRequest", "NumOfBatches", "ExpectedDate", "ManufacturingDate",
        "StepOfProduct", "BagType", "Quantity", "LotNo", "itemType", "IsActive", "ManufacturingFormulaId", "MaterialId", "ProductId",
        "BaseQuantity", "AdjustedQuantity", "DeltaQuantity", "TakenQuantityGram", "FinalQuantityGram",
        "BatchQuantity", "AdjustmentType", "ApplyToNextBatches", "BatchNo", "TrialNo"];

    internal static Expression<Func<MfgAuditLog, bool>> Relevant()
    {
        // GetString translates to PostgreSQL ->> for any JSON scalar; this expression runs only in EF.
        Expression<Func<MfgAuditLog, bool>> predicate = row => row.Action != "Updated"
            || row.EntityType == nameof(ProductionSelectVersion);
        foreach (var field in Visible)
        {
            Expression<Func<MfgAuditLog, bool>> hasValue = row =>
                row.OldValues != null && row.OldValues.RootElement.GetProperty(field).GetString() != null
                || row.NewValues != null && row.NewValues.RootElement.GetProperty(field).GetString() != null;
            var body = new ReplaceParameter(hasValue.Parameters[0], predicate.Parameters[0]).Visit(hasValue.Body)!;
            predicate = Expression.Lambda<Func<MfgAuditLog, bool>>(Expression.OrElse(predicate.Body, body), predicate.Parameters);
        }
        return predicate;
    }

    private sealed class ReplaceParameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
