using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

using ChessRealms.Platform.Api.Realtime;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using OpenTelemetry;
using OpenTelemetry.Trace;

using Xunit;

namespace ChessRealms.Platform.Api.Tests;

// ASP.NET Core instrumentation listens to all HTTP servers in this process.
[CollectionDefinition(nameof(HttpTracingTests), DisableParallelization = true)]
[Collection(nameof(HttpTracingTests))]
public sealed class HttpTracingTests
{
    [Fact]
    public async Task ServiceDefaultsExcludeProbesAndRedactLiveGameCredentials()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = null;
        builder.Logging.ClearProviders();
        builder.AddServiceDefaults();
        ServerTraces traces = new();
        builder.Services.AddOpenTelemetry().WithTracing(tracing =>
            tracing.AddProcessor(new SimpleActivityExportProcessor(traces)));
        await using WebApplication app = builder.Build();
        app.MapDefaultEndpoints();
        app.MapGet(GameHub.Path, () => "ok");
        await app.StartAsync(cancellation);

        using HttpClient client = new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };
        await client.GetStringAsync("/health", cancellation);
        await client.GetStringAsync("/alive", cancellation);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-header");
        client.DefaultRequestHeaders.Add("Cookie", "session=synthetic-cookie");
        await client.GetStringAsync($"{GameHub.Path}?access_token=synthetic-query", cancellation);
        await app.StopAsync(cancellation);

        Activity request = Assert.Single(traces.Requests);
        Assert.Equal(GameHub.Path, request.GetTagItem("url.path"));
        // Header tags can contain arrays of values.
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(request.TagObjects), StringComparison.Ordinal);
    }

    private sealed class ServerTraces : BaseExporter<Activity>
    {
        public ConcurrentQueue<Activity> Requests { get; } = new();

        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (Activity activity in batch)
            {
                if (activity.Kind == ActivityKind.Server)
                {
                    Requests.Enqueue(activity);
                }
            }
            return ExportResult.Success;
        }
    }
}
