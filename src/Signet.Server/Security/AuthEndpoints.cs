using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using Signet.Server.Configuration;

namespace Signet.Server.Security;

public static class AuthEndpoints
{
    public sealed record LoginRequest(string Passphrase);
    public sealed record AuthStatusResponse(bool Authenticated, bool TrustTailscale, string? User);

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapGet("/status", (HttpContext ctx, IOptions<SignetOptions> opts) =>
        {
            var isAuthed = opts.Value.TrustTailscale || (ctx.User.Identity?.IsAuthenticated ?? false);
            return Results.Ok(new AuthStatusResponse(
                isAuthed,
                opts.Value.TrustTailscale,
                isAuthed ? (ctx.User.Identity?.Name ?? "owner") : null));
        }).AllowAnonymous();

        group.MapPost("/login", async (LoginRequest req, HttpContext ctx, IOptions<SignetOptions> opts) =>
        {
            var expected = opts.Value.Passphrase ?? "";
            var provided = req.Passphrase ?? "";

            var expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
            var providedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(provided));

            if (!CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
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

            return Results.Ok(new AuthStatusResponse(true, opts.Value.TrustTailscale, "owner"));
        }).AllowAnonymous();

        group.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new AuthStatusResponse(false, false, null));
        }).AllowAnonymous();
    }
}
