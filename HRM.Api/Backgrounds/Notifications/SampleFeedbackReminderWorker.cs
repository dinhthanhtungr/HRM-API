using HRM.Application.Features.PLM.SampleRequests.Commands;
using MediatR;

namespace HRM.Api.Backgrounds.Notifications;

public sealed class SampleFeedbackReminderWorker(IServiceScopeFactory scopes, ILogger<SampleFeedbackReminderWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
