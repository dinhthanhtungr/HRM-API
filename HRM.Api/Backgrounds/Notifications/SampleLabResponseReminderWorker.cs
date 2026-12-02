using HRM.Application.Features.PLM.SampleRequests.Commands;
using MediatR;

namespace HRM.Api.Backgrounds.Notifications;

public sealed class SampleLabResponseReminderWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<SampleLabResponseReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                var mode = configuration["SampleLabResponseReminder:Mode"];
                if (mode is not ("Preview" or "Send")) continue;
                using var scope = scopes.CreateScope();
                var count = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new ProcessLabResponseReminders(mode == "Preview"), stoppingToken);
                logger.LogInformation("Lab initial response reminder {Mode}: {Count} sample requests.", mode, count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Lab initial response reminder iteration failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
