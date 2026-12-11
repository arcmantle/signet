using Microsoft.EntityFrameworkCore;
using Signet.Server.Data.Entities;

namespace Signet.Server.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");

        await db.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS vector;", ct);
        await db.Database.EnsureCreatedAsync(ct);

        // Full-text search GIN index over messages (subject + sender + body)
        await db.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS idx_messages_fts
            ON messages
            USING GIN (to_tsvector('english', coalesce("Subject", '') || ' ' || coalesce("FromName", '') || ' ' || coalesce("FromAddress", '') || ' ' || coalesce("BodyText", '')));
            """, ct);

        // pgvector chunks table ready for Phase 3 semantic search & RAG
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS message_chunks (
                id uuid PRIMARY KEY,
                message_id uuid NOT NULL REFERENCES messages("Id") ON DELETE CASCADE,
                attachment_id uuid NULL REFERENCES attachments("Id") ON DELETE CASCADE,
                chunk_index int NOT NULL,
                content text NOT NULL,
                embedding_model text NOT NULL,
                embedding vector NULL,
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS idx_message_chunks_message_id ON message_chunks(message_id);
            """, ct);

        // Phase 2 additive tables (safe on existing databases with synced mail)
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS ai_providers (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(150) NOT NULL,
                "ProviderType" varchar(48) NOT NULL,
                "BaseUrl" varchar(512) NOT NULL,
                "ModelId" varchar(200) NOT NULL,
                "EncryptedApiKey" text NULL,
                "IsLocal" boolean NOT NULL DEFAULT false,
                "IsEnabled" boolean NOT NULL DEFAULT true,
                "CreatedAt" timestamptz NOT NULL DEFAULT now(),
                "UpdatedAt" timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE IF NOT EXISTS ai_settings (
                "Id" int PRIMARY KEY,
                "AutoTriageEnabled" boolean NOT NULL DEFAULT true,
                "DefaultTriageProfileId" uuid NULL,
                "SensitiveProfileId" uuid NULL,
                "PrivacyMode" varchar(48) NOT NULL DEFAULT 'skip_sensitive_if_no_local',
                "SensitiveDomainsJson" jsonb NOT NULL DEFAULT '[]'::jsonb,
                "SensitiveKeywordsJson" jsonb NOT NULL DEFAULT '[]'::jsonb,
                "UpdatedAt" timestamptz NOT NULL DEFAULT now()
            );

            CREATE INDEX IF NOT EXISTS idx_threads_ai_priority ON threads("AiPriority");
            CREATE INDEX IF NOT EXISTS idx_threads_ai_category ON threads("AiCategory");

            -- Phase 3 additive columns & search indexes (safe on live databases)
            ALTER TABLE ai_providers ADD COLUMN IF NOT EXISTS "Purpose" varchar(24) NOT NULL DEFAULT 'chat';
            ALTER TABLE ai_settings ADD COLUMN IF NOT EXISTS "AutoEmbedEnabled" boolean NOT NULL DEFAULT true;
            ALTER TABLE ai_settings ADD COLUMN IF NOT EXISTS "EmbeddingProfileId" uuid NULL;
            ALTER TABLE message_chunks ADD COLUMN IF NOT EXISTS embedding_dim int NULL;

            CREATE INDEX IF NOT EXISTS idx_message_chunks_fts
                ON message_chunks USING GIN (to_tsvector('english', content));
            CREATE INDEX IF NOT EXISTS idx_message_chunks_model_dim
                ON message_chunks(embedding_model, embedding_dim);
            CREATE INDEX IF NOT EXISTS idx_attachments_extracted_fts
                ON attachments USING GIN (to_tsvector('english', coalesce("ExtractedText", '')));

            -- Phase 4 additive tables (structured extraction & automated digests)
            CREATE TABLE IF NOT EXISTS extracted_records (
                "Id" uuid PRIMARY KEY,
                "MessageId" uuid NOT NULL REFERENCES messages("Id") ON DELETE CASCADE,
                "ThreadId" uuid NOT NULL,
                "RecordType" varchar(32) NOT NULL,
                "Title" text NOT NULL,
                "VendorOrParty" text NOT NULL DEFAULT '',
                "Amount" numeric NULL,
                "Currency" varchar(16) NULL,
                "DueOrEventDate" timestamptz NULL,
                "Status" varchar(24) NOT NULL DEFAULT 'open',
                "DataJson" jsonb NOT NULL DEFAULT '{{}}'::jsonb,
                "ModelUsed" text NOT NULL DEFAULT '',
                "CreatedAt" timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS idx_extracted_records_type_status
                ON extracted_records("RecordType", "Status", "CreatedAt" DESC);
            CREATE INDEX IF NOT EXISTS idx_extracted_records_message
                ON extracted_records("MessageId");

            CREATE TABLE IF NOT EXISTS digests (
                "Id" uuid PRIMARY KEY,
                "Title" text NOT NULL,
                "DigestType" varchar(32) NOT NULL,
                "WindowHours" int NOT NULL DEFAULT 24,
                "MessageCount" int NOT NULL DEFAULT 0,
                "MarkdownContent" text NOT NULL,
                "IncludedThreadIdsJson" jsonb NOT NULL DEFAULT '[]'::jsonb,
                "ModelUsed" text NOT NULL DEFAULT '',
                "CreatedAt" timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS idx_digests_created ON digests("CreatedAt" DESC);

            -- Theming, background image assets & animated canvas scripts (100% additive)
            CREATE TABLE IF NOT EXISTS background_assets (
                "Id" uuid PRIMARY KEY,
                "FileName" varchar(260) NOT NULL,
                "StoredFileName" varchar(260) NOT NULL,
                "ContentType" varchar(120) NOT NULL,
                "SizeBytes" bigint NOT NULL DEFAULT 0,
                "CreatedAt" timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE IF NOT EXISTS canvas_scripts (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(150) NOT NULL,
                "Slug" varchar(150) NOT NULL UNIQUE,
                "Description" text NOT NULL DEFAULT '',
                "SourceTs" text NOT NULL,
                "IsSystem" boolean NOT NULL DEFAULT false,
                "CreatedAt" timestamptz NOT NULL DEFAULT now(),
                "UpdatedAt" timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE IF NOT EXISTS themes (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(120) NOT NULL,
                "Slug" varchar(120) NOT NULL UNIQUE,
                "BaseMode" varchar(16) NOT NULL DEFAULT 'dark',
                "IsSystem" boolean NOT NULL DEFAULT false,
                "IsActive" boolean NOT NULL DEFAULT false,
                "TokensJson" jsonb NOT NULL DEFAULT '{{}}'::jsonb,
                "BackgroundMode" varchar(16) NOT NULL DEFAULT 'none',
                "BackgroundImageId" uuid NULL,
                "CanvasScriptId" uuid NULL,
                "BackgroundOpacity" double precision NOT NULL DEFAULT 0.85,
                "BackgroundBlurPx" int NOT NULL DEFAULT 0,
                "SurfaceOpacity" double precision NOT NULL DEFAULT 0.88,
                "SurfaceBlurPx" int NOT NULL DEFAULT 14,
                "CreatedAt" timestamptz NOT NULL DEFAULT now(),
                "UpdatedAt" timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE IF NOT EXISTS user_settings (
                "Id" int PRIMARY KEY,
                "RemoteImagePolicy" varchar(32) NOT NULL DEFAULT 'block',
                "TrustedImageDomainsJson" jsonb NOT NULL DEFAULT '[]'::jsonb,
                "DefaultBodyFormat" varchar(16) NOT NULL DEFAULT 'html',
                "MarkReadOnOpen" boolean NOT NULL DEFAULT true,
                "KeyboardShortcutsEnabled" boolean NOT NULL DEFAULT true,
                "ShowAiSummariesInList" boolean NOT NULL DEFAULT true,
                "CompactListDensity" boolean NOT NULL DEFAULT false,
                "UpdatedAt" timestamptz NOT NULL DEFAULT now()
            );

            -- Phase 5 additive columns & tables (snooze, digest schedules, API tokens/MCP, inbox layouts, in-app passphrase)
            ALTER TABLE user_settings ADD COLUMN IF NOT EXISTS "InboxLayout" varchar(24) NOT NULL DEFAULT 'split-right';
            ALTER TABLE user_settings ADD COLUMN IF NOT EXISTS "PassphraseHash" varchar(256) NULL;
            ALTER TABLE threads ADD COLUMN IF NOT EXISTS "SnoozedUntil" timestamptz NULL;
            CREATE INDEX IF NOT EXISTS idx_threads_snoozed ON threads("SnoozedUntil") WHERE "SnoozedUntil" IS NOT NULL;
            CREATE INDEX IF NOT EXISTS idx_messages_from_address ON messages(lower("FromAddress"));

            CREATE TABLE IF NOT EXISTS digest_schedules (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(150) NOT NULL,
                "DigestType" varchar(32) NOT NULL DEFAULT 'daily_briefing',
                "WindowHours" int NOT NULL DEFAULT 24,
                "IntervalHours" int NOT NULL DEFAULT 24,
                "WebhookUrl" text NOT NULL DEFAULT '',
                "WebhookFormat" varchar(24) NOT NULL DEFAULT 'generic',
                "Enabled" boolean NOT NULL DEFAULT true,
                "NextRunAt" timestamptz NOT NULL DEFAULT now(),
                "LastRunAt" timestamptz NULL,
                "LastStatus" text NULL,
                "CreatedAt" timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS idx_digest_schedules_due ON digest_schedules("Enabled", "NextRunAt");

            CREATE TABLE IF NOT EXISTS api_tokens (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(150) NOT NULL,
                "TokenPrefix" varchar(32) NOT NULL,
                "TokenHash" varchar(128) NOT NULL UNIQUE,
                "Scopes" varchar(256) NOT NULL DEFAULT 'read,search,draft',
                "CreatedAt" timestamptz NOT NULL DEFAULT now(),
                "LastUsedAt" timestamptz NULL,
                "RevokedAt" timestamptz NULL
            );
            """, ct);

        if (!await db.UserSettings.AnyAsync(ct))
        {
            db.UserSettings.Add(new UserSettings { Id = 1 });
            await db.SaveChangesAsync(ct);
        }

        await SeedThemesAndScriptsAsync(db, ct);

        if (!await db.AiSettings.AnyAsync(ct))
        {
            db.AiSettings.Add(new AiSettings
            {
                Id = 1,
                AutoTriageEnabled = true,
                PrivacyMode = "skip_sensitive_if_no_local",
                SensitiveDomainsJson = """["bank","paypal.com","stripe.com","irs.gov","skatteetaten.no","dnb.no","nordea.no","helsenorge.no","vipps.no"]""",
                SensitiveKeywordsJson = """["verification code","one-time password","2fa","otp","password reset","reset your password","bank statement","tax return","prescription","medical record","bankid"]"""
            });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Tags.AnyAsync(ct))
        {
            db.Tags.AddRange(
                new Tag { Name = "Important", Slug = "important", Color = "#ef4444", IsSystem = true },
                new Tag { Name = "Personal", Slug = "personal", Color = "#3b82f6", IsSystem = true },
                new Tag { Name = "Receipts", Slug = "receipts", Color = "#10b981", IsSystem = true },
                new Tag { Name = "Newsletters", Slug = "newsletters", Color = "#f59e0b", IsSystem = true },
                new Tag { Name = "Notifications", Slug = "notifications", Color = "#8b5cf6", IsSystem = true }
            );
            await db.SaveChangesAsync(ct);
        }

        if (!await db.SavedViews.AnyAsync(ct))
        {
            db.SavedViews.AddRange(
                new SavedView { Name = "Inbox", Slug = "inbox", Icon = "inbox", FilterJson = """{"archived":false,"trashed":false}""", SortOrder = 1, IsSystem = true },
                new SavedView { Name = "Unread", Slug = "unread", Icon = "unread", FilterJson = """{"unreadOnly":true,"trashed":false}""", SortOrder = 2, IsSystem = true },
                new SavedView { Name = "Starred", Slug = "starred", Icon = "star", FilterJson = """{"starredOnly":true,"trashed":false}""", SortOrder = 3, IsSystem = true },
                new SavedView { Name = "Sent", Slug = "sent", Icon = "send", FilterJson = """{"direction":"outbound","trashed":false}""", SortOrder = 4, IsSystem = true },
                new SavedView { Name = "Archive", Slug = "archive", Icon = "archive", FilterJson = """{"archived":true,"trashed":false}""", SortOrder = 5, IsSystem = true },
                new SavedView { Name = "Trash", Slug = "trash", Icon = "trash", FilterJson = """{"trashed":true}""", SortOrder = 6, IsSystem = true }
            );
            await db.SaveChangesAsync(ct);
        }

        if (!await db.SavedViews.AnyAsync(v => v.Slug == "snoozed", ct))
        {
            db.SavedViews.Add(new SavedView
            {
                Name = "Snoozed",
                Slug = "snoozed",
                Icon = "snooze",
                FilterJson = """{"snoozedOnly":true,"trashed":false}""",
                SortOrder = 3,
                IsSystem = true
            });
            await db.SaveChangesAsync(ct);
        }

        logger.LogInformation("Signet database initialized (PostgreSQL + pgvector + FTS).");
    }

    private static async Task SeedThemesAndScriptsAsync(SignetDbContext db, CancellationToken ct)
    {
        if (!await db.CanvasScripts.AnyAsync(ct))
        {
            db.CanvasScripts.AddRange(
                new CanvasScript
                {
                    Name = "Aurora Drift",
                    Slug = "aurora-drift",
                    Description = "Luminous slow-drifting aurora orbs tinted by the active theme accent.",
                    IsSystem = true,
                    SourceTs = """
                        // Signet Canvas Animation Script (TypeScript)
                        // Export `render(frame)` and optionally `setup(api)`.

                        interface Orb {
                          x: number;
                          y: number;
                          vx: number;
                          vy: number;
                          radius: number;
                          hueShift: number;
                        }

                        const orbs: Orb[] = [];

                        export function setup(api: SignetCanvasSetupApi): void {
                          orbs.length = 0;
                          for (let i = 0; i < 6; i++) {
                            orbs.push({
                              x: Math.random() * api.width,
                              y: Math.random() * api.height,
                              vx: (Math.random() - 0.5) * 28,
                              vy: (Math.random() - 0.5) * 24,
                              radius: Math.max(api.width, api.height) * (0.22 + Math.random() * 0.16),
                              hueShift: i * 42,
                            });
                          }
                        }

                        export function render(frame: SignetCanvasFrame): void {
                          const { ctx, width, height, dt, theme, pointer } = frame;
                          ctx.clearRect(0, 0, width, height);

                          const accent = theme.accent || '#9b1c2e';
                          const isDark = theme.baseMode === 'dark';
                          ctx.globalCompositeOperation = isDark ? 'lighter' : 'multiply';

                          for (let i = 0; i < orbs.length; i++) {
                            const o = orbs[i];
                            o.x += o.vx * dt;
                            o.y += o.vy * dt;

                            if (pointer.active) {
                              o.x += (pointer.x - o.x) * 0.08 * dt;
                              o.y += (pointer.y - o.y) * 0.08 * dt;
                            }

                            if (o.x < -o.radius) o.x = width + o.radius;
                            if (o.x > width + o.radius) o.x = -o.radius;
                            if (o.y < -o.radius) o.y = height + o.radius;
                            if (o.y > height + o.radius) o.y = -o.radius;

                            const grad = ctx.createRadialGradient(o.x, o.y, 0, o.x, o.y, o.radius);
                            if (i % 2 === 0) {
                              grad.addColorStop(0, isDark ? `${accent}44` : `${accent}26`);
                              grad.addColorStop(1, 'transparent');
                            } else {
                              const secondary = isDark ? '#6366f138' : '#3b82f620';
                              grad.addColorStop(0, secondary);
                              grad.addColorStop(1, 'transparent');
                            }

                            ctx.fillStyle = grad;
                            ctx.beginPath();
                            ctx.arc(o.x, o.y, o.radius, 0, Math.PI * 2);
                            ctx.fill();
                          }

                          ctx.globalCompositeOperation = 'source-over';
                        }
                        """
                },
                new CanvasScript
                {
                    Name = "Constellation Mesh",
                    Slug = "constellation-mesh",
                    Description = "Interactive floating particle constellation that responds subtly to pointer motion.",
                    IsSystem = true,
                    SourceTs = """
                        // Signet Canvas Animation Script (TypeScript)
                        interface Star {
                          x: number;
                          y: number;
                          vx: number;
                          vy: number;
                          size: number;
                        }

                        const stars: Star[] = [];

                        export function setup(api: SignetCanvasSetupApi): void {
                          stars.length = 0;
                          const count = Math.min(95, Math.max(40, Math.floor((api.width * api.height) / 18000)));
                          for (let i = 0; i < count; i++) {
                            stars.push({
                              x: Math.random() * api.width,
                              y: Math.random() * api.height,
                              vx: (Math.random() - 0.5) * 22,
                              vy: (Math.random() - 0.5) * 22,
                              size: 1.2 + Math.random() * 1.8,
                            });
                          }
                        }

                        export function render(frame: SignetCanvasFrame): void {
                          const { ctx, width, height, dt, theme, pointer } = frame;
                          ctx.clearRect(0, 0, width, height);

                          const accent = theme.accent || '#9b1c2e';
                          const isDark = theme.baseMode === 'dark';
                          const dotColor = isDark ? 'rgba(241,245,249,0.55)' : 'rgba(15,23,42,0.35)';
                          const maxDist = 145;

                          for (const s of stars) {
                            s.x += s.vx * dt;
                            s.y += s.vy * dt;
                            if (s.x < 0 || s.x > width) s.vx *= -1;
                            if (s.y < 0 || s.y > height) s.vy *= -1;
                          }

                          for (let i = 0; i < stars.length; i++) {
                            const a = stars[i];
                            for (let j = i + 1; j < stars.length; j++) {
                              const b = stars[j];
                              const d = Math.hypot(a.x - b.x, a.y - b.y);
                              if (d < maxDist) {
                                ctx.strokeStyle = isDark
                                  ? `rgba(148,163,184,${(1 - d / maxDist) * 0.25})`
                                  : `rgba(100,116,139,${(1 - d / maxDist) * 0.2})`;
                                ctx.lineWidth = 1;
                                ctx.beginPath();
                                ctx.moveTo(a.x, a.y);
                                ctx.lineTo(b.x, b.y);
                                ctx.stroke();
                              }
                            }

                            if (pointer.active) {
                              const pd = Math.hypot(a.x - pointer.x, a.y - pointer.y);
                              if (pd < 180) {
                                ctx.strokeStyle = accent;
                                ctx.globalAlpha = (1 - pd / 180) * 0.55;
                                ctx.beginPath();
                                ctx.moveTo(a.x, a.y);
                                ctx.lineTo(pointer.x, pointer.y);
                                ctx.stroke();
                                ctx.globalAlpha = 1;
                              }
                            }

                            ctx.fillStyle = dotColor;
                            ctx.beginPath();
                            ctx.arc(a.x, a.y, a.size, 0, Math.PI * 2);
                            ctx.fill();
                          }
                        }
                        """
                }
            );
            await db.SaveChangesAsync(ct);
        }

        const string darkTokensJson = """
            {
              "--bg-canvas": "#0b0e14",
              "--bg-surface": "#121721",
              "--bg-elevated": "#181f2c",
              "--bg-hover": "#1f2939",
              "--bg-active": "#242f42",
              "--border-subtle": "rgba(255, 255, 255, 0.08)",
              "--border-strong": "rgba(255, 255, 255, 0.16)",
              "--text-primary": "#f1f5f9",
              "--text-secondary": "#94a3b8",
              "--text-muted": "#64748b",
              "--accent": "#9b1c2e",
              "--accent-soft": "rgba(155, 28, 46, 0.20)",
              "--accent-hover": "#b82338",
              "--accent-gold": "#d4af5a",
              "--accent-gold-soft": "rgba(212, 175, 90, 0.16)",
              "--success": "#10b981",
              "--warning": "#f59e0b",
              "--danger": "#ef4444"
            }
            """;

        const string lightTokensJson = """
            {
              "--bg-canvas": "#f6f5f2",
              "--bg-surface": "#ffffff",
              "--bg-elevated": "#f1efe9",
              "--bg-hover": "#eae7df",
              "--bg-active": "#e2ded4",
              "--border-subtle": "rgba(15, 23, 42, 0.09)",
              "--border-strong": "rgba(15, 23, 42, 0.18)",
              "--text-primary": "#111827",
              "--text-secondary": "#475569",
              "--text-muted": "#64748b",
              "--accent": "#881527",
              "--accent-soft": "rgba(136, 21, 39, 0.12)",
              "--accent-hover": "#a61d32",
              "--accent-gold": "#a67c2e",
              "--accent-gold-soft": "rgba(166, 124, 46, 0.14)",
              "--success": "#059669",
              "--warning": "#d97706",
              "--danger": "#dc2626"
            }
            """;

        if (!await db.Themes.AnyAsync(ct))
        {
            db.Themes.AddRange(
                new ThemeDefinition
                {
                    Name = "Obsidian Dark",
                    Slug = "dark",
                    BaseMode = "dark",
                    IsSystem = true,
                    IsActive = true,
                    BackgroundMode = "none",
                    BackgroundOpacity = 0.85,
                    BackgroundBlurPx = 0,
                    SurfaceOpacity = 0.86,
                    SurfaceBlurPx = 14,
                    TokensJson = darkTokensJson
                },
                new ThemeDefinition
                {
                    Name = "Archival Light",
                    Slug = "light",
                    BaseMode = "light",
                    IsSystem = true,
                    IsActive = false,
                    BackgroundMode = "none",
                    BackgroundOpacity = 0.75,
                    BackgroundBlurPx = 0,
                    SurfaceOpacity = 0.88,
                    SurfaceBlurPx = 14,
                    TokensJson = lightTokensJson
                }
            );
            await db.SaveChangesAsync(ct);
        }
        else
        {
            // Keep clean Obsidian Dark / Archival Light surfaces while applying the blood-burgundy + gold accent
            var systemThemes = await db.Themes.Where(t => t.IsSystem).ToListAsync(ct);
            var changed = false;
            foreach (var t in systemThemes)
            {
                if (t.Slug == "dark" &&
                    (t.TokensJson.Contains("#e11d48", StringComparison.OrdinalIgnoreCase) ||
                     t.TokensJson.Contains("#0c0a0d", StringComparison.OrdinalIgnoreCase)))
                {
                    t.Name = "Obsidian Dark";
                    t.TokensJson = darkTokensJson;
                    t.UpdatedAt = DateTimeOffset.UtcNow;
                    changed = true;
                }
                else if (t.Slug == "light" &&
                    (t.TokensJson.Contains("#be123c", StringComparison.OrdinalIgnoreCase) ||
                     t.TokensJson.Contains("#f7f4ee", StringComparison.OrdinalIgnoreCase)))
                {
                    t.Name = "Archival Light";
                    t.TokensJson = lightTokensJson;
                    t.UpdatedAt = DateTimeOffset.UtcNow;
                    changed = true;
                }
            }
            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
