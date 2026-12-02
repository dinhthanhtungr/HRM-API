using HRM.Domain.Entities.ManufacturingSchema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HRM.Infrastructure.DatabaseContext.Configurations.ManufacturingSchema;

public sealed class MfgAuditLogConfiguration : IEntityTypeConfiguration<MfgAuditLog>
{
    public void Configure(EntityTypeBuilder<MfgAuditLog> b)
    {
        b.ToTable("MfgAuditLogs", "manufacturing");
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).HasMaxLength(80).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(160).IsRequired();
        b.Property(x => x.ActorAccountSnapshot).HasMaxLength(256);
        b.Property(x => x.PerformedAtUtc).HasColumnType("timestamp with time zone");
        b.Property(x => x.OldValues).HasColumnType("jsonb");
        b.Property(x => x.NewValues).HasColumnType("jsonb");
        b.Property(x => x.Metadata).HasColumnType("jsonb");
        b.HasIndex(x => new { x.CompanyId, x.MfgProductionOrderId, x.PerformedAtUtc, x.Id })
            .HasDatabaseName("ix_mfg_audit_company_order_time");
        b.HasIndex(x => x.CorrelationId).HasDatabaseName("ix_mfg_audit_correlation");
        // No cascade from business records: deleting a source must not erase evidence.
    }
}
