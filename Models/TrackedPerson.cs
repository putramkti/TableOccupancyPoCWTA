using SkiaSharp;
using YoloDotNet.Models;

namespace TableOccupancyPoCWTA.Models;

// Decoupled projection of a tracked YoloDotNet ObjectDetection: only the plain data that
// GeometryService/ZoneAssignmentService need, so those services never reference YoloDotNet
// types directly.
//
// No foot-point field here (unlike the original point-in-polygon approach in 4-TableOccupancyPoC):
// for a person sitting at a table, the lower body/legs are occluded by the table itself from
// the camera's angle, so the detected bounding box only extends to roughly the torso — the
// "foot point" derived from that box's bottom edge is an occlusion artifact, not the person's
// real floor position, and lands inconsistently relative to the floor-space zone polygon.
// That's why this project uses whole-box overlap-ratio against the zone instead (see
// GeometryService.CalculateOverlapRatio) — BoxLeft/Top/Right/Bottom below are what feed that.
public sealed class TrackedPerson : ITrackedBox
{
    public int TrackId { get; init; }

    public double Confidence { get; init; }

    public int BoxLeft { get; init; }

    public int BoxTop { get; init; }

    public int BoxRight { get; init; }

    public int BoxBottom { get; init; }

    public static TrackedPerson FromDetection(ObjectDetection detection)
    {
        // Called after PersonDetectorService.DetectAndTrack() has already run .Track() on the
        // detections, so detection.Id (track identity) is populated here. The box coordinates
        // themselves are still this frame's raw YOLO detection, not a Kalman-smoothed
        // position — YoloDotNet's SortTracker keeps Kalman state internally for cost-matching
        // during association only; it doesn't expose a smoothed/predicted bounding box via its
        // public API for consumers to read. So "use the tracked box" in practice means "use
        // the box now that it's been associated with a stable TrackId", not "use a smoothed
        // box" — there's currently no public API to get the latter from YoloDotNet directly.
        SKRectI box = detection.BoundingBox;

        return new TrackedPerson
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
