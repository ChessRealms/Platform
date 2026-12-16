using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity;

public sealed class IdentityEmailCleanupWorker(IServiceScopeFactory scopes, TimeProvider clock,
    IOptions<IdentityEmailCleanupOptions> options, ILogger<IdentityEmailCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(options.Value.BatchTimeout);
                var cleanup = scope.ServiceProvider.GetRequiredService<IdentityEmailCleanup>();
                if (await cleanup.RunBatchAsync(timeout.Token))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Identity email cleanup failed ({ExceptionType}). Retrying at the next interval.",
                    exception.GetType().Name);
            }

            await Task.Delay(options.Value.Interval, clock, stoppingToken);
        }
    }
}
