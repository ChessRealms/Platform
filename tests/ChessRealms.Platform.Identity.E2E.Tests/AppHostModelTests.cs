using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

using Xunit;

namespace ChessRealms.Platform.Identity.E2E.Tests;

public sealed class AppHostModelTests
{
    [Theory]
    [InlineData("Development", "http", true)]
    [InlineData("Production", "http", false)]
    [InlineData("Production", "https", true)]
    [InlineData("Production", null, true)]
    public async Task ApiSelectsLaunchProfile(string environment, string? defaultProfile, bool expectsHttps)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string[] args = [$"--environment={environment}", "--Mailpit:Enabled=false", "--Postgres:Ephemeral=false"];
        if (defaultProfile is not null)
        {
            args = [.. args, $"--AppHost:DefaultLaunchProfileName={defaultProfile}"];
        }

        await using IDistributedApplicationTestingBuilder appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.ChessRealms_Platform_AppHost>(args, cancellation);

        Assert.Equal(defaultProfile, appHost.Configuration["AppHost:DefaultLaunchProfileName"]);
        IResourceBuilder<IResourceWithEnvironment> api = appHost.CreateResourceBuilder<IResourceWithEnvironment>("api");
        var endpoints = api.Resource.Annotations.OfType<EndpointAnnotation>();

        Assert.Contains(endpoints, endpoint => endpoint.UriScheme == "http");
        Assert.Equal(expectsHttps, endpoints.Any(endpoint => endpoint.UriScheme == "https"));
    }
}
