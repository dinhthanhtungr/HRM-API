using HRM.Application.Commons.Pagination;
using HRM.Domain.Enums.WareHouses;

namespace HRM.Application.Features.DevAndQA.IQC.Dtos;

public enum IqcSummarySource
{
    Warehouse = 1,
    LabTest = 2
}

public class QCInputQuery : HRM.Application.Commons.Searching.ISmartSearchRequest
{
    public string? SearchSelections { get; set; }
    public string? SuggestionKeyword { get; set; }
    /// <summary>Ghép mẫu test độc lập vào summary; mặc định giữ danh sách kho legacy.</summary>
    public bool IncludeLabTests { get; set; }
    /// <summary>Nguồn summary/gợi ý; bỏ qua giữ contract includeLabTests cũ.</summary>
    public IqcSummarySource? Source { get; set; }
    internal bool IncludesLabTests => Source == IqcSummarySource.LabTest || Source is null && IncludeLabTests;
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 15;
    public Guid? QCInputByQCId { get; set; }
    public long VoucherDetailId { get; set; }
    public string? Keyword { get; set; }
    public bool? HasQC { get; set; }
    public VoucherDetailType? VoucherDetailType { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
}
