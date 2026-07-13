using Microsoft.AspNetCore.Mvc;
using System.Threading.Channels;

namespace LunchSpotWebAPI.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MjpegController : ControllerBase
{
    [HttpGet]
    public async Task GetStream()
    {
        Response.StatusCode = 200;
        Response.Headers.Append("Content-Type", "multipart/x-mixed-replace; boundary=--frame");

        // A channel to hold frames for this specific client
        var channel = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(5) { FullMode = BoundedChannelFullMode.DropOldest });

        Action<byte[]> handler = (frameBytes) =>
        {
            channel.Writer.TryWrite(frameBytes);
        };

        // Subscribe to frames received by the SnapshotController
        SnapshotController.OnFrameReceived += handler;

        try
        {
            while (!Request.HttpContext.RequestAborted.IsCancellationRequested)
            {
                var frameBytes = await channel.Reader.ReadAsync(Request.HttpContext.RequestAborted);
                
                var header = $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {frameBytes.Length}\r\n\r\n";
                var headerBytes = System.Text.Encoding.ASCII.GetBytes(header);
                
                await Response.Body.WriteAsync(headerBytes, Request.HttpContext.RequestAborted);
                await Response.Body.WriteAsync(frameBytes, Request.HttpContext.RequestAborted);
                await Response.Body.WriteAsync(new byte[] { 13, 10 }, Request.HttpContext.RequestAborted); // \r\n
                await Response.Body.FlushAsync(Request.HttpContext.RequestAborted);
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected
        }
        finally
        {
            SnapshotController.OnFrameReceived -= handler;
        }
    }
}
