namespace TableOccupancyPoCWTA.Models;

// Deserialized directly from appsettings.json via System.Text.Json.
public sealed class AppConfig
{
    public VideoConfig Video { get; set; } = new VideoConfig();

    public ModelConfig Model { get; set; } = new ModelConfig();

    public ZonesConfig Zones { get; set; } = new ZonesConfig();

    public OccupancyConfig Occupancy { get; set; } = new OccupancyConfig();

    public ChairConfig Chair { get; set; } = new ChairConfig();
}

public sealed class VideoConfig
{
    // "File" reads FilePath; "Webcam" opens a live capture device at WebcamIndex instead.
    public string Source { get; set; } = "File";

    public string FilePath { get; set; } = string.Empty;

    public int WebcamIndex { get; set; } = 0;
}

public sealed class ModelConfig
{
    public string OnnxPath { get; set; } = string.Empty;

    public double ConfidenceThreshold { get; set; } = 0.5;

    // NMS IoU suppression threshold. Lowered from YoloDotNet's own default (0.7) so people
    // sitting close together don't have one detection suppressed as a "duplicate" of the
    // other — see the constructor comment in PersonDetectorService.cs for the full reasoning.
    public double NmsIouThreshold { get; set; } = 0.45;
}

public sealed class ZonesConfig
{
    public string DefinitionPath { get; set; } = string.Empty;
}

public sealed class OccupancyConfig
{
    public double EnterThresholdSeconds { get; set; } = 5;

    public double ExitThresholdSeconds { get; set; } = 10;
}

public sealed class ChairConfig
{
    // How long a chair must be continuously detected in a zone before it's confirmed present.
    public double PresentThresholdSeconds { get; set; } = 0;

    // How long a chair must be continuously undetected before it's confirmed missing. Kept
    // generous by default: a seated person usually occludes the chair underneath them, so this
    // grace period is what stops "someone sat down" from flickering into "kursi tidak ada".
    public double MissingThresholdSeconds { get; set; } = 5;
}
