using HRM.Application.Features.PLM.SampleRequests.Services;
using HRM.Domain.Enums.Notifications;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleRequestNotificationAudienceTests
{
    [Fact]
    public void HttpClientCannotSelectInitialMessageDeliveryPolicy()
    {
        var command = System.Text.Json.JsonSerializer.Deserialize<
            HRM.Application.Features.PLM.SampleRequests.Commands.SendSampleRequestMessage.SendSampleRequestMessageCommand>(
            "{\"isInitialMessage\":true,\"useDefaultSilentWatchersWhenOmitted\":true}",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.False(command.IsInitialMessage);
        Assert.False(command.UseDefaultSilentWatchersWhenOmitted);
    }

    [Theory]
    [InlineData(TopicNotifications.SampleRequestDirectPatchNotified)]
    [InlineData(TopicNotifications.SampleRequestDataChangeRequested)]
    [InlineData(TopicNotifications.SampleRequestDataChangeApproved)]
    [InlineData(TopicNotifications.SampleRequestDataChangeRejected)]
    public void InformationalEventsDoNotBroadcast(TopicNotifications topic)
        => Assert.Equal(SampleRequestNotificationAudience.None, SampleRequestNotificationAudienceRules.For(topic));

    [Theory]
    [InlineData(TopicNotifications.SampleRequestUpdated)]
    [InlineData(TopicNotifications.SampleRequestFormulaCompleted)]
    [InlineData(TopicNotifications.SampleRequestSampleSent)]
    [InlineData(TopicNotifications.SampleRequestFormulaUpdateRequested)]
    [InlineData(TopicNotifications.SampleRequestReferencePriceAvailable)]
    [InlineData(TopicNotifications.SampleRequestSaleFeedbackDue)]
    public void SalesActionsNotifyCustomerSales(TopicNotifications topic)
        => Assert.Equal(SampleRequestNotificationAudience.CustomerSales, SampleRequestNotificationAudienceRules.For(topic));

    [Theory]
    [InlineData(TopicNotifications.SampleRequestFormulaUpdateApproved)]
    [InlineData(TopicNotifications.SampleRequestFormulaUpdateRejected)]
    [InlineData(TopicNotifications.SampleRequestFormulaUpdateCancelled)]
    [InlineData(TopicNotifications.SampleRequestCancelled)]
    [InlineData(TopicNotifications.SampleRequestLabResponseDue)]
    public void LabActionsNotifyLabTeamAndAdmins(TopicNotifications topic)
        => Assert.Equal(SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins,
            SampleRequestNotificationAudienceRules.For(topic));

    [Fact]
    public void CustomerFeedbackIncludesTheResponsibleLabEmployee()
        => Assert.Equal(SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins
            | SampleRequestNotificationAudience.ResponsibleLab,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestCustomerFeedbackRecorded));

    [Theory]
    [InlineData("LabStandardReceived", "history")]
    [InlineData("CustomerFeedbackRecorded", "inbox")]
    [InlineData("TrialSampleRequested", "inApp")]
    [InlineData("SampleDeliveryReady", "inApp")]
    [InlineData("QuotationFormulaFinalized", "inbox")]
    public void NotificationDeliverySeparatesHistoryInboxAndInApp(string eventType, string expected)
        => Assert.Equal(expected, SampleRequestNotificationDelivery.For(TopicNotifications.SampleRequestMessageCreated, eventType));

    [Theory]
    [InlineData("QuotationFormulaFinalized")]
    [InlineData(HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleFlowRules.ChipFinalized)]
    public void LabFinalizationHandsWorkBackToCustomerSales(string eventType)
        => Assert.Equal(SampleRequestNotificationAudience.CustomerSales,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestMessageCreated, eventType));

    [Fact]
    public void PriceReviewAlsoNotifiesPresident()
        => Assert.Equal(SampleRequestNotificationAudience.CustomerSales | SampleRequestNotificationAudience.Presidents,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestPriceQuoteRequested));

    [Fact]
    public void OrdinaryMessagesNotifyLabTeamByDefault()
        => Assert.Equal(SampleRequestNotificationAudience.LabTeam,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestMessageCreated));

    [Fact]
    public void PersistedLabFinalizationRequestAlsoNotifiesLabAdmins()
        => Assert.Equal(SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestMessageCreated,
                HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleFlowRules.LabFinalizationRequested));

    [Theory]
    [InlineData("ColorChipRequested")]
    [InlineData("TrialSampleRequested")]
    [InlineData("RequestCompletionDeferred")]
    public void CompletionChangesAlsoNotifyLabAdmins(string eventType)
        => Assert.Equal(SampleRequestNotificationAudience.LabTeam | SampleRequestNotificationAudience.LabAdmins,
            SampleRequestNotificationAudienceRules.For(TopicNotifications.SampleRequestMessageCreated, eventType));
}
