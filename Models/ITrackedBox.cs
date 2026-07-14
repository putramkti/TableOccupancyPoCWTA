namespace TableOccupancyPoCWTA.Models;

// Common shape ZoneAssignmentService<T> needs from any tracked detection (person, chair, ...):
// a stable track identity plus the box it currently occupies. Lets one generic assignment
// service (overlap ratio + winner-take-all + stickiness) serve every detection class instead
// of duplicating that logic per class.
public interface ITrackedBox
{
    int TrackId { get; }

    int BoxLeft { get; }

    int BoxTop { get; }

    int BoxRight { get; }

    int BoxBottom { get; }
}
