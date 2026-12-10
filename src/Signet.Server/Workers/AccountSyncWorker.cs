using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using MailKit;
using MailKit.Net.Imap;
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

/// <summary>
/// Tracks contiguous completed backfill batches so concurrent IMAP workers can finish
/// out of order without ever advancing <see cref="OldestContiguousUid"/> past an uncompleted gap.
/// </summary>
public sealed class ContiguousWatermarkTracker(uint initialOldestUid)
{
    private readonly Dictionary<int, uint> _completedBatchMinUids = new();
    private int _nextExpectedSeq;

    public uint OldestContiguousUid { get; private set; } = initialOldestUid;
    public int CompletedContiguousBatches => _nextExpectedSeq;

    public (bool Advanced, uint NewOldestUid) MarkBatchCompleted(int sequenceIndex, uint batchMinUid)
    {
        if (sequenceIndex < _nextExpectedSeq)
        {
            return (false, OldestContiguousUid);
        }

        _completedBatchMinUids[sequenceIndex] = batchMinUid;
        var advanced = false;

        while (_completedBatchMinUids.Remove(_nextExpectedSeq, out var minUid))
        {
            if (minUid > 0 && minUid < OldestContiguousUid)
            {
                OldestContiguousUid = minUid;
                advanced = true;
            }
            _nextExpectedSeq++;
        }

        return (advanced, OldestContiguousUid);
    }
}

public sealed class AccountSyncWorker(
    IServiceScopeFactory scopeFactory,
    AccountSyncCoordinator coordinator,
    EventStreamHub events,
    ILogger<AccountSyncWorker> logger) : BackgroundService
{
    private const int LiveBatchSize = 60;
    private const int BackfillBatchSize = 60;
    private const int MaxBackfillImapConnections = 3; // +1 primary = max 4 connections (Gmail allows 15)
    private const int IngestChannelCapacity = 4;      // bounds in-flight RAM to ~40-60 MB

    private readonly ConcurrentDictionary<Guid, Task> _accountLoops = new();

    private sealed record BackfillWorkItem(int SequenceIndex, List<UniqueId> Uids, uint MinUid);
    private sealed record FetchedBackfillBatch(int SequenceIndex, uint MinUid, List<FetchedImapMessage> Messages);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Signet AccountSyncWorker started (pipelined compressed IMAP sync engine).");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
                var enabledAccountIds = await db.Accounts
                    .AsNoTracking()
                    .Where(a => a.IsEnabled && a.ProviderType == "gmail_imap_smtp")
                    .Select(a => a.Id)
                    .ToListAsync(stoppingToken);

                foreach (var accountId in enabledAccountIds)
                {
                    _ = _accountLoops.GetOrAdd(accountId, id => Task.Run(() => RunAccountLoopAsync(id, stoppingToken), stoppingToken));
                }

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
                Account? account;
                GmailProviderConfig cfg;
                GmailImapSmtpProvider provider;

                using (var initScope = scopeFactory.CreateScope())
                {
                    var db = initScope.ServiceProvider.GetRequiredService<SignetDbContext>();
                    var protector = initScope.ServiceProvider.GetRequiredService<ISecretProtector>();
                    provider = initScope.ServiceProvider.GetRequiredService<GmailImapSmtpProvider>();

                    account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
                    if (account is null || !account.IsEnabled)
                    {
                        return;
                    }

                    cfg = GmailImapSmtpProvider.ParseConfig(protector.Unprotect(account.EncryptedConfig));
                    await UpdateStatusAsync(db, account, "syncing", null, ct);
                }

                // Open persistent compressed primary IMAP connection
                var (primaryImap, primaryFolder) = await provider.ConnectAndOpenArchiveReadOnlyAsync(cfg, ct);
                using (primaryImap)
                {
                    // Reset watermarks if UIDVALIDITY changed on server
                    if (account.ImapUidValidity is uint prevValidity && prevValidity != primaryFolder.UidValidity)
                    {
                        logger.LogWarning("UIDVALIDITY changed for {Email}; resetting sync watermarks.", account.EmailAddress);
                        account.LastSyncedUid = null;
                        account.OldestSyncedUid = null;
                    }
                    account.ImapUidValidity = primaryFolder.UidValidity;
                    await PersistAccountWatermarksAsync(account, ct);

                    // 1. Initial recent-window sync OR incremental catch-up
                    await SyncIncrementalOrInitialAsync(primaryImap, primaryFolder, account, provider, ct);

                    // 2. High-throughput pipelined historical backfill (single UID discovery + multi-connection streaming)
                    if (account.BackfillRequested && !account.FullBackfillCompleted && account.OldestSyncedUid is uint oldestUid)
                    {
                        await RunPipelinedBackfillSessionAsync(primaryImap, primaryFolder, account, cfg, provider, oldestUid, ct);
                    }

                    account.LastSyncedAt = DateTimeOffset.UtcNow;
                    await UpdateStatusDirectAsync(account, "listening", null, ct);
                    backoffSeconds = 5;

                    // 3. Keep the persistent connection alive in IMAP IDLE for instant push of new mail
                    while (!ct.IsCancellationRequested && primaryImap.IsConnected)
                    {
                        // Refresh account flags in case user triggered backfill or disabled account while IDLE
                        var latestAccount = await ReloadAccountAsync(accountId, ct);
                        if (latestAccount is null || !latestAccount.IsEnabled)
                        {
                            return;
                        }
                        account = latestAccount;

                        if (account.BackfillRequested && !account.FullBackfillCompleted && account.OldestSyncedUid is uint pendingOldest)
                        {
                            await UpdateStatusDirectAsync(account, "syncing", null, ct);
                            await RunPipelinedBackfillSessionAsync(primaryImap, primaryFolder, account, cfg, provider, pendingOldest, ct);
                            await UpdateStatusDirectAsync(account, "listening", null, ct);
                            continue;
                        }

                        await WaitWithIdleAsync(primaryImap, primaryFolder, accountId, ct);
                        if (!primaryImap.IsConnected)
                        {
                            break;
                        }

                        // Fast incremental check on wake-up (new mail arrived, manual refresh, or 10-min IDLE refresh)
                        await SyncIncrementalOrInitialAsync(primaryImap, primaryFolder, account, provider, ct);
                    }

                    if (primaryImap.IsConnected)
                    {
                        await primaryImap.DisconnectAsync(true, ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var isQuota = IsGmailQuotaOrThrottleError(ex);
                var delaySeconds = isQuota ? Math.Max(backoffSeconds, 60) : backoffSeconds;
                logger.LogWarning(
                    ex,
                    "Sync loop error for account {AccountId} ({Kind}); retrying in {Backoff}s",
                    accountId,
                    isQuota ? "Gmail quota/throttle" : "transient",
                    delaySeconds);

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

                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct);
                backoffSeconds = Math.Min(delaySeconds * 2, isQuota ? 300 : 120);
            }
        }
    }

    private async Task SyncIncrementalOrInitialAsync(
        ImapClient imap,
        IMailFolder folder,
        Account account,
        GmailImapSmtpProvider provider,
        CancellationToken ct)
    {
        List<UniqueId> newUids = account.LastSyncedUid is null
            ? await provider.FindInitialWindowUidsAsync(folder, account.InitialSyncDays, ct)
            : await provider.FindIncrementalUidsAsync(folder, account.LastSyncedUid.Value, ct);

        if (newUids.Count == 0)
        {
            return;
        }

        logger.LogInformation("Syncing {Count} recent/new messages for {Email}", newUids.Count, account.EmailAddress);

        // Process newest first so the inbox lights up immediately
        var ordered = newUids.OrderByDescending(u => u.Id).ToList();

        for (var i = 0; i < ordered.Count; i += LiveBatchSize)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = ordered.Skip(i).Take(LiveBatchSize).ToList();
            var (fetched, _, _) = await provider.FetchBatchAsync(imap, folder, chunk, ct);

            using var scope = scopeFactory.CreateScope();
            var ingestion = scope.ServiceProvider.GetRequiredService<MessageIngestionService>();
            await ingestion.IngestImapBatchAsync(account, fetched, isHistoricalBackfill: false, ct);

            foreach (var uid in chunk)
            {
                if (account.LastSyncedUid is null || uid.Id > account.LastSyncedUid.Value)
                {
                    account.LastSyncedUid = uid.Id;
                }
                if (account.OldestSyncedUid is null || uid.Id < account.OldestSyncedUid.Value)
                {
                    account.OldestSyncedUid = uid.Id;
                }
            }

            account.LastSyncedAt = DateTimeOffset.UtcNow;
            await PersistAccountWatermarksAsync(account, ct);
        }
    }

    private async Task RunPipelinedBackfillSessionAsync(
        ImapClient primaryImap,
        IMailFolder primaryFolder,
        Account account,
        GmailProviderConfig cfg,
        GmailImapSmtpProvider provider,
        uint startingOldestUid,
        CancellationToken ct)
    {
        // Discover ALL remaining historical UIDs ONCE per session (instead of repeating UID SEARCH every 50 messages!)
        var allBackfillUids = await provider.FindAllBackfillUidsAsync(primaryFolder, startingOldestUid, ct);

        if (allBackfillUids.Count == 0)
        {
            logger.LogInformation("Full historical backfill completed for {Email}!", account.EmailAddress);
            account.FullBackfillCompleted = true;
            account.BackfillRequested = false;
            account.LastSyncedAt = DateTimeOffset.UtcNow;
            await PersistAccountWatermarksAsync(account, ct);
            return;
        }

        var totalUids = allBackfillUids.Count;
        var workItems = new ConcurrentQueue<BackfillWorkItem>();
        var seq = 0;
        for (var i = 0; i < allBackfillUids.Count; i += BackfillBatchSize)
        {
            var slice = allBackfillUids.GetRange(i, Math.Min(BackfillBatchSize, allBackfillUids.Count - i));
            var minUid = slice[^1].Id; // already sorted descending
            workItems.Enqueue(new BackfillWorkItem(seq++, slice, minUid));
        }

        var workerCount = totalUids <= BackfillBatchSize * 2 ? 1 : MaxBackfillImapConnections;
        logger.LogInformation(
            "Starting pipelined backfill for {Email}: {Total:N0} remaining UIDs across {Workers} compressed IMAP streams (batch size {BatchSize}).",
            account.EmailAddress,
            totalUids,
            workerCount,
            BackfillBatchSize);

        var watermark = new ContiguousWatermarkTracker(startingOldestUid);
        var ingestChannel = Channel.CreateBounded<FetchedBackfillBatch>(new BoundedChannelOptions(IngestChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? fatalWorkerError = null;
        var sw = Stopwatch.StartNew();
        long ingestedTotal = 0;
        long skippedTotal = 0;
        long processedUids = 0;

        // Producer pool: N parallel compressed IMAP workers streaming pipelined BODY.PEEK[] batches into ingestChannel
        var producerTasks = Enumerable.Range(0, workerCount).Select(workerIdx => Task.Run(async () =>
        {
            ImapClient? workerImap = null;
            IMailFolder? workerFolder = null;
            var ownsConnection = false;

            try
            {
                if (workerCount == 1)
                {
                    workerImap = primaryImap;
                    workerFolder = primaryFolder;
                }
                else
                {
                    // Dedicated compressed connection for this backfill stream
                    (workerImap, workerFolder) = await provider.ConnectAndOpenArchiveReadOnlyAsync(cfg, sessionCts.Token);
                    ownsConnection = true;
                }

                while (!sessionCts.Token.IsCancellationRequested && workItems.TryDequeue(out var item))
                {
                    var (fetched, _, _) = await provider.FetchBatchAsync(workerImap, workerFolder, item.Uids, sessionCts.Token);
                    await ingestChannel.Writer.WriteAsync(
                        new FetchedBackfillBatch(item.SequenceIndex, item.MinUid, fetched),
                        sessionCts.Token);
                }
            }
            catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
            {
                // Graceful stop
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref fatalWorkerError, ex, null);
                logger.LogWarning(ex, "Backfill IMAP worker #{Worker} for {Email} stopped with error.", workerIdx + 1, account.EmailAddress);
                try { sessionCts.Cancel(); } catch { }
            }
            finally
            {
                if (ownsConnection && workerImap is not null)
                {
                    try
                    {
                        if (workerImap.IsConnected)
                        {
                            await workerImap.DisconnectAsync(true, CancellationToken.None);
                        }
                    }
                    catch
                    {
                        // ignore disconnect noise
                    }
                    workerImap.Dispose();
                }
            }
        }, CancellationToken.None)).ToArray();

        // Complete channel writer once all producers exit so consumer drains cleanly
        _ = Task.WhenAll(producerTasks).ContinueWith(_ => ingestChannel.Writer.TryComplete(), TaskScheduler.Default);

        // Consumer: batched parallel CPU parse + disk archive + single-tx Postgres commit + crash-safe contiguous watermark updates
        var lastProgressLogAt = Stopwatch.GetTimestamp();
        var lastLiveCheckAt = Stopwatch.GetTimestamp();

        await foreach (var batch in ingestChannel.Reader.ReadAllAsync(ct))
        {
            using var scope = scopeFactory.CreateScope();
            var ingestion = scope.ServiceProvider.GetRequiredService<MessageIngestionService>();
            var result = await ingestion.IngestImapBatchAsync(account, batch.Messages, isHistoricalBackfill: true, ct);

            ingestedTotal += result.IngestedCount;
            skippedTotal += result.SkippedCount;
            processedUids += Math.Max(batch.Messages.Count, 1);

            var (advanced, newOldest) = watermark.MarkBatchCompleted(batch.SequenceIndex, batch.MinUid);
            if (advanced)
            {
                account.OldestSyncedUid = newOldest;
                account.LastSyncedAt = DateTimeOffset.UtcNow;
                await PersistAccountWatermarksAsync(account, ct);
            }

            // Emit throttled telemetry + SSE progress every ~10 seconds (never spamming the browser!)
            if (Stopwatch.GetElapsedTime(lastProgressLogAt) >= TimeSpan.FromSeconds(10))
            {
                lastProgressLogAt = Stopwatch.GetTimestamp();
                var elapsedSec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                var ratePerSec = processedUids / elapsedSec;
                var remaining = Math.Max(0, totalUids - processedUids);
                var etaMin = ratePerSec > 0 ? remaining / ratePerSec / 60.0 : 0;

                logger.LogInformation(
                    "Backfill progress for {Email}: +{Ingested:N0} archived ({Skipped:N0} skipped) · {Rate:F1} msgs/sec (~{PerMin:N0}/min) · {Remaining:N0} UIDs left (ETA ~{Eta:F1} min) · oldest UID {OldestUid}",
                    account.EmailAddress,
                    ingestedTotal,
                    skippedTotal,
                    ratePerSec,
                    (int)(ratePerSec * 60),
                    remaining,
                    etaMin,
                    watermark.OldestContiguousUid);

                events.Publish("account.sync", new
                {
                    accountId = account.Id,
                    email = account.EmailAddress,
                    status = "syncing",
                    lastSyncedAt = account.LastSyncedAt,
                    backfillRequested = account.BackfillRequested,
                    fullBackfillCompleted = account.FullBackfillCompleted,
                    backfillProgress = new
                    {
                        processed = processedUids,
                        total = totalUids,
                        remaining,
                        ratePerMinute = (int)(ratePerSec * 60),
                        etaMinutes = Math.Round(etaMin, 1)
                    }
                });
            }

            // Interleave a fast incremental check every 45 seconds on the primary connection so live incoming mail never waits!
            if (workerCount > 1 &&
                primaryImap.IsConnected &&
                Stopwatch.GetElapsedTime(lastLiveCheckAt) >= TimeSpan.FromSeconds(45))
            {
                lastLiveCheckAt = Stopwatch.GetTimestamp();
                try
                {
                    await primaryImap.NoOpAsync(ct);
                    await SyncIncrementalOrInitialAsync(primaryImap, primaryFolder, account, provider, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Interleaved live mail check skipped during backfill for {Email}.", account.EmailAddress);
                }
            }
        }

        await Task.WhenAll(producerTasks);

        if (fatalWorkerError is not null)
        {
            // Watermark already saved cleanly at the exact contiguous frontier — rethrow so outer loop backs off & resumes gap-free
            throw fatalWorkerError;
        }

        // All backfill batches succeeded!
        if (!ct.IsCancellationRequested && workItems.IsEmpty)
        {
            account.OldestSyncedUid = watermark.OldestContiguousUid;
            account.FullBackfillCompleted = true;
            account.BackfillRequested = false;
            account.LastSyncedAt = DateTimeOffset.UtcNow;
            await PersistAccountWatermarksAsync(account, ct);

            logger.LogInformation(
                "Backfill finished for {Email}: {Ingested:N0} archived ({Skipped:N0} skipped) in {Elapsed:mm\\:ss} ({Rate:F1} msgs/sec).",
                account.EmailAddress,
                ingestedTotal,
                skippedTotal,
                sw.Elapsed,
                processedUids / Math.Max(0.1, sw.Elapsed.TotalSeconds));
        }
    }

    private async Task<Account?> ReloadAccountAsync(Guid accountId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        return await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
    }

    private async Task PersistAccountWatermarksAsync(Account account, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        var now = DateTimeOffset.UtcNow;

        await db.Accounts
            .Where(a => a.Id == account.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(a => a.ImapUidValidity, account.ImapUidValidity)
                .SetProperty(a => a.LastSyncedUid, account.LastSyncedUid)
                .SetProperty(a => a.OldestSyncedUid, account.OldestSyncedUid)
                .SetProperty(a => a.BackfillRequested, account.BackfillRequested)
                .SetProperty(a => a.FullBackfillCompleted, account.FullBackfillCompleted)
                .SetProperty(a => a.LastSyncedAt, account.LastSyncedAt ?? now)
                .SetProperty(a => a.UpdatedAt, now), ct);
    }

    private async Task UpdateStatusDirectAsync(Account account, string status, string? error, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        var tracked = await db.Accounts.FirstOrDefaultAsync(a => a.Id == account.Id, ct);
        if (tracked is not null)
        {
            await UpdateStatusAsync(db, tracked, status, error, ct);
            account.SyncStatus = status;
            account.LastSyncError = error;
        }
    }

    public static bool IsGmailQuotaOrThrottleError(Exception ex)
    {
        var msg = ex.ToString();
        return msg.Contains("OVERQUOTA", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Bandwidth limits", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Too many simultaneous", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("TRYAGAIN", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Temporary System Error", StringComparison.OrdinalIgnoreCase);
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
