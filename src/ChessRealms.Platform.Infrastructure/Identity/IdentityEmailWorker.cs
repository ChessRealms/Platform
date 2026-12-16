using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity;

internal sealed class IdentityEmailWorker<TDispatcher>(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<IdentityEmailDispatchOptions> options,
    ILogger<IdentityEmailWorker<TDispatcher>> logger) : BackgroundService
    where TDispatcher : class, IIdentityEmailDispatcher
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<TDispatcher>();
                using var timeout = new CancellationTokenSource(options.Value.AttemptTimeout, clock);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
                if (await dispatcher.DispatchNextAsync(attempt.Token))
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
                // Log the exception category only: database/provider messages may contain secrets.
                logger.LogWarning("{Dispatcher} failed ({ExceptionType}). Retrying on the next poll.",
                    typeof(TDispatcher).Name, exception.GetType().Name);
            }
            await Task.Delay(options.Value.PollDelay, clock, stoppingToken);
        }
    }
}
