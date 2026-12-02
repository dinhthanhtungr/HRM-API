using HRM.Domain.Enums.Notifications;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;

namespace HRM.Application.Features.PLM.SampleRequests.Services;

[Flags]
internal enum SampleRequestNotificationAudience
{
    None = 0,
    LabTeam = 1,
    LabAdmins = 2,
    CustomerSales = 4,
    Presidents = 8,
    ResponsibleLab = 16
}

internal static class SampleRequestNotificationAudienceRules
{
    internal static SampleRequestNotificationAudience For(TopicNotifications topic, string? workflowEventType = null)
        => workflowEventType is SampleFlowRules.QuotationFinalized or SampleFlowRules.ChipFinalized
            ? SampleRequestNotificationAudience.CustomerSales
            : topic == TopicNotifications.SampleRequestMessageCreated && workflowEventType is (SampleRequestLabPauseRules.Rejected or Rules.SampleRequestWorkflowEvents.LabDeclined)
            ? SampleRequestNotificationAudience.CustomerSales | SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins
            : topic == TopicNotifications.SampleRequestMessageCreated && workflowEventType is SampleRequestLabPauseRules.Resumed or SampleFlowRules.LabFinalizationRequested or SampleFlowRules.ChipFinalizationRequested or
            SampleFlowRules.ChipThenSampleRequested or SampleFlowRules.ChipRequested or SampleFlowRules.KgRequested or SampleFlowRules.CompletionDeferred
            ? SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins
            : topic switch
    {
        TopicNotifications.SampleRequestLabResponseDue => SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins,
        TopicNotifications.SampleRequestMessageCreated => SampleRequestNotificationAudience.LabTeam,
        TopicNotifications.SampleRequestFormulaCompleted or
        TopicNotifications.SampleRequestSaleFeedbackDue or
        TopicNotifications.SampleRequestUpdated or
        TopicNotifications.SampleRequestSampleSent or
        TopicNotifications.SampleRequestFormulaUpdateRequested or
        TopicNotifications.SampleRequestReferencePriceAvailable => SampleRequestNotificationAudience.CustomerSales,
        TopicNotifications.SampleRequestPriceQuoteRequested =>
            SampleRequestNotificationAudience.CustomerSales | SampleRequestNotificationAudience.Presidents,
        TopicNotifications.SampleRequestFormulaUpdateApproved or
        TopicNotifications.SampleRequestFormulaUpdateRejected or
        TopicNotifications.SampleRequestFormulaUpdateCancelled or
        TopicNotifications.SampleRequestCancelled =>
            SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins,
        TopicNotifications.SampleRequestCustomerFeedbackRecorded =>
            SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins |
            SampleRequestNotificationAudience.ResponsibleLab,
        _ => SampleRequestNotificationAudience.None
    };
}
