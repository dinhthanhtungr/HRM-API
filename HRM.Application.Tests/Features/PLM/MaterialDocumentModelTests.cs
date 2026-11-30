using HRM.Domain.Entities.DevandqaSchema;
using HRM.Domain.Entities.MaterialSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HRM.Application.Tests.Features.PLM;

public sealed class MaterialDocumentModelTests
{
    [Fact]
    public void SourceRowsCanRepeatAStandardButCannotCrossCompanies()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql().Options);
        var revision = db.Model.FindEntityType(typeof(MaterialDocumentRevision))!;
        var line = db.Model.FindEntityType(typeof(MaterialDocumentProperty))!;
        Assert.Equal("Material", revision.GetSchema());
        Assert.Contains(revision.GetIndexes(), x => x.IsUnique &&
            x.Properties.Select(p => p.Name).SequenceEqual(["CompanyId", "MaterialId", "Sha256"]));
        var material = revision.GetForeignKeys().Single(x => x.PrincipalEntityType.ClrType == typeof(Material));
        Assert.Equal(["CompanyId", "MaterialId"], material.Properties.Select(p => p.Name).ToArray());
        foreach (var fk in line.GetForeignKeys())
            Assert.Equal("CompanyId", fk.Properties[0].Name);
        Assert.False(line.GetForeignKeys().Single(x => x.PrincipalEntityType.ClrType == typeof(EvaluationStandard)).IsRequired);
        Assert.Contains(line.GetIndexes(), x => x.IsUnique &&
            x.Properties.Select(p => p.Name).SequenceEqual(["MaterialDocumentRevisionId", "SourceRowNumber"]));
        Assert.DoesNotContain(line.GetIndexes(), x => x.IsUnique && x.Properties.Any(p => p.Name == "EvaluationStandardId"));
    }
}
