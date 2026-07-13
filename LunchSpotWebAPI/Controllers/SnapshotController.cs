using Microsoft.AspNetCore.Mvc;

namespace LunchSpotWebAPI.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SnapshotController : ControllerBase
{
    public static event Action<byte[]>? OnFrameReceived;
    private static byte[]? _latestSnapshot;
    private static readonly object _lock = new object();

    [HttpGet]
    public IActionResult GetSnapshot()
    {
        byte[]? snapshot;
        lock (_lock)
        {
            snapshot = _latestSnapshot;
        }

        if (snapshot == null)
        {
            return NotFound("No snapshot available yet.");
        }

        return File(snapshot, "image/jpeg");
    }

    [HttpPost]
    public async Task<IActionResult> PostSnapshot()
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms);
        
        var bytes = ms.ToArray();
        if (bytes.Length == 0)
        {
            return BadRequest("Empty body.");
        }

        lock (_lock)
        {
            _latestSnapshot = bytes;
        }

        OnFrameReceived?.Invoke(bytes);

        return Ok();
    }
}
