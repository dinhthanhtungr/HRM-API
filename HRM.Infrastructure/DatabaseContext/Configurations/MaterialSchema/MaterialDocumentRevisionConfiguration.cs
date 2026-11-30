using HRM.Domain.Entities.AttachmentSchema;
using HRM.Domain.Entities.HrSchema;
using HRM.Domain.Entities.MaterialSchema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HRM.Infrastructure.DatabaseContext.ApplicationDbs.Configurations.MaterialSchema;

public sealed class MaterialDocumentRevisionConfiguration : IEntityTypeConfiguration<MaterialDocumentRevision>
{
    public void Configure(EntityTypeBuilder<MaterialDocumentRevision> entity)
    {
        entity.ToTable("MaterialDocumentRevision", "Material", t =>
            t.HasCheckConstraint("ck_material_document_sha256", "\"Sha256\"::text ~ '^[0-9A-Fa-f]{64}$'"));
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
        entity.Property(x => x.Sha256).HasColumnType("citext").IsRequired();
        entity.Property(x => x.FileName).IsRequired();
        entity.Property(x => x.DocumentType).IsRequired();
        entity.Property(x => x.ConfirmedAt).HasDefaultValueSql("now()");
        entity.HasIndex(x => new { x.CompanyId, x.MaterialId, x.Sha256 }).IsUnique();
        entity.HasOne<Material>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MaterialId })
            .HasPrincipalKey(x => new { x.CompanyId, x.MaterialId }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Employee>().WithMany().HasForeignKey(x => x.ConfirmedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<AttachmentModel>().WithMany().HasForeignKey(x => x.SourceAttachmentId).OnDelete(DeleteBehavior.Restrict);
    }
}
