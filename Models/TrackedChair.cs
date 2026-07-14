using SkiaSharp;
using YoloDotNet.Models;

namespace TableOccupancyPoCWTA.Models;

// Decoupled projection of a tracked YoloDotNet ObjectDetection for the "chair" class — the
// chair counterpart to TrackedPerson. Fed through the same GeometryService overlap-ratio +
// ZoneAssignmentService<T> winner-take-all pipeline as people, via ITrackedBox, but tracked
// with its own SortTracker instance (see DetectionService) so chair track IDs never collide
// with person track IDs.
public sealed class TrackedChair : ITrackedBox
{
    public int TrackId { get; init; }

    public double Confidence { get; init; }

    public int BoxLeft { get; init; }

    public int BoxTop { get; init; }

    public int BoxRight { get; init; }

    public int BoxBottom { get; init; }

    public static TrackedChair FromDetection(ObjectDetection detection)
    {
        SKRectI box = detection.BoundingBox;

        return new TrackedChair
        {
            TrackId = detection.Id ?? -1,
            Confidence = detection.Confidence,
            BoxLeft = box.Left,
            BoxTop = box.Top,
            BoxRight = box.Right,
            BoxBottom = box.Bottom
        };
    }
}
