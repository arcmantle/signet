using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signet.Server.Configuration;
using Signet.Server.Data;
using Signet.Server.Endpoints;

namespace Signet.Server.Security;

public static class AuthEndpoints
{
    public sealed record LoginRequest(string Passphrase);
    public sealed record ChangePassphraseRequest(string CurrentPassphrase, string NewPassphrase);
    public sealed record AuthStatusResponse(bool Authenticated, bool TrustTailscale, string? User, bool HasCustomPassphrase = false);

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapGet("/status", async (HttpContext ctx, IOptions<SignetOptions> opts, SignetDbContext db, CancellationToken ct) =>
        {
            var isAuthed = opts.Value.TrustTailscale || (ctx.User.Identity?.IsAuthenticated ?? false);
            var hasCustom = await db.UserSettings
                .AsNoTracking()
                .Where(x => x.Id == 1)
                .Select(x => !string.IsNullOrEmpty(x.PassphraseHash))
                .FirstOrDefaultAsync(ct);

            return Results.Ok(new AuthStatusResponse(
                isAuthed,
                opts.Value.TrustTailscale,
                isAuthed ? (ctx.User.Identity?.Name ?? "owner") : null,
                hasCustom));
        }).AllowAnonymous();

        group.MapPost("/login", async (LoginRequest req, HttpContext ctx, IOptions<SignetOptions> opts, SignetDbContext db, CancellationToken ct) =>
        {
            var storedHash = await db.UserSettings
                .AsNoTracking()
                .Where(x => x.Id == 1)
                .Select(x => x.PassphraseHash)
                .FirstOrDefaultAsync(ct);

            if (!PassphraseHasher.Verify(req.Passphrase, storedHash, opts.Value.Passphrase))
            {
                return Results.Unauthorized();
            }

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, "owner"),
                new Claim(ClaimTypes.Role, "admin")
            };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            await ctx.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
                });

            return Results.Ok(new AuthStatusResponse(true, opts.Value.TrustTailscale, "owner", !string.IsNullOrWhiteSpace(storedHash)));
        }).AllowAnonymous();

        group.MapPost("/passphrase", async (
            ChangePassphraseRequest req,
            HttpContext ctx,
            IOptions<SignetOptions> opts,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            if (ctx.User.FindFirst("signet_auth_type")?.Value == "api_token")
            {
                return Results.Json(
                    new { error = "API tokens cannot change the owner passphrase." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var current = req.CurrentPassphrase ?? "";
            var next = req.NewPassphrase ?? "";

            if (string.IsNullOrWhiteSpace(next) || next.Length < 8)
            {
                return Results.BadRequest(new { error = "New passphrase must be at least 8 characters long." });
            }

            if (next.Length > 256)
            {
                return Results.BadRequest(new { error = "New passphrase must be 256 characters or fewer." });
            }

            var settings = await SettingsEndpoints.GetOrCreateAsync(db, ct);

            if (!PassphraseHasher.Verify(current, settings.PassphraseHash, opts.Value.Passphrase))
            {
                return Results.BadRequest(new { error = "Current passphrase is incorrect." });
            }

            settings.PassphraseHash = PassphraseHasher.Hash(next);
            settings.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            return Results.Ok(new { changed = true, hasCustomPassphrase = true });
        }).RequireAuthorization();

        group.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new AuthStatusResponse(false, false, null));
        }).AllowAnonymous();
    }
}
