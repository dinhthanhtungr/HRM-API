namespace HRM.Infrastructure.Documents.Pdfs;

internal static class QuotationPdfDefaults
{
    public const string IsoStandards = "ISO 9001/ISO 14001/ISO 45001";
    public const string FormCode = "VA-SA-F01(02)";
    public const string EffectiveDate = "26-10-2020";

    internal static string ResolveFooterText(string? configured, string fallback)
        => string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    public const string DeliveryTerms = "5-7 ngày/date";
    public const string DeliveryPlace = "Kho Khách hàng/at your warehouse";
    public const string Packaging = "25kg/bao dệt PP/25 kg/PP woven bag";
    public const string MinimumQuantity = "150kg";
    public const string PaymentTerms = "Thanh toán ngay/TT in 0 day";
}
