using HRM.Domain.Enums.SampleRequests;

namespace HRM.Application.Features.PLM.SampleRequests.Rules;

internal static class SampleRequestResinCode
{
    public const string Error = "Nhập mã số nhựa hoặc mô tả có ít nhất 4 ký tự.";

    public static bool IsRequired(string? status, bool isSaleUser) =>
        isSaleUser && (SampleRequestStatusTransitionRules.IsStatus(status, SampleRequestStatus.New) ||
                       SampleRequestStatusTransitionRules.IsStatus(status, SampleRequestStatus.InProgress));

    public static bool IsValid(string? code) => code?.Trim().Length >= 4;
}
