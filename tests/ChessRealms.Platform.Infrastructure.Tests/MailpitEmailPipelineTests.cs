using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using ChessRealms.Platform.Application.Identity;
using ChessRealms.Platform.Infrastructure.Identity;
using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;
using ChessRealms.Platform.Infrastructure.Identity.Jwt;
using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;
using ChessRealms.Platform.Infrastructure.Identity.Persistence;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Testcontainers.PostgreSql;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class MailpitEmailPipelineTests : IAsyncLifetime
{
    private const string Password = "Strong-password9!";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(ContainerImages.PostgreSql).Build();
    private readonly IContainer _mailpit = new ContainerBuilder(ContainerImages.Mailpit)
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
            request.ForPort(8025).ForPath("/api/v1/messages")))
        .Build();
    private readonly HttpClient _mailpitApi = new();
    private readonly TestKeyRing _keys = new();
    private IHost _host = null!;
    private CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(Cancellation), _mailpit.StartAsync(Cancellation));
        _mailpitApi.BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(8025)}");
    }

    private async Task InitializeHostAsync(bool leased)
    {
        _host = CreateHost(leased);
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.MigrateAsync(Cancellation);
    }

    private IHost CreateHost(bool leased)
    {
        using RSA rsa = RSA.Create(2048);
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "Testing"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:platform"] = _postgres.GetConnectionString(),
            ["Identity:Jwt:SigningKeyId"] = "test-key",
            ["Identity:Jwt:PrivateKeyPem"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["Identity:EmailConfirmation:ConfirmationUrl"] = "https://localhost:7011/api/identity/confirm-email",
            ["Identity:EmailConfirmation:ResendCooldown"] = "00:00:01",
            ["Identity:EmailConfirmation:UseDeliveryLeases"] = leased.ToString(),
            ["Identity:PasswordReset:ResetUrl"] = "https://localhost:7011/reset-password",
            ["Identity:PasswordReset:UseDeliveryLeases"] = leased.ToString(),
            ["Identity:EmailConfirmation:Smtp:Host"] = _mailpit.Hostname,
            ["Identity:EmailConfirmation:Smtp:Port"] = _mailpit.GetMappedPublicPort(1025).ToString(),
            ["Identity:EmailConfirmation:Smtp:FromAddress"] = "no-reply@chessrealms.test",
            ["Identity:EmailConfirmation:Smtp:Security"] = "None"
        });
        builder.AddInfrastructure();
        builder.Services.Configure<KeyManagementOptions>(options => options.XmlRepository = _keys);
        builder.Services.AddIdentityLogin(builder.Configuration);
        builder.Services.AddIdentityEmailWorkers();
        return builder.Build();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        _mailpitApi.Dispose();
        await _mailpit.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegistrationResendConfirmationAndSmtpFailureUseRealTransport(bool leased)
    {
        await InitializeHostAsync(leased);
        await _host.StartAsync(Cancellation);
        string recipient = $"player-{Guid.NewGuid():N}@example.test";
        RegistrationResult registration = await RegisterAsync(recipient);
        Assert.Empty(registration.Errors);
        Assert.NotNull(registration.UserId);
        string sessionToken = Assert.IsType<ConfirmationMetadata>(registration.EmailConfirmation).SessionToken!;

        Assert.Equal("Sent", await WaitForDeliveryStatusAsync(sessionToken, "Sent"));
        JsonElement[] initialMessages = await WaitForMessagesAsync(recipient, 1);
        JsonElement first = initialMessages[0];
        Uri confirmationLink = await GetConfirmationLinkAsync(first);
        Assert.Equal(Uri.UriSchemeHttps, confirmationLink.Scheme);
        Assert.Equal("/api/identity/confirm-email", confirmationLink.AbsolutePath);

        ConfirmationSessionResult resend;
        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            do
            {
                resend = await ResendAsync(sessionToken);
                if (resend.Code == "Queued")
                {
                    break;
                }
                Assert.Equal("RateLimited", resend.Code);
                await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
            } while (true);
        }
        Assert.Equal("Queued", resend.Code);
        JsonElement[] messages = await WaitForMessagesAsync(recipient, initialMessages.Length + 1);
        Assert.Contains(messages, message => initialMessages.All(initial =>
            initial.GetProperty("ID").GetString() != message.GetProperty("ID").GetString()));
        Assert.Equal("Sent", await WaitForDeliveryStatusAsync(sessionToken, "Sent"));

        string token = QueryHelpers.ParseQuery(confirmationLink.Query)["token"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IEmailConfirmationService confirmation = scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
            Assert.Equal("EmailConfirmed", await confirmation.ConfirmAsync(registration.UserId.Value, token, Cancellation));
        }
        Assert.Equal("Success", (await LoginAsync(recipient)).Code);

        await _mailpit.StopAsync(Cancellation);
        string failedRecipient = $"offline-{Guid.NewGuid():N}@example.test";
        RegistrationResult offlineRegistration = await RegisterAsync(failedRecipient);
        Assert.Empty(offlineRegistration.Errors);
        Assert.Equal("Failed", await WaitForDeliveryStatusAsync(offlineRegistration.EmailConfirmation!.SessionToken!, "Failed"));
        ConfirmationSessionResult failure = await StatusAsync(offlineRegistration.EmailConfirmation.SessionToken!);
        Assert.Equal("ProviderFailure", failure.EmailConfirmation!.FailureCode);
        await using var check = _host.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var offline = await db.EmailConfirmationDeliveries.SingleAsync(d => d.UserId == offlineRegistration.UserId, Cancellation);
        Assert.Equal(leased ? 2 : 0, offline.AttemptCount);
        Assert.Equal(leased, offline.ProcessedAt.HasValue);
    }

    [Fact]
    public async Task FirstAcceptedLinkSurvivesLostFinishRestartAndSessionExpiry()
    {
        // Drive one dispatch at a time so no background consumer can race the simulated crash.
        await InitializeHostAsync(leased: true);
        string email = $"restart-{Guid.NewGuid():N}@example.test";
        RegistrationResult registration = await RegisterAsync(email);
        string session = registration.EmailConfirmation!.SessionToken!;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION identity.lose_finish() RETURNS trigger LANGUAGE plpgsql AS
                'BEGIN RETURN NULL; END';
                CREATE TRIGGER lose_finish BEFORE UPDATE ON identity."EmailConfirmationDeliveryAttempts"
                    FOR EACH ROW EXECUTE FUNCTION identity.lose_finish()
                """, Cancellation);
            var dispatcher = scope.ServiceProvider.GetRequiredService<ConfirmationEmailDispatcher>();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => dispatcher.DispatchNextAsync(Cancellation));
            Assert.Equal("Processing", await db.EmailConfirmationDeliveries.Select(d => d.Status).SingleAsync(Cancellation));
            Assert.Null(await db.EmailConfirmationDeliveryAttempts.Select(a => a.FinishedAt).SingleAsync(Cancellation));
        }
        Uri first = await GetConfirmationLinkAsync(Assert.Single(await WaitForMessagesAsync(email, 1)));
        _host.Dispose();
        _host = CreateHost(leased: true);
        await using var restarted = _host.Services.CreateAsyncScope();
        var database = restarted.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await database.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER lose_finish ON identity."EmailConfirmationDeliveryAttempts";
            UPDATE identity."EmailConfirmationSessions" SET "ExpiresAt" = clock_timestamp();
            UPDATE identity."EmailConfirmationDeliveries" SET "LeaseUntil" = clock_timestamp();
            """, Cancellation);
        Assert.Equal("InvalidSession", (await StatusAsync(session)).Code);
        Assert.Equal(TimeSpan.FromHours(24), restarted.ServiceProvider
            .GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan);
        var queue = new ConfirmationEmailQueue(database);
        using var budget = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
        var recovery = Assert.IsType<ConfirmationClaim>((await queue.ClaimAsync(budget)).Claim);
        Assert.Equal(2, recovery.AttemptNumber);
        string token = QueryHelpers.ParseQuery(first.Query)["token"].ToString();
        var service = restarted.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
        Assert.Equal("EmailConfirmed", await service.ConfirmAsync(registration.UserId!.Value, token, Cancellation));
        Assert.False(await queue.CanSendAsync(recovery, budget.FinalizeTimeout, Cancellation));
        Assert.True(await queue.FinishAsync(recovery, null, budget));
        Assert.False((await queue.ClaimAsync(budget)).Handled);
        var delivery = await database.EmailConfirmationDeliveries.SingleAsync(Cancellation);
        var attempts = await database.EmailConfirmationDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation);
        DeliveryAssertions.Closed(delivery, attempts, 2);
        Assert.Equal("Uncertain", delivery.Status);
        Assert.Equal(EmailAcceptance.Unknown, attempts[0].Outcome);
        Assert.Equal(EmailDeliveryReason.LeaseExpired, attempts[0].Reason);
        Assert.Equal(EmailAcceptance.NotAccepted, attempts[1].Outcome);
        Assert.Equal(EmailDeliveryReason.AlreadyConfirmed, attempts[1].Reason);
        Assert.Single(await WaitForMessagesAsync(email, 1));
    }

    private sealed class TestKeyRing : IXmlRepository
    {
        private readonly System.Collections.Concurrent.ConcurrentBag<XElement> _elements = [];
        public IReadOnlyCollection<XElement> GetAllElements() => _elements.ToArray();
        public void StoreElement(XElement element, string friendlyName) => _elements.Add(new XElement(element));
    }

    private async Task<RegistrationResult> RegisterAsync(string email)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRegistrationService>()
            .RegisterAsync(new(email, $"user{Guid.NewGuid():N}", Password), Cancellation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordResetUsesMailpitAndRevokesAllSessionsExactlyOnce(bool leased)
    {
        await InitializeHostAsync(leased);
        await _host.StartAsync(Cancellation);
        const string newPassword = "Replacement-password8!";
        string email = $"reset-{Guid.NewGuid():N}@example.test";
        RegistrationResult registration = await RegisterAsync(email);
        Guid userId = Assert.IsType<Guid>(registration.UserId);
        await RequestResetAsync(email);
        await RequestResetAsync("unknown@example.test");
        Assert.Equal(0, await CountResetDeliveriesAsync());

        Uri confirmation = await GetConfirmationLinkAsync(Assert.Single(await WaitForMessagesAsync(email, 1)));
        string confirmationToken = QueryHelpers.ParseQuery(confirmation.Query)["token"].ToString();
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IEmailConfirmationService service = scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>();
            Assert.Equal("EmailConfirmed", await service.ConfirmAsync(userId, confirmationToken, Cancellation));
        }
        Assert.Equal("InvalidResetToken", (await CompleteResetAsync(new(userId, confirmationToken, newPassword))).Code);

        LoginResult firstSession = await LoginAsync(email);
        LoginResult secondSession = await LoginAsync(email);
        Assert.Equal("Success", firstSession.Code);
        Assert.Equal("Success", secondSession.Code);
        await Task.WhenAll(RequestResetAsync(email), RequestResetAsync(email.ToUpperInvariant()));
        Assert.Equal(1, await CountResetDeliveriesAsync());
        JsonElement message = Assert.Single(await WaitForMessagesAsync(email, 2), summary =>
            summary.GetProperty("Subject").GetString() == "Reset your ChessRealms password");
        Uri resetLink = await GetLinkAsync(message);
        Assert.Equal("/reset-password", resetLink.AbsolutePath);
        Assert.Empty(resetLink.Query);
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> linkParameters =
            QueryHelpers.ParseQuery(resetLink.Fragment[1..]);
        Assert.Equal(userId, Guid.Parse(linkParameters["userId"].ToString()));
        ResetPasswordRequest request = new(userId, linkParameters["token"].ToString(), newPassword);

        Assert.Equal("InvalidPassword", (await CompleteResetAsync(request with { NewPassword = "weak" })).Code);
        PasswordResetResult[] attempts = await Task.WhenAll(CompleteResetAsync(request), CompleteResetAsync(request));
        Assert.Single(attempts, result => result.Code == "PasswordReset");
        Assert.Single(attempts, result => result.Code == "InvalidResetToken");
        Assert.Equal("InvalidCredentials", (await LoginAsync(email)).Code);
        Assert.Equal("Success", (await LoginAsync(email, newPassword)).Code);

        await using AsyncServiceScope verification = _host.Services.CreateAsyncScope();
        var database = verification.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(2, await database.LoginSessions.CountAsync(
            session => session.UserId == userId && session.RevocationReason == "PasswordReset", Cancellation));
        var refresh = verification.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        Assert.Equal("InvalidRefreshToken", (await refresh.RefreshAsync(new(firstSession.RefreshToken!), Cancellation)).Code);
        Assert.Equal("InvalidRefreshToken", (await refresh.RefreshAsync(new(secondSession.RefreshToken!), Cancellation)).Code);
    }

    [Fact]
    public async Task FirstResetLinkSurvivesLostFinishAndRestartAndStopsRecovery()
    {
        // Drive the dispatcher directly to stop between Mailpit acceptance and finalization.
        await InitializeHostAsync(leased: true);
        string email = $"restart-{Guid.NewGuid():N}@example.test";
        Guid userId = (await RegisterAsync(email)).UserId!.Value;
        LoginResult login;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.EmailConfirmed, true), Cancellation);
            login = await LoginAsync(email);
            Assert.Equal("Success", login.Code);
            await RequestResetAsync(email);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION identity.lose_finish() RETURNS trigger LANGUAGE plpgsql AS
                'BEGIN RETURN NULL; END';
                CREATE TRIGGER lose_finish BEFORE UPDATE ON identity."PasswordResetEmailDeliveryAttempts"
                    FOR EACH ROW EXECUTE FUNCTION identity.lose_finish()
                """, Cancellation);
            var dispatcher = scope.ServiceProvider.GetRequiredService<PasswordResetEmailDispatcher>();
            using var budget = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => dispatcher.DispatchNextAsync(budget));
            Assert.Equal("Processing", await db.PasswordResetEmailDeliveries.Select(d => d.Status).SingleAsync(Cancellation));
            Assert.Null(await db.PasswordResetEmailDeliveryAttempts.Select(a => a.FinishedAt).SingleAsync(Cancellation));
        }
        Uri first = await GetLinkAsync(Assert.Single(await WaitForMessagesAsync(email, 1)));
        string token = QueryHelpers.ParseQuery(first.Fragment[1..])["token"].ToString();
        ResetPasswordRequest request = new(userId, token, "Replacement-password8!");
        _host.Dispose();
        _host = CreateHost(leased: true);
        await using var restarted = _host.Services.CreateAsyncScope();
        var services = restarted.ServiceProvider;
        var database = services.GetRequiredService<IdentityDbContext>();
        await database.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER lose_finish ON identity."PasswordResetEmailDeliveryAttempts";
            UPDATE identity."PasswordResetEmailDeliveries" SET "LeaseUntil" = clock_timestamp();
            """, Cancellation);
        var queue = new PasswordResetEmailQueue(database, services.GetRequiredService<IOptions<PasswordResetOptions>>().Value);
        using var recovery = new IdentityEmailDispatchBudget(Cancellation, new(), TimeProvider.System);
        var claim = Assert.IsType<PasswordResetClaim>((await queue.ClaimAsync(recovery)).Claim);
        Assert.Equal(2, claim.AttemptNumber);
        var user = await database.Users.AsNoTracking().SingleAsync(Cancellation);
        var users = services.GetRequiredService<UserManager<PlatformUser>>();
        string second = await users.GeneratePasswordResetTokenAsync(user);
        string encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(second));
        Assert.False(token == encoded);
        Assert.True(await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider,
            UserManager<PlatformUser>.ResetPasswordTokenPurpose, second));
        Assert.True(await queue.CanSendAsync(claim, user, recovery.FinalizeTimeout, Cancellation));
        Assert.Equal("PasswordReset", (await CompleteResetAsync(request)).Code);
        Assert.Equal("InvalidResetToken", (await CompleteResetAsync(request with { Token = encoded })).Code);
        Assert.Equal("InvalidResetToken", (await CompleteResetAsync(request)).Code);
        var refresh = services.GetRequiredService<IRefreshTokenService>();
        Assert.Equal("InvalidRefreshToken", (await refresh.RefreshAsync(new(login.RefreshToken!), Cancellation)).Code);

        Assert.False(await queue.CanSendAsync(claim, user, recovery.FinalizeTimeout, Cancellation));
        Assert.True(await queue.FinishAsync(claim, null, recovery));
        Assert.False((await queue.ClaimAsync(recovery)).Handled);
        var delivery = await database.PasswordResetEmailDeliveries.SingleAsync(Cancellation);
        var attempts = await database.PasswordResetEmailDeliveryAttempts.OrderBy(a => a.AttemptNumber).ToArrayAsync(Cancellation);
        DeliveryAssertions.Closed(delivery, attempts, 2);
        Assert.Equal("Uncertain", delivery.Status);
        Assert.Equal(EmailDeliveryReason.LeaseExpired, attempts[0].Reason);
        Assert.Equal(EmailDeliveryReason.Ineligible, attempts[1].Reason);
        Assert.Single(await WaitForMessagesAsync(email, 1));
    }

    private async Task RequestResetAsync(string email)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPasswordResetService>().RequestAsync(email, Cancellation);
    }

    private async Task<int> CountResetDeliveriesAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>()
            .PasswordResetEmailDeliveries.CountAsync(Cancellation);
    }

    private async Task<PasswordResetResult> CompleteResetAsync(ResetPasswordRequest request)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPasswordResetService>().ResetAsync(request, Cancellation);
    }

    private async Task<LoginResult> LoginAsync(string email, string password = Password)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ILoginService>()
            .LoginAsync(new(email, password), Cancellation);
    }

    private async Task<ConfirmationSessionResult> ResendAsync(string token)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>()
            .ResendAsync(token, Cancellation);
    }

    private async Task<ConfirmationSessionResult> StatusAsync(string token)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEmailConfirmationService>()
            .GetStatusAsync(token, Cancellation);
    }

    private async Task<string> WaitForDeliveryStatusAsync(string token, string expected)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (!timeout.IsCancellationRequested)
        {
            string? status = (await StatusAsync(token)).EmailConfirmation?.DeliveryStatus;
            if (status == expected)
            {
                return status;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
        throw new TimeoutException("Email delivery did not reach the expected status.");
    }

    private async Task<JsonElement[]> WaitForMessagesAsync(string recipient, int count)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (!timeout.IsCancellationRequested)
        {
            using HttpResponseMessage response = await _mailpitApi.GetAsync("/api/v1/messages", timeout.Token);
            response.EnsureSuccessStatusCode();
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            JsonElement[] messages = document.RootElement.GetProperty("messages").EnumerateArray()
                .Where(message => message.GetProperty("To").EnumerateArray().Any(address =>
                    address.GetProperty("Address").GetString() == recipient))
                .Select(message => message.Clone()).ToArray();
            if (messages.Length >= count)
            {
                return messages;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
        throw new TimeoutException("Mailpit did not receive the expected message.");
    }

    private Task<Uri> GetConfirmationLinkAsync(JsonElement summary)
    {
        Assert.Equal("Confirm your ChessRealms email", summary.GetProperty("Subject").GetString());
        return GetLinkAsync(summary);
    }

    private async Task<Uri> GetLinkAsync(JsonElement summary)
    {
        string id = summary.GetProperty("ID").GetString()!;
        using HttpResponseMessage response = await _mailpitApi.GetAsync($"/api/v1/message/{Uri.EscapeDataString(id)}", Cancellation);
        response.EnsureSuccessStatusCode();
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        string body = document.RootElement.GetProperty("Text").GetString()!;
        Match link = Regex.Match(body, @"https://\S+");
        Assert.True(link.Success);
        return new Uri(link.Value);
    }
}
