using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

using Npgsql;

using Xunit;

namespace ChessRealms.Platform.Identity.E2E.Tests;

[CollectionDefinition(nameof(LocalPostgresTestCollection), DisableParallelization = true)]
public sealed class LocalPostgresTestCollection;

[Collection(nameof(LocalPostgresTestCollection))]
public sealed class LocalPostgresTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualRunsUseAnAppScopedPostgres19Volume(bool mailpit)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using IDistributedApplicationTestingBuilder appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.ChessRealms_Platform_AppHost>(
                ["--environment=Development", $"--Mailpit:Enabled={mailpit}",
                    $"--Identity:EmailConfirmation:AutoConfirmOnRegistration={!mailpit}"], cancellation);

        var postgres = appHost.CreateResourceBuilder<PostgresServerResource>("postgres");
        var mount = Assert.Single(postgres.Resource.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(ContainerMountType.Volume, mount.Type);
        Assert.Equal(VolumeNameGenerator.Generate(postgres, "19-data"), mount.Source);
        Assert.Equal("/var/lib/postgresql", mount.Target);
        Assert.False(mount.IsReadOnly);
    }

    [Fact]
    public async Task EphemeralRunsMigrateAnEmptyDatabaseWithEitherEmailMode()
    {
        await VerifyEphemeralRunAsync(mailpit: false);
        await VerifyEphemeralRunAsync(mailpit: true);
    }

    [Fact]
    public async Task FailedMigrationsPreventApiStartup()
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken cancellation = timeout.Token;
        await using IDistributedApplicationTestingBuilder appHost = await CreateEphemeralAppHostAsync(false, cancellation);
        appHost.CreateResourceBuilder<IResourceWithEnvironment>("web").WithExplicitStart();

        // Exercise the worker's failure exit before it can apply any migrations.
        appHost.CreateResourceBuilder<IResourceWithEnvironment>("migrations")
            .WithEnvironment("Migration__Timeout", "00:00:00");

        await using DistributedApplication app = await appHost.BuildAsync(cancellation);
        Assert.Equal(1, await RunMigrationsAsync(app, cancellation));
        string apiState = await app.ResourceNotifications.WaitForResourceAsync("api",
            [KnownResourceStates.FailedToStart, KnownResourceStates.Running], cancellation);
        Assert.Equal(KnownResourceStates.FailedToStart, apiState);
    }

    private static Task<IDistributedApplicationTestingBuilder> CreateEphemeralAppHostAsync(bool mailpit,
        CancellationToken cancellation) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.ChessRealms_Platform_AppHost>(
            ["--environment=Development", "--Postgres:Ephemeral=true", $"--Mailpit:Enabled={mailpit}",
                $"--Identity:EmailConfirmation:AutoConfirmOnRegistration={!mailpit}"], cancellation);

    private static async Task<int?> RunMigrationsAsync(DistributedApplication app, CancellationToken cancellation)
    {
        await app.StartAsync(cancellation);
        ResourceEvent migrations = await app.ResourceNotifications.WaitForResourceAsync("migrations",
            update => update.Snapshot.ExitCode.HasValue || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart,
            cancellation);
        return migrations.Snapshot.ExitCode;
    }

    private static async Task VerifyEphemeralRunAsync(bool mailpit)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken cancellation = timeout.Token;
        await using IDistributedApplicationTestingBuilder appHost = await CreateEphemeralAppHostAsync(mailpit, cancellation);

        IResource postgres = appHost.Resources.Single(resource => resource.Name == "postgres");
        Assert.Empty(postgres.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(mailpit, appHost.Resources.Any(resource => resource.Name == "mailpit"));

        foreach (IResource resource in appHost.Resources.Where(resource => resource.Name is "api" or "web" or "mailpit"))
        {
            appHost.CreateResourceBuilder(resource).WithExplicitStart();
        }

        await using DistributedApplication app = await appHost.BuildAsync(cancellation);
        Assert.Equal(0, await RunMigrationsAsync(app, cancellation));

        string? connectionString = await app.GetConnectionStringAsync("platform", cancellation);
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync(cancellation);
        Assert.Equal(19, connection.PostgreSqlVersion.Major);
        await using NpgsqlCommand dataDirectory = new("SHOW data_directory", connection);
        Assert.Equal("/var/lib/postgresql/19/docker", await dataDirectory.ExecuteScalarAsync(cancellation));
        await using NpgsqlCommand status = new("""
            SELECT to_regclass('identity."AspNetUsers"') IS NOT NULL
               AND to_regclass('public.ephemeral_run_probe') IS NULL
            """, connection);
        Assert.Equal(true, await status.ExecuteScalarAsync(cancellation));
        await using NpgsqlCommand mark = new("CREATE TABLE ephemeral_run_probe (id integer)", connection);
        await mark.ExecuteNonQueryAsync(cancellation);
    }
}
