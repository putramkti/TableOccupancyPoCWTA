namespace TableOccupancyPoCWTA.Models;

// Three-state occupancy. Precedence when resolving the final status (see ZoneStatusResolver):
// a person present always wins regardless of chair presence — if someone is already standing
// or sitting in the zone, whether the official chair is there or not, the seat reads as taken
// either way. TanpaKursi ("no chair") only ever applies to a zone nobody is currently in; it's
// an operational signal ("this seat needs a chair"), not a second flavor of "unavailable".
public enum ZoneStatus
{
    Kosong,
    Terisi,
    TanpaKursi
}
