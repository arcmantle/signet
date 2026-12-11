using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signet.Server.AI;
using Signet.Server.Configuration;
using Signet.Server.Data;
using Signet.Server.Endpoints;
using Signet.Server.Providers;
using Signet.Server.Realtime;
using Signet.Server.Security;
using Signet.Server.Services;
using Signet.Server.Storage;
using Signet.Server.Workers;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SignetOptions>(builder.Configuration.GetSection(SignetOptions.SectionName));
var signetOpts = builder.Configuration.GetSection(SignetOptions.SectionName).Get<SignetOptions>() ?? new SignetOptions();

Directory.CreateDirectory(signetOpts.EmlDir);
Directory.CreateDirectory(signetOpts.KeysDir);
Directory.CreateDirectory(signetOpts.BackgroundsDir);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(signetOpts.KeysDir))
    .SetApplicationName("Signet");

builder.Services.AddDbContext<SignetDbContext>(opt =>
{
    var cs = builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is required.");
    opt.UseNpgsql(cs);
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(opt =>
    {
        opt.Cookie.Name = "signet.session";
        opt.Cookie.HttpOnly = true;
        opt.Cookie.SameSite = SameSiteMode.Lax;
        opt.ExpireTimeSpan = TimeSpan.FromDays(30);
        opt.SlidingExpiration = true;
        opt.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddHttpClient("SignetAi", c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddHttpClient("SignetWebhook", c => c.Timeout = TimeSpan.FromSeconds(10));

builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
builder.Services.AddSingleton<IEmlArchiveStore, EmlArchiveStore>();
builder.Services.AddSingleton<EventStreamHub>();
builder.Services.AddSingleton<AccountSyncCoordinator>();
builder.Services.AddScoped<GmailImapSmtpProvider>();
builder.Services.AddScoped<CustomDomainProvider>();
builder.Services.AddScoped<IEmailAccountProvider>(sp => sp.GetRequiredService<GmailImapSmtpProvider>());
builder.Services.AddScoped<IEmailAccountProvider>(sp => sp.GetRequiredService<CustomDomainProvider>());
builder.Services.AddScoped<MessageIngestionService>();
builder.Services.AddScoped<AttachmentExtractorService>();
builder.Services.AddScoped<AiModelRouter>();
builder.Services.AddScoped<EmailTriageService>();
builder.Services.AddScoped<AiDraftAndInsightsService>();
builder.Services.AddScoped<RuleEngineService>();
builder.Services.AddScoped<EmbeddingService>();
builder.Services.AddScoped<EmailSearchAndChatService>();

builder.Services.AddHostedService<AccountSyncWorker>();
builder.Services.AddHostedService<JobQueueWorker>();

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseAuthentication();

// Personal API Token authentication (for external AI agents / MCP / CLI) + optional Tailscale trust bypass
app.Use(async (ctx, next) =>
{
    var authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
    if (!(ctx.User.Identity?.IsAuthenticated ?? false) &&
        authHeader is not null &&
        authHeader.StartsWith("Bearer sig_", StringComparison.Ordinal))
    {
        var rawToken = authHeader["Bearer ".Length..].Trim();
        var tokenHash = AutomationAndMcpEndpoints.HashToken(rawToken);
        var db = ctx.RequestServices.GetRequiredService<SignetDbContext>();
        var token = await db.ApiTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.RevokedAt == null);
        if (token is not null)
        {
            token.LastUsedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, $"token:{token.Name}"),
                    new Claim(ClaimTypes.Role, "api_token"),
                    new Claim("signet_auth_type", "api_token")
                ],
                "ApiToken");
            ctx.User = new ClaimsPrincipal(identity);
        }
    }

    var opts = ctx.RequestServices.GetRequiredService<IOptions<SignetOptions>>().Value;
    if (opts.TrustTailscale && !(ctx.User.Identity?.IsAuthenticated ?? false))
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "owner"), new Claim(ClaimTypes.Role, "admin")],
            "TailscaleTrust");
        ctx.User = new ClaimsPrincipal(identity);
    }

    // Human-only safety guardrail: API tokens can NEVER send emails, delete accounts, or manage tokens
    if (ctx.User.FindFirst("signet_auth_type")?.Value == "api_token")
    {
        var path = ctx.Request.Path.Value ?? "";
        var method = ctx.Request.Method;
        if (path.Equals("/api/messages/send", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/auth/passphrase", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/tokens", StringComparison.OrdinalIgnoreCase) ||
            (path.StartsWith("/api/accounts", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsGet(method)))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "API tokens cannot send emails or modify accounts/tokens (human-only safety guardrail). Create a local draft instead."
            });
            return;
        }
    }

    await next();
});

app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "signet", version = "0.1.0" }))
    .AllowAnonymous();

app.MapAuthEndpoints();

var api = app.MapGroup("/api").RequireAuthorization();
api.MapAccountEndpoints();
api.MapThreadEndpoints();
api.MapMessageEndpoints();
api.MapViewAndTagEndpoints();
api.MapAiEndpoints();
api.MapRuleEndpoints();
api.MapSearchAndChatEndpoints();
app.MapPhase4Endpoints(api);
app.MapThemeEndpoints(api);
api.MapSettingsEndpoints();
app.MapPhase5AutomationAndMcpEndpoints(api);
api.MapSenderEndpoints();

// Serve compiled TypeScript 7 + Lit PWA from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        }
        else if (ctx.File.Name.Equals("canvas-worker.js", StringComparison.OrdinalIgnoreCase))
        {
            // Browser-enforced zero-network CSP for custom background canvas scripts
            ctx.Context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; script-src 'self' blob:; connect-src 'none'; img-src 'none'; media-src 'none'; font-src 'none'; frame-src 'none';";
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        }
    }
});
app.MapFallbackToFile("index.html");

app.Run();
