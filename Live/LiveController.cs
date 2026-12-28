using System.Security.Claims;
using System.Text.Json;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace PhoenicxTorBox.Live;

/// <summary>Live TV API for PHOENIXA: the M3U playlists this signed-in user may watch.</summary>
[ApiController]
[Route("TorviaLive")]
[Authorize]
public class LiveController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly LiveStore _live;

    /// <summary>Initializes a new instance of the <see cref="LiveController"/> class.</summary>
    public LiveController(LiveStore live)
    {
        _live = live;
    }

    /// <summary>The user's playlists (id and name only); an empty list when there are none.</summary>
    [HttpGet("Playlists")]
    public ActionResult Playlists()
    {
        Response.Headers.CacheControl = "no-store";
        return J(new { playlists = MySlots().Select(s => new { id = s.Id, name = s.Name }).ToList() });
    }

    /// <summary>The playlist itself, downloaded by this server.</summary>
    [HttpGet("Playlists/{id}/m3u")]
    public async Task<ActionResult> M3u([FromRoute] string id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var slot = MySlots().FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (slot is null)
        {
            return J(new { error = "This playlist isn't available for your account." }, 404);
        }

        try
        {
            return new FileContentResult(await _live.GetAsync(slot, ct).ConfigureAwait(false), "audio/x-mpegurl");
        }
        catch (LiveException ex)
        {
            return J(new { error = ex.Message }, 502);
        }
    }

    /// <summary>Reads a link and counts its channels (settings page).</summary>
    [HttpPost("Admin/Check")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> Check([FromBody] JsonElement body)
    {
        var url = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String
            ? u.GetString()
            : null;
        try
        {
            return J(new { ok = true, channels = await _live.CheckAsync(url).ConfigureAwait(false) });
        }
        catch (LiveException ex)
        {
            return J(new { ok = false, error = ex.Message });
        }
    }

    private static JsonResult J(object value, int status = 200) => new(value, JsonOpts) { StatusCode = status };

    private List<LiveSlot> MySlots()
    {
        Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var id);
        var cfg = Plugin.Instance!.Configuration;
        return LiveStore.Allowed(cfg, id) ? LiveStore.Slots(cfg) : new List<LiveSlot>();
    }
}
