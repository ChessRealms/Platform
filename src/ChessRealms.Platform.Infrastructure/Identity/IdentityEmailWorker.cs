using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChessRealms.Platform.Infrastructure.Identity;

internal sealed class IdentityEmailQueueOptions<TDispatcher> where TDispatcher : class, IIdentityEmailDispatcher
{
    public int Concurrency { get; set; } = 1;
}

internal sealed class IdentityEmailWorker<TDispatcher>(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    TimeProvider clock,
    IOptions<IdentityEmailDispatchOptions> options,
    IOptions<IdentityEmailQueueOptions<TDispatcher>> queue,
    ILogger<IdentityEmailWorker<TDispatcher>> logger) : BackgroundService
    where TDispatcher : class, IIdentityEmailDispatcher
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Hosted services can stop sequentially. Stop both queues as soon as shutdown begins.
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        // Each loop claims again as soon as its own dispatch finishes.
        await Task.WhenAll(Enumerable.Range(0, queue.Value.Concurrency).Select(_ => RunAsync(shutdown.Token)));
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<TDispatcher>();
                using var timeout = new CancellationTokenSource(options.Value.AttemptTimeout, clock);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
                using var budget = new IdentityEmailDispatchBudget(attempt.Token, options.Value, clock);
                stoppingToken.ThrowIfCancellationRequested();
                if (await dispatcher.DispatchNextAsync(budget))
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
