namespace TableOccupancyPoCWTA.Services;

// Pure dwell-time + hysteresis logic for "is there a chair in this zone" — the chair
// counterpart to OccupancyStateService, but simpler: a single present/absent signal per zone
// rather than per-track dwell timestamps, since chair occupancy of a zone (unlike person
// occupancy) doesn't need to attribute presence to a specific track for logging.
//
// MissingThresholdSeconds is deliberately generous by default: when someone sits down, their
// body usually occludes the chair underneath them from the camera's angle, so chair detection
// legitimately disappears right when the seat becomes occupied. Without a grace period, that
// reads as "chair missing" at exactly the wrong moment. This service keeps the last-known
// "present" state alive through that occlusion window instead of reacting to every frame.
public sealed class ChairPresenceService
{
    private readonly double _presentThresholdSeconds;
    private readonly double _missingThresholdSeconds;
    private readonly Dictionary<string, ZoneChairState> _zoneStates = new Dictionary<string, ZoneChairState>();

    public ChairPresenceService(double presentThresholdSeconds, double missingThresholdSeconds)
    {
        _presentThresholdSeconds = presentThresholdSeconds;
        _missingThresholdSeconds = missingThresholdSeconds;
    }

    // Defaults to "not present" for a zone never seen before — same conservative-until-proven
    // stance OccupancyStateService takes by defaulting new zones to Kosong.
    public bool IsChairPresent(string zoneName)
    {
        return _zoneStates.TryGetValue(zoneName, out ZoneChairState? state) && state.IsPresent;
    }

    // Call once per zone per processed frame with whether a chair is currently assigned to
    // that zone this frame (i.e. any chair's winner-take-all zone assignment resolved to it).
    public void Update(string zoneName, double timestampSeconds, bool chairDetectedThisFrame)
    {
        if (_zoneStates.TryGetValue(zoneName, out ZoneChairState? state) == false)
        {
            state = new ZoneChairState();
            _zoneStates[zoneName] = state;
        }

        if (chairDetectedThisFrame)
        {
            state.AbsentSinceTimestamp = null;

            if (state.PresentSinceTimestamp.HasValue == false)
                state.PresentSinceTimestamp = timestampSeconds;
        }
        else
        {
            state.PresentSinceTimestamp = null;

            if (state.AbsentSinceTimestamp.HasValue == false)
                state.AbsentSinceTimestamp = timestampSeconds;
        }

        if (state.IsPresent == false)
        {
            if (state.PresentSinceTimestamp.HasValue
                && timestampSeconds - state.PresentSinceTimestamp.Value >= _presentThresholdSeconds)
            {
                state.IsPresent = true;
            }
        }
        else if (state.AbsentSinceTimestamp.HasValue
            && timestampSeconds - state.AbsentSinceTimestamp.Value >= _missingThresholdSeconds)
        {
            state.IsPresent = false;
        }
    }

    private sealed class ZoneChairState
    {
        public bool IsPresent { get; set; }

        public double? PresentSinceTimestamp { get; set; }

        public double? AbsentSinceTimestamp { get; set; }
    }
}
