using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SerialMatinee.Api;

/// <summary>Admin-only endpoints used by the config page.</summary>
[ApiController]
[Route("SerialMatinee")]
[Authorize(Policy = Policies.RequiresElevation)]
public class SerialMatineeController : ControllerBase
{
    private readonly MatineeService _matinee;

    public SerialMatineeController(MatineeService matinee)
    {
        _matinee = matinee;
    }

    [HttpGet("Status")]
    public ActionResult GetStatus() => Ok(_matinee.GetStatus());

    [HttpPost("Rescan")]
    public ActionResult Rescan()
    {
        _matinee.Rescan("admin");
        return Ok(_matinee.GetStatus());
    }

    [HttpPost("Skip")]
    public ActionResult Skip()
    {
        _matinee.Skip(User?.Identity?.Name ?? "admin");
        return Ok(_matinee.GetStatus());
    }

    [HttpPost("Previous")]
    public ActionResult Previous()
    {
        _matinee.Previous();
        return Ok(_matinee.GetStatus());
    }

    [HttpPost("Reset")]
    public ActionResult Reset()
    {
        _matinee.Reset();
        return Ok(_matinee.GetStatus());
    }

    [HttpPost("Jump")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Jump([FromQuery] string serial, [FromQuery] string? chapter)
    {
        return _matinee.Jump(serial, chapter) ? Ok(_matinee.GetStatus()) : NotFound();
    }
}
