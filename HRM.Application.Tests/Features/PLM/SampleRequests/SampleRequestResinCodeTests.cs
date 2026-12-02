using HRM.Application.Features.PLM.SampleRequests.Rules;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleRequestResinCodeTests
{
    [Theory]
    [InlineData("New", true)]
    [InlineData("InProgress", true)]
    [InlineData("SampleSent", false)]
    [InlineData("Completed", false)]
    public void RequiresCodeOnlyDuringProcessing(string status, bool expected)
    {
        Assert.Equal(expected, SampleRequestResinCode.IsRequired(status, isSaleUser: true));
        Assert.False(SampleRequestResinCode.IsRequired(status, isSaleUser: false));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("    ", false)]
    [InlineData(" ABC ", false)]
    [InlineData(" ABCD ", true)]
    public void ChecksTrimmedLength(string? code, bool expected)
        => Assert.Equal(expected, SampleRequestResinCode.IsValid(code));
}
