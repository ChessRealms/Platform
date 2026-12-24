using ChessRealms.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

bool mailpitEnabled = builder.Configuration.GetValue<bool>("Mailpit:Enabled");
bool ephemeralPostgres = builder.Configuration.GetValue<bool>("Postgres:Ephemeral");
bool development = builder.Environment.IsDevelopment();
string? e2eRunId = builder.Configuration["IdentityE2E:RunId"];
if (mailpitEnabled && !development)
{
    throw new InvalidOperationException("Mailpit:Enabled is allowed only in Development.");
}

if (ephemeralPostgres && !development)
{
    throw new InvalidOperationException("Postgres:Ephemeral is allowed only in Development.");
}

if (e2eRunId is not null && (!development || !mailpitEnabled || !Guid.TryParseExact(e2eRunId, "N", out _)))
{
    throw new InvalidOperationException("Identity E2E requires Development, Mailpit, and a valid run ID.");
}

var postgres = builder.AddPostgres("postgres")
    // The pinned reference already includes the registry.
    .WithImageRegistry(null)
    .WithImage(ContainerImages.PostgreSql);
string? e2eLabel = e2eRunId is null ? null : $"org.chessrealms.identity-e2e={e2eRunId}";
if (ephemeralPostgres || e2eLabel is not null)
{
    // The official image stores PGDATA under the major version's directory in this mount.
    postgres.WithContainerRuntimeArgs("--tmpfs", "/var/lib/postgresql");
}
else
{
    // Keep the AppHost path in the volume name and never reuse a previous major's cluster.
    postgres.WithDataVolume(VolumeNameGenerator.Generate(postgres, "19-data"));
}

if (e2eLabel is not null)
{
    // Browser tests connect through Docker's published port.
    postgres.WithContainerRuntimeArgs("--label", e2eLabel)
        .WithEndpoint("tcp", endpoint => endpoint.IsProxied = false);
}

IResourceBuilder<PostgresDatabaseResource> database = postgres.AddDatabase("platform");

var migrations = builder.AddDotnetProject(
        "migrations",
        "../../src/ChessRealms.Platform.MigrationWorker/ChessRealms.Platform.MigrationWorker.csproj")
    .WithReference(database)
    .WaitFor(database);

var api = builder.AddDotnetProject(
        "api",
        "../../src/ChessRealms.Platform.Api/ChessRealms.Platform.Api.csproj",
        options =>
        {
            if (development)
            {
                options.LaunchProfileName = "https";
            }
        })
    .WithReference(database)
    .WaitForCompletion(migrations)
    .WithHttpHealthCheck("/health");

var web = builder.AddJavaScriptApp("web", "../../src/cr-platform-web-app", "start")
    .WithReference(api)
    .WaitFor(api);

if (development)
{
    // Aspire manages the certificate files for the local Angular HTTPS endpoint.
#pragma warning disable ASPIRECERTIFICATES001
    web.WithHttpsEndpoint(env: "PORT")
        .WithHttpsDeveloperCertificate()
        .WithHttpsCertificateConfiguration(context =>
        {
            context.Arguments.Add("--");
            context.Arguments.Add("--ssl");
            context.Arguments.Add("--ssl-cert");
            context.Arguments.Add(context.CertificatePath);
            context.Arguments.Add("--ssl-key");
            context.Arguments.Add(context.KeyPath);
            return Task.CompletedTask;
        });
#pragma warning restore ASPIRECERTIFICATES001

    if (e2eLabel is not null)
    {
        web.WithNpm(install: false).WithHttpHealthCheck("/login", endpointName: "https");
    }

    if (mailpitEnabled)
    {
        if (builder.Configuration.GetValue<bool?>("Identity:EmailConfirmation:AutoConfirmOnRegistration") is true)
        {
            throw new InvalidOperationException("Mailpit requires Identity:EmailConfirmation:AutoConfirmOnRegistration=false.");
        }

        IResourceBuilder<ContainerResource> mailpit = builder.AddContainer("mailpit", ContainerImages.Mailpit)
            .WithHttpEndpoint(targetPort: 8025, name: "http", isProxied: false)
            .WithEndpoint(targetPort: 1025, scheme: "tcp", name: "smtp", isProxied: false)
            .WithHttpHealthCheck("/api/v1/messages")
            .WithEnvironment("MP_MAX_MESSAGES", "200")
            .WithEnvironment("MP_MAX_AGE", "24h")
            .WithEnvironment("MP_MAX_MESSAGE_SIZE", "1")
            .WithEnvironment("MP_DISABLE_VERSION_CHECK", "true")
            .WithEnvironment("MP_BLOCK_REMOTE_CSS_AND_FONTS", "true");
        if (e2eLabel is not null)
        {
            mailpit.WithContainerRuntimeArgs("--label", e2eLabel);
        }

        EndpointReference smtp = mailpit.GetEndpoint("smtp");
        api.WithReference(smtp)
            .WaitFor(mailpit)
            .WithEnvironment("Identity__EmailConfirmation__AutoConfirmOnRegistration", "false")
            .WithEnvironment("Identity__EmailConfirmation__Smtp__Host", smtp.Property(EndpointProperty.Host))
            .WithEnvironment("Identity__EmailConfirmation__Smtp__Port", smtp.Property(EndpointProperty.Port))
            .WithEnvironment("Identity__EmailConfirmation__Smtp__FromAddress", "no-reply@chessrealms.test")
            .WithEnvironment("Identity__EmailConfirmation__Smtp__Security", "None")
            .WithEnvironment("Identity__EmailConfirmation__ConfirmationUrl",
                $"{web.GetEndpoint("https").Property(EndpointProperty.Url)}/confirm-email")
            .WithEnvironment("Identity__PasswordReset__ResetUrl",
                $"{web.GetEndpoint("https").Property(EndpointProperty.Url)}/reset-password");
    }
    else
    {
        api.WithEnvironment("Identity__EmailConfirmation__AutoConfirmOnRegistration",
            builder.Configuration["Identity:EmailConfirmation:AutoConfirmOnRegistration"] ?? "true");
    }
}

if (!development)
{
    web.WithHttpEndpoint(targetPort: 4200);
}
web.WithExternalHttpEndpoints();

builder.Build().Run();
