using HRM.Domain.Entities.ManufacturingSchema;
using Microsoft.EntityFrameworkCore;

namespace HRM.Infrastructure.DatabaseContext.ApplicationDbs;

public partial class ApplicationDbContext
{
    internal Dictionary<Guid, (Guid CompanyId, Guid OrderId)> NewManufacturingFormulaAuditRoots { get; } = [];

    public IDisposable BeginNewManufacturingFormulaAudit(MfgProductionOrder order, ManufacturingFormula formula)
    {
        if (order.CompanyId == Guid.Empty || order.MfgProductionOrderId == Guid.Empty
            || formula.ManufacturingFormulaId == Guid.Empty || formula.CompanyId != order.CompanyId
            || Entry(formula).State != EntityState.Added)
            throw new InvalidOperationException("New VA audit requires an added formula and its same-company MFG.");
        var id = formula.ManufacturingFormulaId;
        if (!NewManufacturingFormulaAuditRoots.TryAdd(id, (order.CompanyId, order.MfgProductionOrderId)))
            throw new InvalidOperationException("The new VA already has an audit parent scope.");
        return new NewFormulaAuditScope(() => NewManufacturingFormulaAuditRoots.Remove(id));
    }

    private sealed class NewFormulaAuditScope(Action release) : IDisposable
    {
        private Action? onDispose = release;
        public void Dispose() => Interlocked.Exchange(ref onDispose, null)?.Invoke();
    }
}
