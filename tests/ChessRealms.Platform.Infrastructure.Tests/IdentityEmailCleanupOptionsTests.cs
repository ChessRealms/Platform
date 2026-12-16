using ChessRealms.Platform.Infrastructure.Identity;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class IdentityEmailCleanupOptionsTests
{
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
        using IHost host = CreateHost(key, value);
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(typeof(IdentityEmailCleanupOptions), exception.OptionsType);
    }

    private static IHost CreateHost(string? key = null, string? value = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration["ConnectionStrings:platform"] = "Host=localhost;Database=unused;Username=unused";
        if (key is not null)
        {
            builder.Configuration[$"Identity:EmailDelivery:Cleanup:{key}"] = value;
        }
        builder.AddInfrastructure();
        builder.Services.AddIdentityEmailWorkers();
        return builder.Build();
    }
}
