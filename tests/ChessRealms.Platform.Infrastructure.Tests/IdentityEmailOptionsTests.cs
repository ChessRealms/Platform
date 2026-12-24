using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class IdentityEmailOptionsTests
{
    [Fact]
    public async Task DispatchSettingsHaveIndependentDefaultsAndSupportOverrides()
    {
        using IHost defaults = CreateHost();
        var options = defaults.Services.GetRequiredService<IOptions<IdentityEmailDispatchOptions>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(30), options.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), options.FinalizeTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), options.LeaseDuration);
        Assert.Equal(1, options.MaxRecoveries);
        Assert.Equal(TimeSpan.FromSeconds(2), options.PollDelay);
        Assert.Equal(2, Concurrency<ConfirmationEmailDispatcher>(defaults));
        Assert.Equal(1, Concurrency<PasswordResetEmailDispatcher>(defaults));

        using IHost configured = CreateHost(("AttemptTimeout", "00:00:07"), ("FinalizeTimeout", "00:00:03"),
            ("LeaseDuration", "00:00:10.0000001"), ("MaxRecoveries", "0"), ("PollDelay", "00:00:04"),
            ("Confirmation:Concurrency", "1"), ("PasswordReset:Concurrency", "3"));
        await configured.Services.GetRequiredService<IAsyncStartupValidator>()
            .ValidateAsync(TestContext.Current.CancellationToken);
        var dispatch = configured.Services.GetRequiredService<IOptions<IdentityEmailDispatchOptions>>().Value;
        var cleanup = configured.Services.GetRequiredService<IOptions<IdentityEmailCleanupOptions>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(7), dispatch.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), dispatch.FinalizeTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10) + TimeSpan.FromTicks(1), dispatch.LeaseDuration);
        Assert.Equal(0, dispatch.MaxRecoveries);
        Assert.Equal(TimeSpan.FromSeconds(4), dispatch.PollDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), cleanup.BatchTimeout);
        Assert.Equal(1, Concurrency<ConfirmationEmailDispatcher>(configured));
        Assert.Equal(3, Concurrency<PasswordResetEmailDispatcher>(configured));

        static int Concurrency<T>(IHost host) where T : class, IIdentityEmailDispatcher =>
            host.Services.GetRequiredService<IOptions<IdentityEmailQueueOptions<T>>>().Value.Concurrency;
    }

    [Theory]
    [InlineData("Confirmation:Concurrency", "0")]
    [InlineData("Confirmation:Concurrency", "65")]
    [InlineData("PasswordReset:Concurrency", "-1")]
    [InlineData("PasswordReset:Concurrency", "2147483647")]
    public async Task InvalidConcurrencyFailsAtStartup(string key, string value)
    {
        using IHost host = CreateHost((key, value));
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains(exception.Failures, failure => failure.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public void EmailWorkersRequireOptInAndRegisterOneHostedServicePerQueue()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration["ConnectionStrings:platform"] = "Host=localhost;Database=unused;Username=unused";
        builder.AddInfrastructure();
        Assert.DoesNotContain(builder.Services, service =>
            service.ImplementationType == typeof(IdentityEmailWorker<ConfirmationEmailDispatcher>)
            || service.ImplementationType == typeof(IdentityEmailWorker<PasswordResetEmailDispatcher>));

        builder.Services.AddIdentityEmailWorkers();
        using IHost host = builder.Build();
        var services = host.Services.GetServices<IHostedService>().ToArray();
        Assert.Single(services.OfType<IdentityEmailWorker<ConfirmationEmailDispatcher>>());
        Assert.Single(services.OfType<IdentityEmailWorker<PasswordResetEmailDispatcher>>());
    }

    [Theory]
    [InlineData("AttemptTimeout", "00:00:00")]
    [InlineData("AttemptTimeout", "-00:00:01")]
    [InlineData("AttemptTimeout", "50.00:00:00")]
    [InlineData("AttemptTimeout", "10675199.02:48:05.4775807")]
    [InlineData("FinalizeTimeout", "00:00:00")]
    [InlineData("FinalizeTimeout", "-00:00:01")]
    [InlineData("FinalizeTimeout", "00:00:00.0001")]
    [InlineData("FinalizeTimeout", "50.00:00:00")]
    [InlineData("LeaseDuration", "00:00:00")]
    [InlineData("LeaseDuration", "00:00:34.9999999")]
    [InlineData("LeaseDuration", "00:00:35")]
    [InlineData("LeaseDuration", "50.00:00:00")]
    [InlineData("MaxRecoveries", "-1")]
    [InlineData("PollDelay", "00:00:00")]
    [InlineData("PollDelay", "00:00:00.0001")]
    [InlineData("PollDelay", "50.00:00:00")]
    public async Task InvalidDispatchSettingsFailAtStartup(string key, string value)
    {
        using IHost host = CreateHost((key, value));
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(typeof(IdentityEmailDispatchOptions), exception.OptionsType);
        Assert.Contains(exception.Failures, failure => failure.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultCleanupSettingsUseSmallBatchesEveryFifteenMinutes()
    {
        using IHost host = CreateHost();
        var options = host.Services.GetRequiredService<IOptions<IdentityEmailCleanupOptions>>().Value;
        Assert.Equal(TimeSpan.FromMinutes(15), options.Interval);
        Assert.Equal(250, options.BatchSize);
        Assert.Equal(TimeSpan.FromSeconds(30), options.BatchTimeout);
    }

    [Theory]
    [InlineData("Interval", "00:00:00")]
    [InlineData("Interval", "00:00:00.0001")]
    [InlineData("Interval", "50.00:00:00")]
    [InlineData("BatchTimeout", "00:00:00")]
    [InlineData("BatchTimeout", "-00:00:01")]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchSize", "-1")]
    public async Task InvalidCleanupSettingsFailAtStartup(string key, string value)
    {
        using IHost host = CreateHost(($"Cleanup:{key}", value));
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(typeof(IdentityEmailCleanupOptions), exception.OptionsType);
    }

    private static IHost CreateHost(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration["ConnectionStrings:platform"] = "Host=localhost;Database=unused;Username=unused";
        foreach ((string key, string value) in settings)
        {
            builder.Configuration[$"Identity:EmailDelivery:{key}"] = value;
        }
        builder.AddInfrastructure();
        builder.Services.AddIdentityEmailWorkers();
        return builder.Build();
    }
}
