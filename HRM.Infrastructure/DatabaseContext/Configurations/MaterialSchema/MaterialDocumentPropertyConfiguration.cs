using HRM.Domain.Entities.DevandqaSchema;
using HRM.Domain.Entities.MaterialSchema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HRM.Infrastructure.DatabaseContext.ApplicationDbs.Configurations.MaterialSchema;

public sealed class MaterialDocumentPropertyConfiguration : IEntityTypeConfiguration<MaterialDocumentProperty>
{
    public void Configure(EntityTypeBuilder<MaterialDocumentProperty> entity)
    {
        entity.ToTable("MaterialDocumentProperty", "Material", t =>
            t.HasCheckConstraint("ck_material_document_source_row", "\"SourceRowNumber\" > 0"));
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
        entity.Property(x => x.OriginalName).IsRequired();
        entity.HasIndex(x => new { x.MaterialDocumentRevisionId, x.SourceRowNumber }).IsUnique();
        entity.HasOne<MaterialDocumentRevision>().WithMany(x => x.Properties)
            .HasForeignKey(x => new { x.CompanyId, x.MaterialDocumentRevisionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<EvaluationStandard>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.EvaluationStandardId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
