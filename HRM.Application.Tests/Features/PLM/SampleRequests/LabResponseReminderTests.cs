using HRM.Application.Features.PLM.SampleRequests.Commands;
using HRM.Domain.Entities.SampleRequestSchema;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class LabResponseReminderTests
{
    [Fact]
    public void RequiresBothTheRolloutDateAnd24ElapsedHours()
    {
        var start = new DateTime(2026, 11, 1);
        var sample = new SampleRequest { CreatedDate = start, IsActive = true };
        var requests = new[] { sample }.AsQueryable();
        Assert.Empty(ProcessLabResponseRemindersHandler.Due(requests, start.AddHours(24).AddTicks(-1)));
        Assert.Single(ProcessLabResponseRemindersHandler.Due(requests, start.AddHours(24)));
        sample.CreatedDate = start.AddTicks(-1);
        Assert.Empty(ProcessLabResponseRemindersHandler.Due(requests, start.AddDays(2)));
    }

    [Theory]
    [InlineData("LabNoteRecorded", "Đã nhận yêu cầu")]
    [InlineData("LabFormulaConfirmed", null)]
    [InlineData("SampleSent", null)]
    [InlineData("SampleRequestLabDeclined", "Thiếu nguyên liệu")]
    [InlineData("LabInitialResponseReminderSent", null)]
    public void RecordedLabWorkOrPriorWarningSuppressesTheReminder(string type, string? note)
    {
        var sample = new SampleRequest { CreatedDate = new(2026, 11, 1), IsActive = true };
        sample.WorkflowEvents.Add(new SampleRequestWorkflowEvent { EventType = type, Note = note });
        Assert.Empty(ProcessLabResponseRemindersHandler.Due(new[] { sample }.AsQueryable(), sample.CreatedDate.AddDays(2)));
    }
}
