using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services;

// Result of assigning one tracked person to (at most) one zone for the current frame.
// BestOverlapRatio is the raw (non-sticky-bonused) overlap ratio against ZoneName, for
// overlay/debugging — it's what actually gets shown on screen, not the bonused score used
// internally to pick the winner. Carries the person's own box coordinates too (not just
// TrackId) so OverlayRenderer can draw the ratio label at the right place without needing a
// second list joined back by TrackId.
public sealed record PersonZoneAssignment(
    int TrackId,
    int BoxLeft,
    int BoxTop,
    int BoxRight,
    int BoxBottom,
    string? ZoneName,
    double BestOverlapRatio,
    IReadOnlyList<PointDefinition> IntersectionPolygon);

// Decides which single zone (if any) each tracked person currently "belongs to", from
// per-zone overlap ratios. Pure logic — no YoloDotNet, no file I/O — but does hold small
// state (previous frame's TrackId -> zone name) between calls, unlike GeometryService.
//
// Two rules on top of raw overlap ratio:
//   1. Winner-take-all: a person can only count toward ONE zone's occupancy per frame — the
//      zone with the highest score — never multiple zones independently. (The bug this
//      replaces: checking each zone against its own threshold independently let one person
//      near a zone boundary count as "present" in two zones at once.)
//   2. Stickiness: a small bonus is added to the zone a track was assigned to last frame,
//      so a score that's genuinely oscillating between two neighboring zones doesn't cause
//      the assignment to flicker frame-to-frame.
public sealed class ZoneAssignmentService
{
    // Initial values — expect to retune both once real footage results are visible. Note
    // MinimumOverlapThreshold's meaning changed along with the ratio's denominator: it's now
    // "fraction of the ZONE's area covered by the person", not "fraction of the person's box
    // inside the zone" — so it may need a different value than before once zones are
    // recalibrated to the new (tighter, torso-area) drawing guidance.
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

    public List<PersonZoneAssignment> AssignPeopleToZones(IReadOnlyList<TrackedPerson> people, IReadOnlyList<ZoneDefinition> zones)
    {
        List<PersonZoneAssignment> assignments = new List<PersonZoneAssignment>(people.Count);
        Dictionary<int, string> currentZoneByTrackId = new Dictionary<int, string>();

        foreach (TrackedPerson person in people)
        {
            _previousZoneByTrackId.TryGetValue(person.TrackId, out string? previousZoneName);

            PersonZoneAssignment assignment = AssignSinglePerson(person, zones, previousZoneName);
            assignments.Add(assignment);

            if (assignment.ZoneName is not null)
                currentZoneByTrackId[person.TrackId] = assignment.ZoneName;
        }

        _previousZoneByTrackId.Clear();

        foreach (KeyValuePair<int, string> entry in currentZoneByTrackId)
            _previousZoneByTrackId[entry.Key] = entry.Value;

        return assignments;
    }

    private PersonZoneAssignment AssignSinglePerson(TrackedPerson person, IReadOnlyList<ZoneDefinition> zones, string? previousZoneName)
    {
        double bestScore = 0;
        string? bestZoneName = null;
        double bestRawRatio = 0;
        IReadOnlyList<PointDefinition> bestIntersectionPolygon = Array.Empty<PointDefinition>();

        foreach (ZoneDefinition zone in zones)
        {
            double zoneArea = _zoneAreaByName[zone.Name];

            GeometryService.OverlapResult overlap = GeometryService.CalculateOverlapRatio(
                person.BoxLeft, person.BoxTop, person.BoxRight, person.BoxBottom, zone.Points, zoneArea);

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

        return new PersonZoneAssignment(
            person.TrackId, person.BoxLeft, person.BoxTop, person.BoxRight, person.BoxBottom,
            assignedZoneName, bestRawRatio, bestIntersectionPolygon);
    }
}
