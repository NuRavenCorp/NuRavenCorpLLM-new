using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.Contracts;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/contracts/share-stream")]
public sealed class ShareStreamContractController : ControllerBase
{
    private readonly IShareStreamContractService _contractService;
    private readonly IConfiguration _configuration;

    public ShareStreamContractController(
        IShareStreamContractService contractService,
        IConfiguration configuration)
    {
        _contractService = contractService;
        _configuration = configuration;
    }

    [HttpPost("offload")]
    [AllowAnonymous]
    public async Task<IActionResult> Offload([FromBody] ShareToStreamOffloadRequest request, CancellationToken ct)
    {
        if (!HasValidContractAccess())
        {
            return Unauthorized(new { message = "Missing or invalid contract authorization." });
        }

        try
        {
            var result = await _contractService.OffloadAsync(request, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private bool HasValidContractAccess()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var configured = (
            _configuration["NuRavenCorpLlm:CrossAppKey"]
            ?? _configuration["CrossApp:ApiKey"]
            ?? _configuration["WISERAVENSHARE_APP_KEY"])
            ?.Trim();

        if (string.IsNullOrWhiteSpace(configured))
        {
            return false;
        }

        if (!Request.Headers.TryGetValue("X-NR-App-Key", out var providedValues))
        {
            return false;
        }

        var provided = providedValues.ToString().Trim();
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var configuredBytes = Encoding.UTF8.GetBytes(configured);
        return CryptographicOperations.FixedTimeEquals(providedBytes, configuredBytes);
    }
}
