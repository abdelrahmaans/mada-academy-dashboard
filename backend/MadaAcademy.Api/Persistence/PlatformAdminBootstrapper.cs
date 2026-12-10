using System.Net.Mail;
using MadaAcademy.Api.Auth;
using MadaAcademy.Api.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MadaAcademy.Api.Persistence;

public static class PlatformAdminBootstrapper
{
    private const string PlatformTenantSlug = "mada-platform";

    public static async Task EnsureAsync(
        MadaDbContext db,
        PasswordHashService passwords,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(configuration["MADA_BOOTSTRAP_ADMIN_ENABLED"] ?? Environment.GetEnvironmentVariable("MADA_BOOTSTRAP_ADMIN_ENABLED")))
            return;

        if (await db.Memberships.AnyAsync(x => x.RoleCode == "R00_PLATFORM_ADMIN" && x.Status == "ACTIVE", cancellationToken))
        {
            logger.LogInformation("Platform admin bootstrap skipped because an active platform admin already exists.");
            return;
        }

        var displayName = Required(configuration, "MADA_BOOTSTRAP_ADMIN_NAME");
        var phone = OtpChallengeStore.Normalize(Required(configuration, "MADA_BOOTSTRAP_ADMIN_PHONE"));
        var email = Required(configuration, "MADA_BOOTSTRAP_ADMIN_EMAIL").Trim().ToLowerInvariant();
        var password = Required(configuration, "MADA_BOOTSTRAP_ADMIN_PASSWORD");

        if (displayName.Length is < 2 or > 160) throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_NAME must be between 2 and 160 characters.");
        if (phone.Length < 8) throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_PHONE is invalid.");
        if (password.Length < 8) throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_PASSWORD must be at least 8 characters.");
        try { _ = new MailAddress(email); }
        catch { throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_EMAIL is invalid."); }

        if (await db.UserAccounts.AnyAsync(x => x.Phone == phone && x.AccountType == "staff", cancellationToken))
            throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_PHONE is already registered for a staff account.");
        if (await db.UserAccounts.AnyAsync(x => x.Email == email, cancellationToken))
            throw new InvalidOperationException("MADA_BOOTSTRAP_ADMIN_EMAIL is already registered.");

        var tenant = await db.Tenants.SingleOrDefaultAsync(x => x.Slug == PlatformTenantSlug, cancellationToken);
        if (tenant is null)
        {
            tenant = new Tenant { Name = "Mada Platform", Slug = PlatformTenantSlug, Status = "PAUSED", PlanCode = "SCALE" };
            db.Tenants.Add(tenant);
        }

        var user = new UserAccount
        {
            DisplayName = displayName,
            Phone = phone,
            Email = email,
            AccountType = "staff",
            PasswordHash = passwords.Hash(password),
            MustChangePassword = false,
            Status = "ACTIVE"
        };
        db.UserAccounts.Add(user);
        db.Memberships.Add(new Membership
        {
            UserAccountId = user.Id,
            TenantId = tenant.Id,
            RoleCode = "R00_PLATFORM_ADMIN",
            ScopeLevel = "PLATFORM",
            Status = "ACTIVE"
        });
        db.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = user.Id,
            TenantId = tenant.Id,
            Action = "PLATFORM_ADMIN_BOOTSTRAPPED",
            TargetType = "USER_ACCOUNT",
            TargetId = user.Id.ToString(),
            Reason = "One-time production bootstrap."
        });

        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("A platform admin was bootstrapped. Remove MADA_BOOTSTRAP_ADMIN_* variables and MADA_BOOTSTRAP_ADMIN_ENABLED immediately.");
    }

    private static string Required(IConfiguration configuration, string key)
    {
        var value = configuration[key] ?? Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"{key} is required when platform admin bootstrap is enabled.");
        return value.Trim();
    }

    private static bool IsEnabled(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
