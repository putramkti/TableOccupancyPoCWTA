namespace TableOccupancyPoCWTA.Models;

// Deserialized directly from zones.json (produced by the external calibration tool).
public sealed class ZoneDefinition
{
    public string Name { get; set; } = string.Empty;

    public List<PointDefinition> Points { get; set; } = new List<PointDefinition>();
}
