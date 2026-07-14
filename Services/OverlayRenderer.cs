using SkiaSharp;
using TableOccupancyPoCWTA.Models;
using YoloDotNet.Extensions;
using YoloDotNet.Models;

namespace TableOccupancyPoCWTA.Services;

// Draws the live preview overlay. Bounding box + "Id: N, person"/"Id: N, chair" label is
// delegated to YoloDotNet's own Draw() (it already renders TrackingInfo.Id when tracking is
// enabled) — called once per detection class so both show up. Zone polygons/status labels
// support the 3-state ZoneStatus (Terisi/Kosong/TanpaKursi) — plus two debug aids for tuning
// the overlap-ratio thresholds, drawn for people and chairs alike: the winning overlap ratio
// number near each tracked box, and (optionally) the actual clipped intersection polygon.
public sealed class OverlayRenderer
{
    private static readonly string[] ZoneColors =
    [
        "#FF6B6B", "#4ECDC4", "#FFD93D", "#6BCB77", "#4D96FF", "#C780FA"
    ];

    private readonly SKFont _zoneLabelFont;
    private readonly SKPaint _zoneLabelTextPaint;
    private readonly SKFont _ratioLabelFont;
    private readonly SKPaint _ratioLabelTextPaint;
    private readonly SKPaint _ratioLabelBackgroundPaint;
    private readonly SKPaint _intersectionPaint;
    private readonly DetectionDrawingOptions _detectionDrawingOptions;

    public OverlayRenderer()
    {
        _zoneLabelFont = new SKFont(SKTypeface.Default, 20);
        _zoneLabelTextPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

        _ratioLabelFont = new SKFont(SKTypeface.Default, 16);
        _ratioLabelTextPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        _ratioLabelBackgroundPaint = new SKPaint { Color = new SKColor(0, 0, 0, 170), Style = SKPaintStyle.Fill };

        _intersectionPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 90),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _detectionDrawingOptions = new DetectionDrawingOptions
        {
            DrawBoundingBoxes = true,
            DrawLabels = true,
            DrawConfidenceScore = true,
            BorderThickness = 2
        };
    }

    public void DrawFrame(
        SKBitmap frame,
        DetectionResult detections,
        List<ZoneAssignment> personAssignments,
        List<ZoneAssignment> chairAssignments,
        List<ZoneDefinition> zones,
        IReadOnlyDictionary<string, ZoneStatus> zoneStatuses)
    {
        frame.Draw(detections.People, _detectionDrawingOptions);
        frame.Draw(detections.Chairs, _detectionDrawingOptions);

        using SKCanvas canvas = new SKCanvas(frame);

        DrawZones(canvas, zones, zoneStatuses);
        DrawOverlapDebugInfo(canvas, personAssignments, string.Empty);
        DrawOverlapDebugInfo(canvas, chairAssignments, "chair ");
    }

    // Zone polygons are drawn exactly as calibrated (not simplified to an axis-aligned box —
    // the whole point of switching to overlap-ratio clipping was to keep using the precise
    // hand-drawn polygon instead of a coarser shape).
    private void DrawZones(SKCanvas canvas, List<ZoneDefinition> zones, IReadOnlyDictionary<string, ZoneStatus> zoneStatuses)
    {
        for (int zoneIndex = 0; zoneIndex < zones.Count; zoneIndex++)
        {
            ZoneDefinition zone = zones[zoneIndex];
            SKColor zoneColor = SKColor.Parse(ZoneColors[zoneIndex % ZoneColors.Length]);

            DrawZonePolygon(canvas, zone, zoneColor);

            ZoneStatus status = zoneStatuses.TryGetValue(zone.Name, out ZoneStatus foundStatus)
                ? foundStatus
                : ZoneStatus.Kosong;

            DrawZoneLabel(canvas, zone, status, zoneColor);
        }
    }

    private static void DrawZonePolygon(SKCanvas canvas, ZoneDefinition zone, SKColor zoneColor)
    {
        using SKPaint polygonPaint = new SKPaint
        {
            Color = zoneColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3,
            IsAntialias = true
        };

        using SKPath path = BuildPath(zone.Points);
        canvas.DrawPath(path, polygonPaint);
    }

    private void DrawZoneLabel(SKCanvas canvas, ZoneDefinition zone, ZoneStatus status, SKColor zoneColor)
    {
        const float paddingX = 8f;
        const float paddingY = 6f;

        double centroidX = zone.Points.Average(point => point.X);
        double centroidY = zone.Points.Average(point => point.Y);

        string statusText = status switch
        {
            ZoneStatus.Terisi => "TERISI",
            ZoneStatus.TanpaKursi => "TANPA KURSI",
            _ => "KOSONG"
        };
        string label = $"{zone.Name}: {statusText}";

        float textWidth = _zoneLabelFont.MeasureText(label, out SKRect textBounds);
        float labelHeight = -textBounds.Top + (paddingY * 2);
        float labelLeft = (float)centroidX - (textWidth / 2f) - paddingX;
        float labelTop = (float)centroidY - (labelHeight / 2f);

        SKRect labelRect = new SKRect(labelLeft, labelTop, labelLeft + textWidth + (paddingX * 2), labelTop + labelHeight);

        using SKPaint labelBackgroundPaint = new SKPaint { Color = zoneColor.WithAlpha(200), Style = SKPaintStyle.Fill };

        canvas.DrawRect(labelRect, labelBackgroundPaint);
        canvas.DrawText(label, labelLeft + paddingX, labelTop + paddingY - textBounds.Top, SKTextAlign.Left, _zoneLabelFont, _zoneLabelTextPaint);
    }

    // Debug aid for tuning MinimumOverlapThreshold/StickyBonus in ZoneAssignmentService<T>: shows
    // the winning overlap ratio near each tracked item's box, and shades the actual clipped
    // intersection polygon so it's visible exactly which part of the box counted as "in zone".
    // labelPrefix distinguishes chair ratios from person ratios when both are drawn on the same
    // frame (e.g. "chair 0.42" vs plain "0.42").
    private void DrawOverlapDebugInfo(SKCanvas canvas, List<ZoneAssignment> assignments, string labelPrefix)
    {
        const float paddingX = 6f;
        const float paddingY = 4f;

        foreach (ZoneAssignment assignment in assignments)
        {
            if (assignment.IntersectionPolygon.Count >= 3)
            {
                using SKPath intersectionPath = BuildPath(assignment.IntersectionPolygon);
                canvas.DrawPath(intersectionPath, _intersectionPaint);
            }

            string ratioText = $"{labelPrefix}{assignment.BestOverlapRatio:0.00}";
            float textWidth = _ratioLabelFont.MeasureText(ratioText, out SKRect textBounds);
            float labelHeight = -textBounds.Top + (paddingY * 2);

            float labelLeft = assignment.BoxLeft;
            float labelTop = assignment.BoxBottom + 2;

            SKRect labelRect = new SKRect(labelLeft, labelTop, labelLeft + textWidth + (paddingX * 2), labelTop + labelHeight);

            canvas.DrawRect(labelRect, _ratioLabelBackgroundPaint);
            canvas.DrawText(ratioText, labelLeft + paddingX, labelTop + paddingY - textBounds.Top, SKTextAlign.Left, _ratioLabelFont, _ratioLabelTextPaint);
        }
    }

    private static SKPath BuildPath(IReadOnlyList<PointDefinition> points)
    {
        SKPath path = new SKPath();

        for (int i = 0; i < points.Count; i++)
        {
            if (i == 0)
                path.MoveTo((float)points[i].X, (float)points[i].Y);
            else
                path.LineTo((float)points[i].X, (float)points[i].Y);
        }

        path.Close();
        return path;
    }
}
