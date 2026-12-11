using System.Net.Mail;
using MadaAcademy.Api.Auth;
using MadaAcademy.Api.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MadaAcademy.Api.Persistence.Seeding;

public static class ProductionDemoSeeder
{
    public static async Task SeedAsync(MadaDbContext db, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var adminName = Required(configuration, "MADA_PRODUCTION_ADMIN_NAME");
        var adminPhone = OtpChallengeStore.Normalize(Required(configuration, "MADA_PRODUCTION_ADMIN_PHONE"));
        var adminEmail = Required(configuration, "MADA_PRODUCTION_ADMIN_EMAIL").ToLowerInvariant();
        var adminPassword = Required(configuration, "MADA_PRODUCTION_ADMIN_PASSWORD");
        var demoPassword = Required(configuration, "MADA_DEMO_TEMP_PASSWORD");

        if (adminPassword.Length < 8 || demoPassword.Length < 8)
            throw new InvalidOperationException("Production admin and demo passwords must be at least 8 characters.");
        try { _ = new MailAddress(adminEmail); }
        catch { throw new InvalidOperationException("MADA_PRODUCTION_ADMIN_EMAIL is invalid."); }

        await DemoDataSeeder.SeedAsync(db, cancellationToken);

        var tenant = await db.Tenants.SingleAsync(x => x.Slug == "mada-demo-academy", cancellationToken);
        var platformMembership = await db.Memberships
            .Include(x => x.UserAccount)
            .SingleAsync(x => x.TenantId == tenant.Id && x.RoleCode == "R00_PLATFORM_ADMIN", cancellationToken);
        var admin = platformMembership.UserAccount ?? throw new InvalidOperationException("Demo platform admin account is missing.");

        var duplicateEmail = await db.UserAccounts.AnyAsync(x => x.Id != admin.Id && x.Email == adminEmail, cancellationToken);
        var duplicatePhone = await db.UserAccounts.AnyAsync(x => x.Id != admin.Id && x.Phone == adminPhone && x.AccountType == "staff", cancellationToken);
        if (duplicateEmail || duplicatePhone)
            throw new InvalidOperationException("Production admin email or phone is already used by another account.");

        var passwords = new PasswordHashService();
        admin.DisplayName = adminName;
        admin.Phone = adminPhone;
        admin.Email = adminEmail;
        admin.PasswordHash = passwords.Hash(adminPassword);
        admin.MustChangePassword = false;
        admin.Status = "ACTIVE";

        var demoUsers = await db.UserAccounts
            .Where(x => x.Memberships.Any(m => m.TenantId == tenant.Id) && x.Id != admin.Id)
            .ToListAsync(cancellationToken);
        foreach (var user in demoUsers)
        {
            user.PasswordHash = passwords.Hash(demoPassword);
            user.MustChangePassword = true;
            user.Status = "ACTIVE";
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static string Required(IConfiguration configuration, string key)
    {
        var value = configuration[key] ?? Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"{key} is required when production demo seeding is enabled.");
        return value.Trim();
    }
}
