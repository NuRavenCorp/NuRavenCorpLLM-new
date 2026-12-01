using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly BootstrapLoginOptions _bootstrapLogin;
    private readonly IJwtTokenFactory _tokenFactory;

    public AuthController(
        IOptions<BootstrapLoginOptions> bootstrapLogin,
        IJwtTokenFactory tokenFactory)
    {
        _bootstrapLogin = bootstrapLogin.Value;
        _tokenFactory = tokenFactory;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest? request)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Login payload is required." });
        }

        if ((string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            && !string.IsNullOrWhiteSpace(request.Name))
        {
            var display = request.Name.Trim();
            var devUserId = CreateDeterministicUserId(display.ToLowerInvariant());
            var email = $"{display.ToLowerInvariant()}@dev.neurocentric.local";
            var devToken = _tokenFactory.Create(devUserId, email, display, isAdmin: false);
            return Ok(new
            {
                token = devToken,
                name = display,
                user = new
                {
                    id = devUserId,
                    email,
                    name = display,
                    role = "User"
                }
            });
        }

        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { message = "Email and password are required." });
        }

        var configuredEmails = GetConfiguredAdminEmails(_bootstrapLogin);
        if (configuredEmails.Count == 0 || string.IsNullOrWhiteSpace(_bootstrapLogin.AdminPassword))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Bootstrap login is not configured. Set BootstrapLogin:AdminEmails (or AdminEmail) and BootstrapLogin:AdminPassword."
            });
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var normalizedPassword = request.Password.Trim();

        var matchesEmail = configuredEmails.Contains(normalizedEmail);
        var matchesPassword = SecureEquals(normalizedPassword, _bootstrapLogin.AdminPassword);

        if (!matchesEmail || !matchesPassword)
        {
            return Unauthorized(new { message = "Invalid credentials." });
        }

        var userId = CreateDeterministicUserId(normalizedEmail);

        var token = _tokenFactory.Create(userId, normalizedEmail, "Admin", isAdmin: true);
        return Ok(new
        {
            token,
            name = "Admin",
            user = new
            {
                id = userId,
                email = normalizedEmail,
                name = "Admin",
                role = "Admin"
            }
        });
    }

    private static bool SecureEquals(string provided, string configured)
    {
        var left = Encoding.UTF8.GetBytes(provided);
        var right = Encoding.UTF8.GetBytes(configured);
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static Guid CreateDeterministicUserId(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return new Guid(guidBytes);
    }

    private static HashSet<string> GetConfiguredAdminEmails(BootstrapLoginOptions options)
    {
        var emails = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(options.AdminEmail))
        {
            emails.Add(options.AdminEmail.Trim().ToLowerInvariant());
        }

        foreach (var email in options.AdminEmails)
        {
            if (!string.IsNullOrWhiteSpace(email))
            {
                emails.Add(email.Trim().ToLowerInvariant());
            }
        }

        return emails;
    }

    /// <summary>
    /// Issues a short-lived NuRaven JWT for a cross-app caller (e.g. Voter Alliance, WiseRavenShare).
    /// Caller must supply a valid X-NR-App-Key header matching configured cross-app key
    /// (WISERAVENSHARE_APP_KEY, NuRavenCorpLlm:CrossAppKey, or CrossApp:ApiKey).
    /// The returned token is scoped to a deterministic user ID derived from the source app + caller's
    /// own user ID so each external user gets a consistent, isolated conversation namespace.
    /// </summary>
    [HttpPost("cross-app-token")]
    [AllowAnonymous]
    public IActionResult CrossAppToken(
        [FromHeader(Name = "X-NR-App-Key")] string? appKey,
        [FromHeader(Name = "X-Source-App")] string? sourceApp,
        [FromHeader(Name = "X-Source-User-Id")] string? sourceUserId,
        [FromHeader(Name = "X-Source-Display-Name")] string? sourceDisplayName,
        [FromServices] IConfiguration configuration)
    {
        var configuredKey = (
            configuration["WISERAVENSHARE_APP_KEY"]
            ?? configuration["NuRavenCorpLlm:CrossAppKey"]
            ?? configuration["CrossApp:ApiKey"]
        )?.Trim();
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Cross-app token exchange is not configured on this server." });
        }

        if (string.IsNullOrWhiteSpace(appKey) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(appKey.Trim()),
                Encoding.UTF8.GetBytes(configuredKey)))
        {
            return Unauthorized(new { message = "Invalid or missing X-NR-App-Key." });
        }

        var source = string.IsNullOrWhiteSpace(sourceApp)
            ? "cross-app"
            : sourceApp.Trim().ToLowerInvariant();

        var rawId = string.IsNullOrWhiteSpace(sourceUserId)
            ? $"{source}:anonymous"
            : $"{source}:{sourceUserId.Trim()}";

        var userId = CreateDeterministicUserId(rawId);
        var email = $"{userId:N}@{source}.nr-xapp.internal";
        var displayName = !string.IsNullOrWhiteSpace(sourceDisplayName)
            ? sourceDisplayName.Trim()[..Math.Min(200, sourceDisplayName.Trim().Length)]
            : string.IsNullOrWhiteSpace(sourceUserId)
                ? $"{source}-user"
                : $"{source}:{sourceUserId.Trim()}";

        var token = _tokenFactory.Create(userId, email, displayName, isAdmin: false);
        return Ok(new { token, userId });
    }

    public sealed record LoginRequest(string? Email, string? Password, string? Name);
}
