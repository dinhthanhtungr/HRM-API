using Microsoft.EntityFrameworkCore;
using HRM.Domain.Entities;
using HRM.Domain.Entities.ManufacturingSchema;

namespace HRM.Infrastructure.DatabaseContext.ApplicationDbs
{
    public partial class ApplicationDbContext
    {
        public DbSet<MfgAuditLog> MfgAuditLogs { get; set; } = default!;
        public virtual DbSet<ColorChipManufacturingRecord> ColorChipManufacturingRecords { get; set; } = default!;
        public DbSet<ManufacturingFormulaAdjustment> ManufacturingFormulaAdjustments { get; set; } = default!;
        public DbSet<ManufacturingFormulaAdjustmentBatch> ManufacturingFormulaAdjustmentBatches { get; set; } = default!;
        public DbSet<ManufacturingFormulaAdjustmentItem> ManufacturingFormulaAdjustmentItems { get; set; } = default!;
        public virtual DbSet<MfgProductionOrder> MfgProductionOrders { get; set; } = default!;
        public virtual DbSet<ManufacturingFormulaMaterial> ManufacturingFormulaMaterials { get; set; } = default!;
        public virtual DbSet<ManufacturingFormula> ManufacturingFormulas { get; set; } = default!;
        public virtual DbSet<ManufacturingFormulaVersion> ManufacturingFormulaVersions { get; set; } = default!;
        public virtual DbSet<ManufacturingFormulaVersionItem> ManufacturingFormulaVersionItems { get; set; } = default!;
        public virtual DbSet<MfgProductionOrderLoss> MfgProductionOrderLosses { get; set; } = default!;
        public virtual DbSet<MfgProductionOrderBomItemSubstitution> MfgProductionOrderBomItemSubstitutions { get; set; } = default!;
        public virtual DbSet<ProductionSelectVersion> ProductionSelectVersions { get; set; } = default!;
        public virtual DbSet<ProductStandardFormula> ProductStandardFormulas { get; set; } = default!;
        public virtual DbSet<MfgOrderPO> MfgOrderPOs { get; set; } = default!;
        public virtual DbSet<SchedualMfg> SchedualMfgs { get; set; } = default!;
    }
}
