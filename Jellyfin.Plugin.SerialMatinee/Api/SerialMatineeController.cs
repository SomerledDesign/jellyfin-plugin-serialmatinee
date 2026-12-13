using System;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SerialMatinee.Api;

/// <summary>Admin-only endpoints used by the config page. Bookmarks are per user; pass userId (32 hex digits) to pick whose.</summary>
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
    public ActionResult GetStatus([FromQuery] Guid? userId) => Ok(_matinee.GetStatus(userId));

    [HttpPost("Rescan")]
    public ActionResult Rescan([FromQuery] Guid? userId)
    {
        _matinee.Rescan("admin");
        return Ok(_matinee.GetStatus(userId));
    }

    [HttpPost("Skip")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Skip([FromQuery] Guid userId)
    {
        return _matinee.Skip(userId, User?.Identity?.Name ?? "admin") ? Ok(_matinee.GetStatus(userId)) : NotFound();
    }

    [HttpPost("Previous")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Previous([FromQuery] Guid userId)
    {
        return _matinee.Previous(userId) ? Ok(_matinee.GetStatus(userId)) : NotFound();
    }

    [HttpPost("Reset")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Reset([FromQuery] Guid userId)
    {
        return _matinee.Reset(userId) ? Ok(_matinee.GetStatus(userId)) : NotFound();
    }

    [HttpPost("Jump")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Jump([FromQuery] Guid userId, [FromQuery] string serial, [FromQuery] string? chapter)
    {
        return _matinee.Jump(userId, serial, chapter) ? Ok(_matinee.GetStatus(userId)) : NotFound();
    }
}
