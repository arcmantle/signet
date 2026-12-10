using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signet.Server.Configuration;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Security;
using Signet.Server.Workers;

namespace Signet.Server.Endpoints;

public static class AccountEndpoints
{
    public sealed record CreateGmailAccountRequest(
        string DisplayName,
        string EmailAddress,
        string AppPassword,
        string? ImapHost = null,
        int? ImapPort = null,
        string? SmtpHost = null,
        int? SmtpPort = null,
        int? InitialSyncDays = null);

    public sealed record BackfillRequest(bool Enabled);

    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/accounts");

        group.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var accounts = await db.Accounts
                .OrderBy(a => a.CreatedAt)
                .Select(a => new
                {
                    a.Id,
                    a.DisplayName,
                    a.EmailAddress,
                    a.ProviderType,
                    a.IsEnabled,
                    a.InitialSyncDays,
                    a.SyncStatus,
                    a.LastSyncError,
                    a.LastSyncedAt,
                    a.BackfillRequested,
                    a.FullBackfillCompleted,
                    MessageCount = db.Messages.Count(m => m.AccountId == a.Id),
                    ThreadCount = db.Threads.Count(t => t.AccountId == a.Id),
                    a.CreatedAt
                })
                .ToListAsync(ct);

            return Results.Ok(accounts);
        });

        group.MapPost("/test", async (
            CreateGmailAccountRequest req,
            GmailImapSmtpProvider provider,
            CancellationToken ct) =>
        {
            var cfg = BuildGmailConfig(req);
            var result = await provider.TestConnectionAsync(JsonSerializer.Serialize(cfg), ct);
            return Results.Ok(result);
        });

        group.MapPost("/", async (
            CreateGmailAccountRequest req,
            SignetDbContext db,
            ISecretProtector protector,
            GmailImapSmtpProvider provider,
            AccountSyncCoordinator coordinator,
            IOptions<SignetOptions> opts,
            CancellationToken ct) =>
        {
            var email = req.EmailAddress.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(req.AppPassword))
            {
                return Results.BadRequest(new { error = "Email address and App Password are required." });
            }

            if (await db.Accounts.AnyAsync(a => a.EmailAddress == email, ct))
            {
                return Results.Conflict(new { error = "An account with this email address already exists." });
            }

            var cfg = BuildGmailConfig(req);
            var cfgJson = JsonSerializer.Serialize(cfg);

            var test = await provider.TestConnectionAsync(cfgJson, ct);
            if (!test.Success)
            {
                return Results.BadRequest(new { error = $"Connection test failed: {test.Message}" });
            }

            var account = new Account
            {
                DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? email : req.DisplayName.Trim(),
                EmailAddress = email,
                ProviderType = provider.ProviderType,
                EncryptedConfig = protector.Protect(cfgJson),
                InitialSyncDays = Math.Clamp(req.InitialSyncDays ?? opts.Value.InitialSyncDays, 1, 3650),
                SyncStatus = "syncing"
            };

            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);

            coordinator.TriggerSync(account.Id);

            return Results.Created($"/api/accounts/{account.Id}", new
            {
                account.Id,
                account.DisplayName,
                account.EmailAddress,
                account.ProviderType,
                account.SyncStatus,
                account.InitialSyncDays,
                ConnectionMessage = test.Message
            });
        });

        group.MapPost("/{id:guid}/sync", async (
            Guid id,
            SignetDbContext db,
            AccountSyncCoordinator coordinator,
            CancellationToken ct) =>
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == id, ct);
            if (!exists) return Results.NotFound();

            coordinator.TriggerSync(id);
            return Results.Ok(new { triggered = true });
        });

        group.MapPost("/{id:guid}/backfill", async (
            Guid id,
            BackfillRequest req,
            SignetDbContext db,
            AccountSyncCoordinator coordinator,
            CancellationToken ct) =>
        {
            var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return Results.NotFound();

            account.BackfillRequested = req.Enabled;
            if (req.Enabled)
            {
                account.FullBackfillCompleted = false;
            }
            account.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            if (req.Enabled)
            {
                coordinator.TriggerSync(id);
            }

            return Results.Ok(new
            {
                account.Id,
                account.BackfillRequested,
                account.FullBackfillCompleted
            });
        });

        group.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return Results.NotFound();

            db.Accounts.Remove(account);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static GmailProviderConfig BuildGmailConfig(CreateGmailAccountRequest req) =>
        new(
            ImapHost: string.IsNullOrWhiteSpace(req.ImapHost) ? "imap.gmail.com" : req.ImapHost.Trim(),
            ImapPort: req.ImapPort ?? 993,
            SmtpHost: string.IsNullOrWhiteSpace(req.SmtpHost) ? "smtp.gmail.com" : req.SmtpHost.Trim(),
            SmtpPort: req.SmtpPort ?? 587,
            Username: req.EmailAddress.Trim(),
            AppPassword: req.AppPassword.Replace(" ", "").Trim());
}
