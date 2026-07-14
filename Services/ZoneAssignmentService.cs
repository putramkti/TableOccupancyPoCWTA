using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services;

// Result of assigning one tracked item (person or chair) to (at most) one zone for the current
// frame. BestOverlapRatio is the raw (non-sticky-bonused) overlap ratio against ZoneName, for
// overlay/debugging — it's what actually gets shown on screen, not the bonused score used
// internally to pick the winner. Carries the item's own box coordinates too (not just
// TrackId) so OverlayRenderer can draw the ratio label at the right place without needing a
// second list joined back by TrackId.
public sealed record ZoneAssignment(
    int TrackId,
    int BoxLeft,
    int BoxTop,
    int BoxRight,
    int BoxBottom,
    string? ZoneName,
    double BestOverlapRatio,
    IReadOnlyList<PointDefinition> IntersectionPolygon);

// Decides which single zone (if any) each tracked item currently "belongs to", from per-zone
// overlap ratios. Generic over ITrackedBox so the exact same overlap/winner-take-all/stickiness
// logic serves both people and chairs — two separate instances (one per detection class), each
// with its own independent sticky-assignment memory, rather than one service that has to know
// about multiple detection types at once. Pure logic — no YoloDotNet, no file I/O — but does
// hold small state (previous frame's TrackId -> zone name) between calls, unlike GeometryService.
//
// Two rules on top of raw overlap ratio:
//   1. Winner-take-all: an item can only count toward ONE zone's occupancy per frame — the
//      zone with the highest score — never multiple zones independently. (The bug this
//      replaces: checking each zone against its own threshold independently let one person
//      near a zone boundary count as "present" in two zones at once.)
//   2. Stickiness: a small bonus is added to the zone a track was assigned to last frame,
//      so a score that's genuinely oscillating between two neighboring zones doesn't cause
//      the assignment to flicker frame-to-frame.
public sealed class ZoneAssignmentService<TTrackedItem> where TTrackedItem : ITrackedBox
{
    // Initial values — expect to retune both once real footage results are visible. Shared by
    // every ZoneAssignmentService<T> instantiation (person, chair, ...) for now; split into a
    // per-class config if person and chair boxes turn out to need different tuning.
    private const double MinimumOverlapThreshold = 0.05;
    private const double StickyBonus = 0.1;

    // Zone polygon areas computed once here (via the Shoelace formula in GeometryService),
    // not recalculated every frame — zones don't change during a run of this console app.
    private readonly Dictionary<string, double> _zoneAreaByName;

    private readonly Dictionary<int, string> _previousZoneByTrackId = new Dictionary<int, string>();

    public ZoneAssignmentService(IReadOnlyList<ZoneDefinition> zones)
    {
        _zoneAreaByName = new Dictionary<string, double>();

        foreach (ZoneDefinition zone in zones)
            _zoneAreaByName[zone.Name] = GeometryService.CalculatePolygonArea(zone.Points);
    }

    public List<ZoneAssignment> AssignItemsToZones(IReadOnlyList<TTrackedItem> items, IReadOnlyList<ZoneDefinition> zones)
    {
        List<ZoneAssignment> assignments = new List<ZoneAssignment>(items.Count);
        Dictionary<int, string> currentZoneByTrackId = new Dictionary<int, string>();

        foreach (TTrackedItem item in items)
        {
            _previousZoneByTrackId.TryGetValue(item.TrackId, out string? previousZoneName);

            ZoneAssignment assignment = AssignSingleItem(item, zones, previousZoneName);
            assignments.Add(assignment);

            if (assignment.ZoneName is not null)
                currentZoneByTrackId[item.TrackId] = assignment.ZoneName;
        }

        _previousZoneByTrackId.Clear();

        foreach (KeyValuePair<int, string> entry in currentZoneByTrackId)
            _previousZoneByTrackId[entry.Key] = entry.Value;

        return assignments;
    }

    private ZoneAssignment AssignSingleItem(TTrackedItem item, IReadOnlyList<ZoneDefinition> zones, string? previousZoneName)
    {
        double bestScore = 0;
        string? bestZoneName = null;
        double bestRawRatio = 0;
        IReadOnlyList<PointDefinition> bestIntersectionPolygon = Array.Empty<PointDefinition>();

        foreach (ZoneDefinition zone in zones)
        {
            double zoneArea = _zoneAreaByName[zone.Name];

            GeometryService.OverlapResult overlap = GeometryService.CalculateOverlapRatio(
                item.BoxLeft, item.BoxTop, item.BoxRight, item.BoxBottom, zone.Points, zoneArea);

            double score = overlap.Ratio;

            if (previousZoneName == zone.Name)
                score += StickyBonus;

            if (score <= bestScore)
                continue;

            bestScore = score;
            bestZoneName = zone.Name;
            bestRawRatio = overlap.Ratio;
            bestIntersectionPolygon = overlap.IntersectionPolygon;
        }

        string? assignedZoneName = bestScore >= MinimumOverlapThreshold ? bestZoneName : null;

        return new ZoneAssignment(
            item.TrackId, item.BoxLeft, item.BoxTop, item.BoxRight, item.BoxBottom,
            assignedZoneName, bestRawRatio, bestIntersectionPolygon);
    }
}
