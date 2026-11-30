using HRM.Infrastructure.Documents.Pdfs;

namespace HRM.Application.Tests.Features.CRM.Quotations;

public sealed class QuotationPdfFooterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankConfigurationKeepsRequiredQuotationFooter(string? configured)
    {
        Assert.Equal("ISO 9001/ISO 14001/ISO 45001",
            QuotationPdfDefaults.ResolveFooterText(configured, QuotationPdfDefaults.IsoStandards));
        Assert.Equal("26-10-2020",
            QuotationPdfDefaults.ResolveFooterText(configured, QuotationPdfDefaults.EffectiveDate));
        Assert.Equal("VA-SA-F01(02)",
            QuotationPdfDefaults.ResolveFooterText(configured, QuotationPdfDefaults.FormCode));
    }

    [Fact]
    public void ExplicitConfigurationIsPreserved()
        => Assert.Equal("CUSTOM-F01", QuotationPdfDefaults.ResolveFooterText(" CUSTOM-F01 ", QuotationPdfDefaults.FormCode));
}
