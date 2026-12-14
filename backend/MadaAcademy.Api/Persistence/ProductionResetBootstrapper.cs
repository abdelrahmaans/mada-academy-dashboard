using System.Net.Mail;
using MadaAcademy.Api.Auth;
using MadaAcademy.Api.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace MadaAcademy.Api.Persistence;

public static class ProductionResetBootstrapper
{
    public static async Task ResetAsync(
        MadaDbContext db,
        PasswordHashService passwords,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var adminName = Required(configuration, "MADA_PRODUCTION_ADMIN_NAME");
        var adminPhone = OtpChallengeStore.Normalize(Required(configuration, "MADA_PRODUCTION_ADMIN_PHONE"));
        var adminEmail = Required(configuration, "MADA_PRODUCTION_ADMIN_EMAIL").Trim().ToLowerInvariant();
        var adminPassword = Required(configuration, "MADA_PRODUCTION_ADMIN_PASSWORD");

        if (adminPassword.Length < 8) throw new InvalidOperationException("MADA_PRODUCTION_ADMIN_PASSWORD must be at least 8 characters.");
        try { _ = new MailAddress(adminEmail); }
        catch { throw new InvalidOperationException("MADA_PRODUCTION_ADMIN_EMAIL is invalid."); }

        var tables = db.Model.GetEntityTypes()
            .Select(entity => (Schema: entity.GetSchema() ?? "public", Table: entity.GetTableName()))
            .Where(item => !string.IsNullOrWhiteSpace(item.Table))
            .Distinct()
            .ToArray();
        if (tables.Length == 0) throw new InvalidOperationException("No application tables were found for production reset.");

        var tableList = string.Join(", ", tables.Select(item => $"{Quote(item.Schema)}.{Quote(item.Table!)}"));
#pragma warning disable EF1002 // Table identifiers come only from the EF model and are quoted above.
        await db.Database.ExecuteSqlRawAsync($"TRUNCATE TABLE {tableList} RESTART IDENTITY CASCADE;", cancellationToken);
#pragma warning restore EF1002

        var platformTenant = new Tenant
        {
            Name = "Mada Platform System",
            Slug = "mada-platform",
            Status = "PAUSED",
            PlanCode = "SCALE"
        };
        var admin = new UserAccount
        {
            DisplayName = adminName,
            Phone = adminPhone,
            Email = adminEmail,
            AccountType = "staff",
            PasswordHash = passwords.Hash(adminPassword),
            MustChangePassword = false,
            Status = "ACTIVE"
        };
        db.Tenants.Add(platformTenant);
        db.UserAccounts.Add(admin);
        db.Memberships.Add(new Membership
        {
            UserAccountId = admin.Id,
            TenantId = platformTenant.Id,
            RoleCode = "R00_PLATFORM_ADMIN",
            ScopeLevel = "PLATFORM",
            Status = "ACTIVE"
        });
        db.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = admin.Id,
            TenantId = platformTenant.Id,
            Action = "PRODUCTION_DATA_RESET",
            TargetType = "DATABASE",
            TargetId = platformTenant.Id.ToString(),
            Reason = "User-confirmed one-time production reset; admin account recreated."
        });
        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Production data reset completed. Remove MADA_RESET_PRODUCTION_DATA immediately.");
    }

    private static string Required(IConfiguration configuration, string key)
    {
        var value = configuration[key] ?? Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"{key} is required for production reset.");
        return value.Trim();
    }

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";
}
