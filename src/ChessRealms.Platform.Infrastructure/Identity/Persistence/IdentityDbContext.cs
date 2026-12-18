using ChessRealms.Platform.Infrastructure.Identity.EmailConfirmation;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChessRealms.Platform.Infrastructure.Identity.Persistence;

public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options)
    : Microsoft.AspNetCore.Identity.EntityFrameworkCore.IdentityUserContext<PlatformUser, Guid>(options)
{
    public const string Schema = "identity";

    public DbSet<EmailConfirmationSession> EmailConfirmationSessions => Set<EmailConfirmationSession>();
    public DbSet<ConfirmationEmailDelivery> EmailConfirmationDeliveries => Set<ConfirmationEmailDelivery>();
    public DbSet<PasswordResetEmailDelivery> PasswordResetEmailDeliveries => Set<PasswordResetEmailDelivery>();
    public DbSet<ConfirmationEmailDeliveryAttempt> EmailConfirmationDeliveryAttempts => Set<ConfirmationEmailDeliveryAttempt>();
    public DbSet<PasswordResetEmailDeliveryAttempt> PasswordResetEmailDeliveryAttempts => Set<PasswordResetEmailDeliveryAttempt>();
    public DbSet<LoginSession> LoginSessions => Set<LoginSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.Entity<PlatformUser>().HasIndex(user => user.NormalizedEmail)
            .IsUnique();
        builder.Entity<LoginSession>(entity =>
        {
            entity.HasKey(session => session.Id);
            entity.Property(session => session.RevocationReason).HasMaxLength(64);
            entity.HasIndex(session => session.ExpiresAt);
            entity.HasOne<PlatformUser>().WithMany().HasForeignKey(session => session.UserId);
        });
        builder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(token => token.TokenHash);
            entity.Property(token => token.TokenHash).HasMaxLength(64);
            entity.HasOne<LoginSession>().WithMany().HasForeignKey(token => token.SessionId);
            entity.HasIndex(token => new { token.SessionId, token.CreatedAt });
            entity.HasIndex(token => token.SessionId).IsUnique().HasFilter("\"UsedAt\" IS NULL");
        });
        builder.Entity<EmailConfirmationSession>(entity =>
        {
            entity.HasKey(session => session.TokenHash);
            entity.Property(session => session.TokenHash).HasMaxLength(64);
            entity.HasIndex(session => session.ExpiresAt);
            entity.HasOne<PlatformUser>().WithMany().HasForeignKey(session => session.UserId);
        });
        builder.Entity<ConfirmationEmailDelivery>().Property(delivery => delivery.FailureCode).HasMaxLength(64);
        ConfigureQueue<ConfirmationEmailDelivery, ConfirmationEmailDeliveryAttempt>(builder);
        ConfigureQueue<PasswordResetEmailDelivery, PasswordResetEmailDeliveryAttempt>(builder);
    }

    private static void ConfigureQueue<TDelivery, TAttempt>(ModelBuilder builder)
        where TDelivery : EmailDelivery
        where TAttempt : EmailDeliveryAttempt
    {
        EntityTypeBuilder<TDelivery> delivery = builder.Entity<TDelivery>();
        delivery.HasKey(d => d.Id);
        delivery.Property(d => d.Status).HasMaxLength(16);
        delivery.Property(d => d.AttemptCount).HasDefaultValue(0);
        delivery.Property(d => d.OutcomeReason).HasConversion<string>().HasMaxLength(64);
        delivery.HasIndex(d => new { d.UserId, d.CreatedAt });
        delivery.HasIndex(d => new { d.ProcessedAt, d.Id })
            .HasFilter("\"Status\" IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')");
        delivery.HasIndex(d => new { d.LeaseUntil, d.Id }).HasFilter("\"Status\" = 'Processing'");
        delivery.HasOne<PlatformUser>().WithMany().HasForeignKey(d => d.UserId);
        delivery.ToTable(table =>
        {
            string name = delivery.Metadata.GetTableName()!;
            table.HasCheckConstraint($"CK_{name}_AttemptCount", "\"AttemptCount\" >= 0");
            table.HasCheckConstraint($"CK_{name}_OutcomeReason", AllowedCodes<EmailDeliveryReason>("OutcomeReason"));
        });

        EntityTypeBuilder<TAttempt> attempt = builder.Entity<TAttempt>();
        attempt.HasKey(a => new { a.DeliveryId, a.AttemptNumber });
        attempt.HasOne<TDelivery>().WithMany().HasForeignKey(a => a.DeliveryId).OnDelete(DeleteBehavior.Cascade);
        attempt.HasIndex(a => a.DeliveryId).IsUnique().HasFilter("\"FinishedAt\" IS NULL");
        attempt.Property(a => a.Outcome).HasConversion<string>().HasMaxLength(16);
        attempt.Property(a => a.Reason).HasConversion<string>().HasMaxLength(64);
        attempt.ToTable(table =>
        {
            string name = attempt.Metadata.GetTableName()!;
            table.HasCheckConstraint($"CK_{name}_AttemptNumber", "\"AttemptNumber\" > 0");
            table.HasCheckConstraint($"CK_{name}_Outcome", AllowedCodes<EmailAcceptance>("Outcome"));
            table.HasCheckConstraint($"CK_{name}_Reason", AllowedCodes<EmailDeliveryReason>("Reason"));
            table.HasCheckConstraint($"CK_{name}_Completion", """
                ("FinishedAt" IS NULL AND "Outcome" IS NULL AND "Reason" IS NULL)
                OR ("FinishedAt" IS NOT NULL AND "Outcome" IS NOT NULL)
                """);
        });
    }

    private static string AllowedCodes<T>(string column) where T : struct, Enum =>
        $"\"{column}\" IN ('{string.Join("', '", Enum.GetNames<T>())}')";
}
