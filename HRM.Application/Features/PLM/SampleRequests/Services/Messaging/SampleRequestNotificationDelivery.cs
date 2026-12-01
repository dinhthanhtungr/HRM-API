using HRM.Application.Features.PLM.SampleRequests.Rules;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using HRM.Domain.Enums.Notifications;

namespace HRM.Application.Features.PLM.SampleRequests.Services;

internal static class SampleRequestNotificationDelivery
{
    internal const string History = "history";
    internal const string Inbox = "inbox";
    internal const string InApp = "inApp";

    internal static string For(TopicNotifications topic, string? workflowEvent, bool initial = false, bool urgent = false)
    {
        if (workflowEvent == SampleRequestWorkflowEvents.StandardReceived)
            return History;
        if (initial || urgent || workflowEvent is SampleFlowRules.StandardPriceApproved or SampleFlowRules.DeliveryReady or SampleFlowRules.KgRequested
                or SampleFlowRules.ChipRequested or SampleFlowRules.ChipThenSampleRequested
                or SampleFlowRules.LabFinalizationRequested or SampleFlowRules.ChipFinalizationRequested
                or SampleFlowRules.LowerPriceRequested
                or SampleRequestLabPauseRules.Rejected or SampleRequestLabPauseRules.Resumed
                or SampleRequestWorkflowEvents.LabDeclined
            || topic is TopicNotifications.SampleRequestCancelled or TopicNotifications.SampleRequestPriceQuoteRequested
                or TopicNotifications.SampleRequestLabNoteRecorded
                or TopicNotifications.SampleRequestFormulaUpdateRequested or TopicNotifications.SampleRequestDataChangeRequested
                or TopicNotifications.SampleRequestChangeRequested or TopicNotifications.SampleRequestUpdateRequested)
            return InApp;
        return Inbox;
    }
}
