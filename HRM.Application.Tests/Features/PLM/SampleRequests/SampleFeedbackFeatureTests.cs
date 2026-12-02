using HRM.Api.Backgrounds.Notifications;
using HRM.Api.Controllers.PLM;
using HRM.Application.Features.PLM.SampleRequests.Commands;
using HRM.Application.Features.PLM.SampleRequests.Queries;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HRM.Application.Tests.Features.PLM.SampleRequests;

public sealed class SampleFeedbackFeatureTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void OnlyExplicitTrueRegistersWorker(string? value, bool enabled)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["SampleFeedbackFollowUp:Enabled"] = value }).Build();
        var services = new ServiceCollection();
        services.AddSampleFeedbackFollowUp(configuration);
        Assert.Equal(enabled ? 1 : 0, services.Count(s => s.ServiceType == typeof(IHostedService) &&
            s.ImplementationType == typeof(SampleFeedbackReminderWorker)));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(enabled, provider.GetRequiredService<IOptions<SampleFeedbackFeatureOptions>>().Value.Enabled);
    }

    [Fact]
    public async Task DisabledStopsWorkerHandlersAndPrivateEndpointsBeforeAnyDependencyAccess()
    {
        var features = Options.Create(new SampleFeedbackFeatureOptions());
        using var worker = new SampleFeedbackReminderWorker(null!, NullLogger<SampleFeedbackReminderWorker>.Instance, features);
        await worker.StartAsync(default);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(0, await new ProcessOverdueSampleFeedbackRemindersHandler(null!, null!, null!, null!, features).Handle(new(), default));
        var reviews = new SampleFeedbackReviewHandler(null!, null!, null!, null!, null!, features);
        Assert.Equal(0, await reviews.Handle(new ReleaseEligibleSampleFeedbackReviews(), default));
        Assert.False((await reviews.Handle(new ApproveSampleFeedbackReview(Guid.NewGuid(), "approve"), default)).Success);
        var backlog = await new GetOverdueCustomerFeedbackQueryHandler(null!, null!, null!, features).Handle(new(Guid.NewGuid()), default);
        Assert.Equal(0, backlog.UnansweredSampleCount);
        Assert.Empty(backlog.OverdueItems);
        var controller = new SampleRequestsController(null!, null!);
        Assert.IsType<NotFoundResult>(await controller.GetOverdueCustomerFeedback(Guid.NewGuid(), default, features));
        Assert.IsType<NotFoundResult>(await controller.ApproveFeedbackReview(Guid.NewGuid(), new("approve"), default, features));
    }
}
