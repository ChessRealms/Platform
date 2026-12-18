using System.Net.Sockets;

using ChessRealms.Platform.Infrastructure.Identity.PasswordReset;

using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

using Microsoft.Extensions.Options;

using MimeKit;

namespace ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

public sealed class SmtpConfirmationEmailSender(IOptions<SmtpEmailOptions> options)
    : IConfirmationEmailSender, IPasswordResetEmailSender
{
    public Task<EmailSendResult> SendAsync(ConfirmationEmail email, CancellationToken cancellationToken) =>
        SendAsync(email.Recipient, "Confirm your ChessRealms email",
            $"Confirm your email address by opening this link:\n{email.ConfirmationLink}\n\nIf you did not create a ChessRealms account, ignore this message.",
            cancellationToken);

    Task<EmailSendResult> IPasswordResetEmailSender.SendPasswordResetAsync(string recipient, string link,
        CancellationToken cancellationToken) =>
        SendAsync(recipient, "Reset your ChessRealms password",
            $"Choose a new password by opening this link within 30 minutes:\n{link}\n\nIf you did not request a password reset, ignore this message.",
            cancellationToken);

    private async Task<EmailSendResult> SendAsync(string recipient, string subject, string body,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new EmailSendCanceledException(
                EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted), cancellationToken);
        }
        SmtpEmailOptions settings = options.Value;
        if (!MailboxAddress.TryParse(recipient, out MailboxAddress? address) || string.IsNullOrEmpty(address.Domain))
        {
            return EmailSendResult.NotAccepted(EmailSendFailure.InvalidAddress);
        }

        using MimeMessage message = new();
        message.From.Add(new MailboxAddress("ChessRealms", settings.FromAddress));
        message.To.Add(address);
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        SecureSocketOptions security = settings.Security switch
        {
            SmtpTransportSecurity.None => SecureSocketOptions.None,
            SmtpTransportSecurity.StartTls => SecureSocketOptions.StartTls,
            SmtpTransportSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
            _ => throw new InvalidOperationException("SMTP security mode is invalid.")
        };
        var request = new Submission(message);
        try
        {
            using SmtpClient client = new();
            await client.ConnectAsync(settings.Host, settings.Port, security, cancellationToken);
            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                await client.AuthenticateAsync(settings.Username, settings.Password!, cancellationToken);
            }

            await client.SendAsync(FormatOptions.Default, request, cancellationToken);
            return EmailSendResult.Accepted;
        }
        catch (Exception exception)
        {
            EmailSendResult result = request.ClassifyFailure(exception);
            if (cancellationToken.IsCancellationRequested)
            {
                throw new EmailSendCanceledException(result, cancellationToken);
            }
            return result;
        }
    }

    private sealed class Submission(MimeMessage message) : SmtpSendRequest(message)
    {
        // MailKit starts the message body only after the envelope has been accepted.
        private EmailAcceptance _acceptance = EmailAcceptance.NotAccepted;

        public override void OnStarted(IMailTransport transport) => _acceptance = EmailAcceptance.Unknown;

        public override void OnCompleted(IMailTransport transport, SendResult result) => _acceptance = EmailAcceptance.Accepted;

        public EmailSendResult ClassifyFailure(Exception exception)
        {
            if (_acceptance == EmailAcceptance.Accepted)
            {
                return EmailSendResult.Accepted;
            }

            // MailKit wraps AUTH replies and TLS handshake failures. Inspect only typed causes.
            exception = exception switch
            {
                AuthenticationException { InnerException: SmtpCommandException refusal } => refusal,
                SslHandshakeException { InnerException: { } cause } => cause,
                _ => exception
            };

            // An explicit refusal resolves the outcome even after the body was transmitted.
            return exception switch
            {
                SmtpCommandException { StatusCode: SmtpStatusCode.AuthenticationInvalidCredentials }
                    or AuthenticationException or ServiceNotAuthenticatedException =>
                    EmailSendResult.NotAccepted(EmailSendFailure.AuthenticationFailed),
                SmtpCommandException command when (int)command.StatusCode is >= 400 and < 500 =>
                    EmailSendResult.NotAccepted(EmailSendFailure.TemporaryRejection),
                SmtpCommandException command when (int)command.StatusCode is >= 500 and < 600 =>
                    EmailSendResult.NotAccepted(EmailSendFailure.PermanentRejection),
                SmtpUtf8AddressException => EmailSendResult.NotAccepted(EmailSendFailure.InvalidAddress),
                _ when _acceptance == EmailAcceptance.Unknown => EmailSendResult.Unknown,
                IOException or SocketException or TimeoutException or OperationCanceledException or
                    SmtpProtocolException { ErrorType: ProtocolErrorType.UnexpectedDisconnect or ProtocolErrorType.ServerDisconnected } =>
                    EmailSendResult.NotAccepted(EmailSendFailure.TransportInterrupted),
                _ => EmailSendResult.NotAccepted(EmailSendFailure.ProviderFailure)
            };
        }
    }
}
