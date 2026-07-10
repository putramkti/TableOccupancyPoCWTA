using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services;

// Emitted only on the frame where a zone's status actually flips, so callers can log
// transitions instead of spamming every frame.
public sealed record OccupancyTransition(
    string ZoneName,
    ZoneStatus PreviousStatus,
    ZoneStatus NewStatus,
    double TimestampSeconds,
    int? TriggeringTrackId);

// Pure dwell-time + hysteresis logic — no YoloDotNet, no file I/O. Timestamps must be
// video-timeline seconds (frameIndex / fps), not wall-clock time, since video is processed
// faster than real-time playback.
public sealed class OccupancyStateService
{
    private readonly double _enterThresholdSeconds;
    private readonly double _exitThresholdSeconds;
    private readonly Dictionary<string, ZoneRuntimeState> _zoneStates = new Dictionary<string, ZoneRuntimeState>();

    public OccupancyStateService(double enterThresholdSeconds, double exitThresholdSeconds)
    {
        _enterThresholdSeconds = enterThresholdSeconds;
        _exitThresholdSeconds = exitThresholdSeconds;
    }

    public ZoneStatus GetStatus(string zoneName)
    {
        return _zoneStates.TryGetValue(zoneName, out ZoneRuntimeState? existingState)
            ? existingState.Status
            : ZoneStatus.Kosong;
    }

    // Call once per zone per processed frame with the set of track IDs whose foot point
    // currently falls inside that zone. Returns a transition only on the frame the status
    // actually flips; otherwise null.
    public OccupancyTransition? Update(string zoneName, double timestampSeconds, IReadOnlyCollection<int> trackIdsInZone)
    {
        if (_zoneStates.TryGetValue(zoneName, out ZoneRuntimeState? state) == false)
        {
            state = new ZoneRuntimeState();
            _zoneStates[zoneName] = state;
        }

        ForgetTracksNoLongerInZone(state, trackIdsInZone);
        StartTrackingNewlySeenTracks(state, trackIdsInZone, timestampSeconds);

        bool anyoneInZone = trackIdsInZone.Count > 0;

        if (anyoneInZone)
        {
            state.EmptySinceTimestamp = null;
        }
        else if (state.EmptySinceTimestamp.HasValue == false)
        {
            state.EmptySinceTimestamp = timestampSeconds;
        }

        return state.Status == ZoneStatus.Kosong
            ? TryEnterOccupied(zoneName, state, timestampSeconds)
            : TryExitOccupied(zoneName, state, timestampSeconds, anyoneInZone);
    }

    private static void ForgetTracksNoLongerInZone(ZoneRuntimeState state, IReadOnlyCollection<int> trackIdsInZone)
    {
        List<int> trackIdsToForget = new List<int>();

        foreach (int existingTrackId in state.TrackEnterTimestamps.Keys)
        {
            if (trackIdsInZone.Contains(existingTrackId) == false)
                trackIdsToForget.Add(existingTrackId);
        }

        foreach (int trackIdToForget in trackIdsToForget)
            state.TrackEnterTimestamps.Remove(trackIdToForget);
    }

    private static void StartTrackingNewlySeenTracks(ZoneRuntimeState state, IReadOnlyCollection<int> trackIdsInZone, double timestampSeconds)
    {
        foreach (int trackId in trackIdsInZone)
        {
            if (state.TrackEnterTimestamps.ContainsKey(trackId) == false)
                state.TrackEnterTimestamps[trackId] = timestampSeconds;
        }
    }

    private OccupancyTransition? TryEnterOccupied(string zoneName, ZoneRuntimeState state, double timestampSeconds)
    {
        foreach (KeyValuePair<int, double> entry in state.TrackEnterTimestamps)
        {
            double dwellSeconds = timestampSeconds - entry.Value;

            if (dwellSeconds >= _enterThresholdSeconds)
            {
                ZoneStatus previousStatus = state.Status;
                state.Status = ZoneStatus.Terisi;
                return new OccupancyTransition(zoneName, previousStatus, ZoneStatus.Terisi, timestampSeconds, entry.Key);
            }
        }

        return null;
    }

    private OccupancyTransition? TryExitOccupied(string zoneName, ZoneRuntimeState state, double timestampSeconds, bool anyoneInZone)
    {
        if (anyoneInZone || state.EmptySinceTimestamp.HasValue == false)
            return null;

        double emptySeconds = timestampSeconds - state.EmptySinceTimestamp.Value;

        if (emptySeconds < _exitThresholdSeconds)
            return null;

        ZoneStatus previousStatus = state.Status;
        state.Status = ZoneStatus.Kosong;
        return new OccupancyTransition(zoneName, previousStatus, ZoneStatus.Kosong, timestampSeconds, null);
    }

    private sealed class ZoneRuntimeState
    {
        public ZoneStatus Status { get; set; } = ZoneStatus.Kosong;

        public Dictionary<int, double> TrackEnterTimestamps { get; } = new Dictionary<int, double>();

        public double? EmptySinceTimestamp { get; set; }
    }
}
