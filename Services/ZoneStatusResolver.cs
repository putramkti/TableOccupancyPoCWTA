using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services;

// Combines the two independent hysteresis signals — person dwell (OccupancyStateService) and
// chair dwell (ChairPresenceService) — into the final 3-state zone status. Kept as its own pure
// function rather than folded into either service, since neither one should need to know the
// other exists: person dwell doesn't care about chairs, chair dwell doesn't care about people.
//
// Precedence: a person in the zone always reads as Terisi, chair or no chair — see the
// ZoneStatus enum doc comment for why. TanpaKursi only ever surfaces for an empty zone.
public static class ZoneStatusResolver
{
    public static ZoneStatus Resolve(ZoneStatus personOccupancyStatus, bool chairPresent)
    {
        if (personOccupancyStatus == ZoneStatus.Terisi)
            return ZoneStatus.Terisi;

        return chairPresent ? ZoneStatus.Kosong : ZoneStatus.TanpaKursi;
    }
}
