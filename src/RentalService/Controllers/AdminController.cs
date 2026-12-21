using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RentalService.Models;
using RentalService.Services;

namespace RentalService.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Roles = "Admin")]
[Produces("application/json")]
public sealed class AdminController : ControllerBase
{
    private readonly RentalStore _store;
    private readonly CreditsGateway _creditsGateway;

    public AdminController(RentalStore store, CreditsGateway creditsGateway)
    {
        _store = store;
        _creditsGateway = creditsGateway;
    }

    /// <summary>Reset both Service B credits store and Service A rental store to seed state (Admin only).</summary>
    [HttpPost("reset")]
    [ProducesResponseType(typeof(ResetResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        // Fail-closed: reset Service B first.
        var resetOutcome = await _creditsGateway.ResetStoreAsync(ct);
        if (!resetOutcome.IsSuccess || resetOutcome.Value is null)
        {
            return StatusCode(
                resetOutcome.HttpStatusCode,
                new ErrorResponse(resetOutcome.ErrorCode, resetOutcome.Message, resetOutcome.HttpStatusCode));
        }

        _store.Clear();

        var resources = resetOutcome.Value.Resources
            .OrderBy(r => r.ResourceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.ResourceId, r => r.Capacity);

        return Ok(new ResetResponse(true, resetOutcome.Value.Message, resources));
    }
}
