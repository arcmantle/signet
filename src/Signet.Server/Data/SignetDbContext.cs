using Microsoft.EntityFrameworkCore;
using Signet.Server.Data.Entities;

namespace Signet.Server.Data;

public sealed class SignetDbContext(DbContextOptions<SignetDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<EmailThread> Threads => Set<EmailThread>();
    public DbSet<EmailMessage> Messages => Set<EmailMessage>();
    public DbSet<EmailAttachment> Attachments => Set<EmailAttachment>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<MessageTag> MessageTags => Set<MessageTag>();
    public DbSet<SavedView> SavedViews => Set<SavedView>();
    public DbSet<Draft> Drafts => Set<Draft>();
    public DbSet<MessageAiMetadata> MessageAiMetadata => Set<MessageAiMetadata>();
    public DbSet<Rule> Rules => Set<Rule>();
    public DbSet<RuleRun> RuleRuns => Set<RuleRun>();
    public DbSet<BackgroundJob> BackgroundJobs => Set<BackgroundJob>();
    public DbSet<AiProviderProfile> AiProviderProfiles => Set<AiProviderProfile>();
    public DbSet<AiSettings> AiSettings => Set<AiSettings>();
    public DbSet<ExtractedRecord> ExtractedRecords => Set<ExtractedRecord>();
    public DbSet<EmailDigest> Digests => Set<EmailDigest>();
    public DbSet<ThemeDefinition> Themes => Set<ThemeDefinition>();
    public DbSet<BackgroundAsset> BackgroundAssets => Set<BackgroundAsset>();
    public DbSet<CanvasScript> CanvasScripts => Set<CanvasScript>();
    public DbSet<UserSettings> UserSettings => Set<UserSettings>();
    public DbSet<DigestSchedule> DigestSchedules => Set<DigestSchedule>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(b =>
        {
            b.ToTable("accounts");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.EmailAddress).IsUnique();
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.Property(x => x.EmailAddress).HasMaxLength(320);
            b.Property(x => x.ProviderType).HasMaxLength(64);
            b.Property(x => x.SyncStatus).HasMaxLength(32);
        });

        modelBuilder.Entity<EmailThread>(b =>
        {
            b.ToTable("threads");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.AccountId, x.ExternalThreadKey }).IsUnique();
            b.HasIndex(x => new { x.IsTrashed, x.IsArchived, x.LastMessageAt });
            b.HasIndex(x => x.SnoozedUntil);
            b.Property(x => x.ExternalThreadKey).HasMaxLength(512);
            b.Property(x => x.ParticipantsJson).HasColumnType("jsonb");
            b.HasOne(x => x.Account)
                .WithMany(x => x.Threads)
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailMessage>(b =>
        {
            b.ToTable("messages");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.AccountId, x.ImapUid }).IsUnique().HasFilter("\"ImapUid\" IS NOT NULL");
            b.HasIndex(x => new { x.AccountId, x.MessageIdHeader });
            b.HasIndex(x => new { x.ThreadId, x.SentAt });
            b.Property(x => x.Direction).HasMaxLength(16);
            b.Property(x => x.ToJson).HasColumnType("jsonb");
            b.Property(x => x.CcJson).HasColumnType("jsonb");
            b.Property(x => x.BccJson).HasColumnType("jsonb");
            b.Property(x => x.ReplyToJson).HasColumnType("jsonb");
            b.Property(x => x.HeadersJson).HasColumnType("jsonb");
            b.Property(x => x.ProviderLabelsJson).HasColumnType("jsonb");

            b.HasOne(x => x.Account)
                .WithMany(x => x.Messages)
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);

            b.HasOne(x => x.Thread)
                .WithMany(x => x.Messages)
                .HasForeignKey(x => x.ThreadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailAttachment>(b =>
        {
            b.ToTable("attachments");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.MessageId);
            b.Property(x => x.FileName).HasMaxLength(512);
            b.Property(x => x.ContentType).HasMaxLength(256);
            b.Property(x => x.ExtractionStatus).HasMaxLength(32);
            b.HasOne(x => x.Message)
                .WithMany(x => x.Attachments)
                .HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Tag>(b =>
        {
            b.ToTable("tags");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.Slug).IsUnique();
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.Slug).HasMaxLength(100);
            b.Property(x => x.Color).HasMaxLength(32);
        });

        modelBuilder.Entity<MessageTag>(b =>
        {
            b.ToTable("message_tags");
            b.HasKey(x => new { x.MessageId, x.TagId });
            b.Property(x => x.Source).HasMaxLength(128);
            b.HasOne(x => x.Message)
                .WithMany(x => x.MessageTags)
                .HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Tag)
                .WithMany(x => x.MessageTags)
                .HasForeignKey(x => x.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SavedView>(b =>
        {
            b.ToTable("saved_views");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.Slug).IsUnique();
            b.Property(x => x.FilterJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<Draft>(b =>
        {
            b.ToTable("drafts");
            b.HasKey(x => x.Id);
            b.Property(x => x.ToJson).HasColumnType("jsonb");
            b.Property(x => x.CcJson).HasColumnType("jsonb");
            b.Property(x => x.BccJson).HasColumnType("jsonb");
            b.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageAiMetadata>(b =>
        {
            b.ToTable("message_ai_metadata");
            b.HasKey(x => x.MessageId);
            b.Property(x => x.ExtractedJson).HasColumnType("jsonb");
            b.HasOne(x => x.Message)
                .WithOne(x => x.AiMetadata)
                .HasForeignKey<MessageAiMetadata>(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Rule>(b =>
        {
            b.ToTable("rules");
            b.HasKey(x => x.Id);
            b.Property(x => x.ConditionsJson).HasColumnType("jsonb");
            b.Property(x => x.ActionsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<RuleRun>(b =>
        {
            b.ToTable("rule_runs");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.RuleId, x.ExecutedAt });
            b.Property(x => x.ActionsResultJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BackgroundJob>(b =>
        {
            b.ToTable("jobs");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.Status, x.RunAfter });
            b.Property(x => x.PayloadJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<AiProviderProfile>(b =>
        {
            b.ToTable("ai_providers");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.ProviderType).HasMaxLength(48);
            b.Property(x => x.Purpose).HasMaxLength(24);
            b.Property(x => x.BaseUrl).HasMaxLength(512);
            b.Property(x => x.ModelId).HasMaxLength(200);
        });

        modelBuilder.Entity<AiSettings>(b =>
        {
            b.ToTable("ai_settings");
            b.HasKey(x => x.Id);
            b.Property(x => x.PrivacyMode).HasMaxLength(48);
            b.Property(x => x.SensitiveDomainsJson).HasColumnType("jsonb");
            b.Property(x => x.SensitiveKeywordsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<ExtractedRecord>(b =>
        {
            b.ToTable("extracted_records");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.RecordType, x.Status, x.CreatedAt });
            b.HasIndex(x => x.MessageId);
            b.Property(x => x.RecordType).HasMaxLength(32);
            b.Property(x => x.Status).HasMaxLength(24);
            b.Property(x => x.Currency).HasMaxLength(16);
            b.Property(x => x.DataJson).HasColumnType("jsonb");
            b.HasOne(x => x.Message)
                .WithMany()
                .HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailDigest>(b =>
        {
            b.ToTable("digests");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CreatedAt);
            b.Property(x => x.DigestType).HasMaxLength(32);
            b.Property(x => x.IncludedThreadIdsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<ThemeDefinition>(b =>
        {
            b.ToTable("themes");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.Slug).IsUnique();
            b.Property(x => x.Name).HasMaxLength(120);
            b.Property(x => x.Slug).HasMaxLength(120);
            b.Property(x => x.BaseMode).HasMaxLength(16);
            b.Property(x => x.BackgroundMode).HasMaxLength(16);
            b.Property(x => x.TokensJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BackgroundAsset>(b =>
        {
            b.ToTable("background_assets");
            b.HasKey(x => x.Id);
            b.Property(x => x.FileName).HasMaxLength(260);
            b.Property(x => x.StoredFileName).HasMaxLength(260);
            b.Property(x => x.ContentType).HasMaxLength(120);
        });

        modelBuilder.Entity<CanvasScript>(b =>
        {
            b.ToTable("canvas_scripts");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.Slug).IsUnique();
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.Slug).HasMaxLength(150);
        });

        modelBuilder.Entity<UserSettings>(b =>
        {
            b.ToTable("user_settings");
            b.HasKey(x => x.Id);
            b.Property(x => x.RemoteImagePolicy).HasMaxLength(32);
            b.Property(x => x.DefaultBodyFormat).HasMaxLength(16);
            b.Property(x => x.PassphraseHash).HasMaxLength(256);
            b.Property(x => x.InboxLayout).HasMaxLength(24);
            b.Property(x => x.TrustedImageDomainsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<DigestSchedule>(b =>
        {
            b.ToTable("digest_schedules");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.DigestType).HasMaxLength(32);
            b.Property(x => x.WebhookFormat).HasMaxLength(24);
            b.HasIndex(x => new { x.Enabled, x.NextRunAt });
        });

        modelBuilder.Entity<ApiToken>(b =>
        {
            b.ToTable("api_tokens");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.TokenPrefix).HasMaxLength(32);
            b.Property(x => x.TokenHash).HasMaxLength(128);
            b.Property(x => x.Scopes).HasMaxLength(256);
            b.HasIndex(x => x.TokenHash).IsUnique();
        });
    }
}
