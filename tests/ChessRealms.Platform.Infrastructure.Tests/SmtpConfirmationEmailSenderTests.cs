using System.Net;
using System.Net.Sockets;
using System.Text;

using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

using Microsoft.Extensions.Options;

using Xunit;

namespace ChessRealms.Platform.Infrastructure.Tests;

public sealed class SmtpConfirmationEmailSenderTests
{
    [Theory]
    [InlineData("250 accepted", EmailAcceptance.Accepted, false, null)]
    [InlineData("451 try later", EmailAcceptance.NotAccepted, false, EmailSendFailure.TemporaryRejection)]
    [InlineData("550 refused", EmailAcceptance.NotAccepted, false, EmailSendFailure.PermanentRejection)]
    [InlineData(null, EmailAcceptance.Unknown, true, EmailSendFailure.TransportInterrupted)]
    public async Task DisconnectAfterBodyPreservesOnlyTheFinalReply(string? reply, EmailAcceptance acceptance,
        bool canRecover, EmailSendFailure? failure)
    {
        EmailSendResult result = await ExchangeAsync(async server =>
        {
            await server.ReadMessageAsync();
            if (reply is not null)
            {
                await server.ReplyAsync(reply);
            }
        }, TestContext.Current.CancellationToken);

        Assert.Equal(acceptance, result.Acceptance);
        Assert.Equal(failure, result.Failure);
        Assert.Equal(canRecover, result.CanRecover);
    }

    [Theory]
    [InlineData(null, EmailSendFailure.TransportInterrupted, true)]
    [InlineData("450 unavailable", EmailSendFailure.TemporaryRejection, false)]
    [InlineData("550 rejected", EmailSendFailure.PermanentRejection, false)]
    public async Task FailureBeforeBodyIsKnownNonAcceptance(string? reply, EmailSendFailure failure, bool canRecover)
    {
        EmailSendResult result = await ExchangeAsync(async server =>
        {
            await server.ReadEnvelopeAsync();
            if (reply is not null)
            {
                await server.ReplyAsync(reply);
            }
        }, TestContext.Current.CancellationToken);

        Assert.Equal(EmailAcceptance.NotAccepted, result.Acceptance);
        Assert.Equal(failure, result.Failure);
        Assert.Equal(canRecover, result.CanRecover);
    }

    [Theory]
    [InlineData("535 invalid credentials", EmailSendFailure.AuthenticationFailed)]
    [InlineData("454 authentication unavailable", EmailSendFailure.TemporaryRejection)]
    public async Task AuthenticationRefusalStopsBeforeSubmission(string reply, EmailSendFailure failure)
    {
        EmailSendResult result = await ExchangeAsync(async server =>
        {
            await server.ReplyAsync("250-localhost\r\n250 AUTH PLAIN");
            await server.ExpectAsync("AUTH PLAIN");
            await server.ReplyAsync(reply);
        }, TestContext.Current.CancellationToken, authenticate: true);

        Assert.Equal(EmailAcceptance.NotAccepted, result.Acceptance);
        Assert.Equal(failure, result.Failure);
        Assert.False(result.CanRecover);
    }

    [Fact]
    public async Task ConnectionLostDuringStartTlsIsBeforeSubmission()
    {
        EmailSendResult result = await ExchangeAsync(async server =>
        {
            await server.ReplyAsync("250-localhost\r\n250 STARTTLS");
            await server.ExpectAsync("STARTTLS");
            await server.ReplyAsync("220 ready");
        }, TestContext.Current.CancellationToken, security: SmtpTransportSecurity.StartTls);

        Assert.Equal(EmailAcceptance.NotAccepted, result.Acceptance);
        Assert.Equal(EmailSendFailure.TransportInterrupted, result.Failure);
        Assert.True(result.CanRecover);
    }

    [Fact]
    public async Task InvalidRecipientDoesNotOpenAConnection()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        var sender = CreateSender(listener, false, SmtpTransportSecurity.None);
        EmailSendResult result = await sender.SendAsync(new(Guid.NewGuid(), "invalid", "https://example.test"),
            deadline.Token);

        Assert.False(listener.Pending());
        Assert.Equal(EmailAcceptance.NotAccepted, result.Acceptance);
        Assert.Equal(EmailSendFailure.InvalidAddress, result.Failure);
        Assert.False(result.CanRecover);
    }

    [Theory]
    [InlineData(false, EmailAcceptance.NotAccepted)]
    [InlineData(true, EmailAcceptance.Unknown)]
    public async Task CallerCancellationPropagatesWithSubmissionEvidence(bool submitted, EmailAcceptance expected)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<EmailSendCanceledException>(() => ExchangeAsync(async server =>
        {
            if (submitted)
            {
                await server.ReadMessageAsync();
            }
            else
            {
                await server.ReadEnvelopeAsync();
            }
            cancellation.Cancel();
        }, cancellation.Token));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(expected, error.Result.Acceptance);
        Assert.True(error.Result.CanRecover);
    }

    private static SmtpConfirmationEmailSender CreateSender(TcpListener listener, bool authenticate,
        SmtpTransportSecurity security) =>
        new(Options.Create(new SmtpEmailOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Security = security,
            FromAddress = "sender@example.test",
            Username = authenticate ? "synthetic" : null,
            Password = authenticate ? "synthetic" : null
        }));

    // A single loopback connection with a controlled disconnect at the end of the script.
    private static async Task<EmailSendResult> ExchangeAsync(Func<Session, Task> script, CancellationToken cancellationToken,
        bool authenticate = false, SmtpTransportSecurity security = SmtpTransportSecurity.None)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var send = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        var sender = CreateSender(listener, authenticate, security);
        Task<EmailSendResult> sending = sender.SendAsync(
            new(Guid.NewGuid(), "recipient@example.test", "https://example.test/confirm"), send.Token);

        using (TcpClient client = await listener.AcceptTcpClientAsync(deadline.Token))
        {
            NetworkStream stream = client.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII);
            using StreamWriter writer = new(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
            Session server = new(reader, writer, deadline.Token);
            await server.ReplyAsync("220 localhost");
            await server.ExpectAsync("EHLO ");
            await script(server);
        }

        EmailSendResult result = await sending.WaitAsync(deadline.Token);
        Assert.False(listener.Pending());
        return result;
    }

    private sealed class Session(StreamReader reader, StreamWriter writer, CancellationToken cancellationToken)
    {
        public Task ReplyAsync(string text) => writer.WriteLineAsync(text.AsMemory(), cancellationToken);

        public async Task ExpectAsync(string command)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            Assert.True(line?.StartsWith(command, StringComparison.Ordinal) == true, $"Expected {command}");
        }

        public async Task ReadEnvelopeAsync()
        {
            await ReplyAsync("250 localhost");
            await ExpectAsync("MAIL FROM:");
            await ReplyAsync("250 sender accepted");
            await ExpectAsync("RCPT TO:");
        }

        public async Task ReadMessageAsync()
        {
            await ReadEnvelopeAsync();
            await ReplyAsync("250 recipient accepted");
            await ExpectAsync("DATA");
            await ReplyAsync("354 send message");
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (line == ".")
                {
                    return;
                }
            }
            Assert.Fail("Connection closed before the SMTP message terminator.");
        }
    }
}
