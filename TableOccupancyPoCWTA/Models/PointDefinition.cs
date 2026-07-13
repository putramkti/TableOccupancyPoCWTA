namespace TableOccupancyPoCWTA.Models;

// Plain (X, Y) coordinate as calibrated by the external zone-drawing tool. Pure data,
// no dependency on YoloDotNet/SkiaSharp types so GeometryService stays fully testable.
public sealed class PointDefinition
{
    public double X { get; set; }

    public double Y { get; set; }
}
