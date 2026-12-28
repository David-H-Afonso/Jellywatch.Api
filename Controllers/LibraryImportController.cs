using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Jellywatch.Api.Controllers;

/// <summary>Seerr and Radarr as sources to complete the library. Administrators only: their keys manage the servers.</summary>
[Route("api/library-import")]
public sealed class LibraryImportController(LibraryImportService import, JellywatchDbContext context) : BaseApiController
{
    [HttpGet("sources")]
    public async Task<ActionResult<IReadOnlyList<LibrarySourceDto>>> Sources(CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken)) return Forbid();
        return Ok(await import.ListAsync(cancellationToken));
    }

    [HttpPut("sources/{kind}")]
    public async Task<ActionResult<LibrarySourceDto>> Connect(string kind, ConnectLibrarySourceDto request, CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken)) return Forbid();
        return ToActionResult(await import.ConnectAsync(kind, request, cancellationToken));
    }

    [HttpDelete("sources/{kind}")]
    public async Task<IActionResult> Disconnect(string kind, CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken)) return Forbid();
        await import.DisconnectAsync(kind, cancellationToken);
        return NoContent();
    }

    [HttpGet("items")]
    public async Task<ActionResult<LibraryImportDto>> Items([FromQuery] int profileId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken)) return Forbid();
        return ToActionResult(await import.CompareAsync(profileId, language?.StartsWith("es", StringComparison.OrdinalIgnoreCase) == true ? "es" : "en", cancellationToken));
    }

    private async Task<bool> IsAdminAsync(CancellationToken cancellationToken) =>
        (await context.Users.FindAsync([CurrentUserId], cancellationToken))?.IsAdmin == true;
}
