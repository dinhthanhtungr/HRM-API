using HRM.Application.Features.PLM.SampleRequests.Commands;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HRM.Application.Features.PLM.SampleRequests.Services.Workflow;

namespace HRM.Api.Backgrounds.Notifications;

public sealed class SampleFeedbackReminderWorker(IServiceScopeFactory scopes, ILogger<SampleFeedbackReminderWorker> logger,
    Microsoft.Extensions.Options.IOptions<HRM.Application.Features.PLM.SampleRequests.Services.Workflow.SampleFeedbackFeatureOptions> options)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var nextReminderAt = DateTimeOffset.MinValue;
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                await sender.Send(new ReleaseEligibleSampleFeedbackReviews(), stoppingToken);
                if (DateTimeOffset.UtcNow >= nextReminderAt)
                {
                    await sender.Send(new ProcessOverdueSampleFeedbackReminders(), stoppingToken);
                    nextReminderAt = DateTimeOffset.UtcNow.AddHours(1);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not process sample feedback reminders.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class SampleFeedbackFeatureRegistration
{
    public static IServiceCollection AddSampleFeedbackFollowUp(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SampleFeedbackFeatureOptions.SectionName);
        services.Configure<SampleFeedbackFeatureOptions>(section);
        if (section.Get<SampleFeedbackFeatureOptions>()?.Enabled == true)
            services.AddHostedService<SampleFeedbackReminderWorker>();
        return services;
    }
}
