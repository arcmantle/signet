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

// Optional Tailscale trust bypass when explicitly configured
app.Use(async (ctx, next) =>
{
    var opts = ctx.RequestServices.GetRequiredService<IOptions<SignetOptions>>().Value;
    if (opts.TrustTailscale && !(ctx.User.Identity?.IsAuthenticated ?? false))
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "owner"), new Claim(ClaimTypes.Role, "admin")],
            "TailscaleTrust");
        ctx.User = new ClaimsPrincipal(identity);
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

// Serve compiled TypeScript 7 + Lit PWA from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");

app.Run();
