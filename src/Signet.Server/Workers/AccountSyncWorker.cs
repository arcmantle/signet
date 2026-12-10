using System.Collections.Concurrent;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Realtime;
using Signet.Server.Security;
using Signet.Server.Services;

namespace Signet.Server.Workers;

public sealed class AccountSyncCoordinator
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _accountSignals = new();

    public void TriggerSync(Guid accountId)
    {
        var sem = _accountSignals.GetOrAdd(accountId, _ => new SemaphoreSlim(0, 4));
        if (sem.CurrentCount == 0)
        {
            sem.Release();
        }
    }

    public SemaphoreSlim GetSignal(Guid accountId) =>
        _accountSignals.GetOrAdd(accountId, _ => new SemaphoreSlim(0, 4));
}

public sealed class AccountSyncWorker(
    IServiceScopeFactory scopeFactory,
    AccountSyncCoordinator coordinator,
    EventStreamHub events,
    ILogger<AccountSyncWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Task> _accountLoops = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Signet AccountSyncWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
                var enabledAccountIds = await db.Accounts
                    .Where(a => a.IsEnabled && a.ProviderType == "gmail_imap_smtp")
                    .Select(a => a.Id)
                    .ToListAsync(stoppingToken);

                foreach (var accountId in enabledAccountIds)
                {
                    _ = _accountLoops.GetOrAdd(accountId, id => Task.Run(() => RunAccountLoopAsync(id, stoppingToken), stoppingToken));
                }

                // Clean up completed tasks so accounts can restart if needed
                foreach (var (id, task) in _accountLoops.ToArray())
                {
                    if (task.IsCompleted)
                    {
                        _accountLoops.TryRemove(id, out _);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error scanning enabled accounts.");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private async Task RunAccountLoopAsync(Guid accountId, CancellationToken ct)
    {
        var backoffSeconds = 5;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
                var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
                var provider = scope.ServiceProvider.GetRequiredService<GmailImapSmtpProvider>();
                var ingestion = scope.ServiceProvider.GetRequiredService<MessageIngestionService>();

                var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
                if (account is null || !account.IsEnabled)
                {
                    return;
                }

                var cfg = GmailImapSmtpProvider.ParseConfig(protector.Unprotect(account.EncryptedConfig));

                await UpdateStatusAsync(db, account, "syncing", null, ct);

                using var imap = new ImapClient();
                await imap.ConnectAsync(cfg.ImapHost, cfg.ImapPort, SecureSocketOptions.SslOnConnect, ct);
                await imap.AuthenticateAsync(cfg.Username, cfg.AppPassword, ct);

                var folder = await provider.OpenArchiveFolderReadOnlyAsync(imap, ct);

                // Reset watermarks if UIDVALIDITY changed on server
                if (account.ImapUidValidity is uint prevValidity && prevValidity != folder.UidValidity)
                {
                    logger.LogWarning("UIDVALIDITY changed for {Email}; resetting sync watermarks.", account.EmailAddress);
                    account.LastSyncedUid = null;
                    account.OldestSyncedUid = null;
                }
                account.ImapUidValidity = folder.UidValidity;

                // 1. Initial recent-window sync OR incremental catch-up
                List<UniqueId> newUids = account.LastSyncedUid is null
                    ? await provider.FindInitialWindowUidsAsync(folder, account.InitialSyncDays, ct)
                    : await provider.FindIncrementalUidsAsync(folder, account.LastSyncedUid.Value, ct);

                if (newUids.Count > 0)
                {
                    logger.LogInformation("Syncing {Count} messages for {Email}", newUids.Count, account.EmailAddress);
                    await IngestUidListInChunksAsync(imap, folder, account, newUids, isBackfill: false, provider, ingestion, db, ct);
                }

                // 2. Polite historical backfill chunk if user requested full archive backfill
                if (account.BackfillRequested && !account.FullBackfillCompleted && account.OldestSyncedUid is uint oldestUid)
                {
                    var backfillUids = await provider.FindBackfillBatchUidsAsync(folder, oldestUid, batchSize: 50, ct);
                    if (backfillUids.Count == 0)
                    {
                        account.FullBackfillCompleted = true;
                        account.BackfillRequested = false;
                        await db.SaveChangesAsync(ct);
                    }
                    else
                    {
                        logger.LogInformation("Backfilling {Count} older messages for {Email}", backfillUids.Count, account.EmailAddress);
                        await IngestUidListInChunksAsync(imap, folder, account, backfillUids, isBackfill: true, provider, ingestion, db, ct);
                    }
                }

                account.LastSyncedAt = DateTimeOffset.UtcNow;
                await UpdateStatusAsync(db, account, "listening", null, ct);
                backoffSeconds = 5;

                // 3. If backfill still has work pending, loop quickly; otherwise wait in IMAP IDLE
                if (account.BackfillRequested && !account.FullBackfillCompleted)
                {
                    await imap.DisconnectAsync(true, ct);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    continue;
                }

                await WaitWithIdleAsync(imap, folder, accountId, ct);
                await imap.DisconnectAsync(true, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Sync loop error for account {AccountId}; retrying in {Backoff}s", accountId, backoffSeconds);
                try
                {
                    using var errScope = scopeFactory.CreateScope();
                    var errDb = errScope.ServiceProvider.GetRequiredService<SignetDbContext>();
                    var acc = await errDb.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
                    if (acc is not null)
                    {
                        await UpdateStatusAsync(errDb, acc, "error", ex.Message, ct);
                    }
                }
                catch
                {
                    // ignore secondary logging failure
                }

                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct);
                backoffSeconds = Math.Min(backoffSeconds * 2, 120);
            }
        }
    }

    private async Task IngestUidListInChunksAsync(
        ImapClient imap,
        IMailFolder folder,
        Account account,
        List<UniqueId> uids,
        bool isBackfill,
        GmailImapSmtpProvider provider,
        MessageIngestionService ingestion,
        SignetDbContext db,
        CancellationToken ct)
    {
        const int chunkSize = 25;
        // Process newest chunks first so the inbox lights up immediately with recent mail
        var ordered = isBackfill ? uids.OrderByDescending(u => u.Id).ToList() : uids.OrderByDescending(u => u.Id).ToList();

        for (var i = 0; i < ordered.Count; i += chunkSize)
        {
            var chunk = ordered.Skip(i).Take(chunkSize).ToList();
            var (fetched, _, _) = await provider.FetchBatchAsync(imap, folder, chunk, ct);

            foreach (var msg in fetched)
            {
                try
                {
                    await ingestion.IngestImapMessageAsync(account, msg, isBackfill, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Skipping malformed UID {Uid} for {Email} so sync/backfill can continue.", msg.Uid, account.EmailAddress);
                    // Detach any failed tracked entities without losing the account entity
                    foreach (var entry in db.ChangeTracker.Entries().ToList())
                    {
                        if (entry.Entity is not Account)
                        {
                            entry.State = EntityState.Detached;
                        }
                    }
                }

                if (account.LastSyncedUid is null || msg.Uid > account.LastSyncedUid.Value)
                {
                    account.LastSyncedUid = msg.Uid;
                }
                if (account.OldestSyncedUid is null || msg.Uid < account.OldestSyncedUid.Value)
                {
                    account.OldestSyncedUid = msg.Uid;
                }
            }

            account.LastSyncedAt = DateTimeOffset.UtcNow;
            account.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task WaitWithIdleAsync(ImapClient imap, IMailFolder folder, Guid accountId, CancellationToken ct)
    {
        var signal = coordinator.GetSignal(accountId);
        using var doneCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        doneCts.CancelAfter(TimeSpan.FromMinutes(10));

        void OnCountChanged(object? sender, EventArgs e)
        {
            try { doneCts.Cancel(); } catch { }
        }

        folder.CountChanged += OnCountChanged;
        try
        {
            if (imap.Capabilities.Contains(ImapCapability.Idle))
            {
                var signalTask = signal.WaitAsync(doneCts.Token).ContinueWith(_ =>
                {
                    try { doneCts.Cancel(); } catch { }
                }, TaskScheduler.Default);

                await imap.IdleAsync(doneCts.Token, ct);
                _ = signalTask;
            }
            else
            {
                await signal.WaitAsync(TimeSpan.FromMinutes(2), ct);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Normal wake-up from CountChanged, manual trigger, or 10-min IDLE refresh
        }
        finally
        {
            folder.CountChanged -= OnCountChanged;
        }
    }

    private async Task UpdateStatusAsync(SignetDbContext db, Account account, string status, string? error, CancellationToken ct)
    {
        account.SyncStatus = status;
        account.LastSyncError = error;
        account.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        events.Publish("account.sync", new
        {
            accountId = account.Id,
            email = account.EmailAddress,
            status,
            error,
            lastSyncedAt = account.LastSyncedAt,
            backfillRequested = account.BackfillRequested,
            fullBackfillCompleted = account.FullBackfillCompleted
        });
    }
}
