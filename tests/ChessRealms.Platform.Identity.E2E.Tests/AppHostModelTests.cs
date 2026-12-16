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
    public async Task ApiSelectsLaunchProfile(string environment, string defaultProfile, bool expectsHttps)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using IDistributedApplicationTestingBuilder appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.ChessRealms_Platform_AppHost>(
                [$"--environment={environment}", $"--AppHost:DefaultLaunchProfileName={defaultProfile}",
                    "--Mailpit:Enabled=false", "--Postgres:Ephemeral=false"], cancellation);

        IResourceBuilder<IResourceWithEnvironment> api = appHost.CreateResourceBuilder<IResourceWithEnvironment>("api");
        var endpoints = api.Resource.Annotations.OfType<EndpointAnnotation>();

        Assert.Contains(endpoints, endpoint => endpoint.UriScheme == "http");
        Assert.Equal(expectsHttps, endpoints.Any(endpoint => endpoint.UriScheme == "https"));
    }
}
