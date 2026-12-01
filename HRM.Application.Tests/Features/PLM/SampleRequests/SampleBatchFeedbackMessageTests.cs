using HRM.Application.Features.PLM.SampleRequests.DeliveryOptions;
using HRM.Application.Features.PLM.SampleRequests.Commands.DispatchWorkflowNotification;
using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Domain.Entities.SampleRequestSchema;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleBatchFeedbackMessageTests
{
    [Fact]
    public void GroupedPublicationRequiresScopedActorAndNeverUsesTheRetryHashAsMessageText()
    {
        var evt = new SampleRequestWorkflowEvent { Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), SampleRequestId = Guid.NewGuid(),
            RecordedByEmployeeId = Guid.NewGuid(), EventType = RecordSampleBatchFeedbackCommandHandler.EventType, Note = "retry-hash" };
        Assert.True(SampleRequestWorkflowPublicationRules.IsTrustedPublication(evt, evt.SampleRequestId, evt.CompanyId, evt.RecordedByEmployeeId.Value, true));
        Assert.False(SampleRequestWorkflowPublicationRules.IsTrustedPublication(evt, evt.SampleRequestId, Guid.NewGuid(), evt.RecordedByEmployeeId.Value, true));
        var message = WorkflowMessageText.Build(evt, null, "Feedback", null, null, false, "Combined notes", null);
        Assert.Equal("Combined notes", message.Body);
        var fallback = WorkflowMessageText.Build(evt, null, "Feedback", null, null, false, null, null);
        Assert.DoesNotContain("retry-hash", fallback.Body);
    }
    [Fact]
    public void ListsOnlyApprovedFormulaCodes()
    {
        Assert.Equal("Mẫu đạt: VU1, VU3.", SampleBatchFeedbackMessage.Build([
            ("VU1", true), ("VU2", false), (" VU3 ", true), ("vu1", true)]));
        Assert.Equal("Chưa có mẫu đạt trong đợt này.", SampleBatchFeedbackMessage.Build([("VU2", false)]));
    }

    [Fact]
    public void ListsAllApprovedCodesInTheBatch()
    {
        var rows = Enumerable.Range(1, 30).Select(i => ((string?)$"VU{i:00}", true));
        var message = SampleBatchFeedbackMessage.Build(rows);
        Assert.InRange(message.Length, 1, 2000);
        foreach (var i in Enumerable.Range(1, 30)) Assert.Contains($"VU{i:00}", message);
    }
}
