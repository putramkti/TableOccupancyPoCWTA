using System.Text.Json;
using OpenCvSharp;
using SkiaSharp;
using TableOccupancyPoCWTA.Models;
using TableOccupancyPoCWTA.Services;

// Project 5: TableOccupancyPoCWTA (Winner-Take-All)
// Forked from 4-TableOccupancyPoC to fix a real bug found on actual footage: the old
// point-in-polygon foot-point check misreads seated people as "not in the zone", because
// their lower body/legs are occluded by the table itself, so the detected box (and the
// foot point derived from its bottom edge) doesn't reach the real floor position. This
// version checks bounding-box overlap ratio against the zone polygon instead (see
// GeometryService + ZoneAssignmentService<T>), with winner-take-all + stickiness so one
// person only ever counts toward one zone. See TrackedPerson.cs and GeometryService.cs for
// the full reasoning. Hysteresis (OccupancyStateService) is unchanged from 4-TableOccupancyPoC.
//
// Extended to also detect "chair" (COCO class already in the pretrained model, no custom
// training needed) so each zone now resolves to one of three statuses instead of two:
// Terisi (a person is in the zone — wins regardless of chair presence, see ZoneStatus.cs),
// Kosong (no person, chair present), or TanpaKursi (no person, no chair seen for a while).
// Chair presence gets its own dwell/hysteresis (ChairPresenceService) decoupled from person
// dwell (OccupancyStateService), because a seated person usually occludes the chair
// underneath them — the two signals are combined only at the end, by ZoneStatusResolver.
//
// Video source: OpenCvSharp VideoCapture reading a file (same pattern as Project 1-3), not
// YoloDotNet's built-in FFmpeg video pipeline — no annotated output file is written, only a
// live preview window (Cv2.ImShow), so FFmpeg does not need to be installed/on PATH for this.

string ResolveProjectPath(string relativePath)
{
    string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
    return Path.GetFullPath(Path.Combine(projectRoot, relativePath));
}

string LogTimestamp(double timestampSeconds)
{
    return TimeSpan.FromSeconds(timestampSeconds).ToString(@"hh\:mm\:ss\.fff");
}

string appSettingsPath = ResolveProjectPath("appsettings.json");

if (File.Exists(appSettingsPath) == false)
{
    Console.Error.WriteLine($"Config not found: {appSettingsPath}");
    return 1;
}

JsonSerializerOptions jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

string appSettingsJson = File.ReadAllText(appSettingsPath);
AppConfig? config = JsonSerializer.Deserialize<AppConfig>(appSettingsJson, jsonOptions);

if (config is null)
{
    Console.Error.WriteLine($"Failed to parse config: {appSettingsPath}");
    return 1;
}

string zonesPath = ResolveProjectPath(config.Zones.DefinitionPath);

if (File.Exists(zonesPath) == false)
{
    Console.Error.WriteLine($"Zones file not found: {zonesPath}");
    return 1;
}

string zonesJson = File.ReadAllText(zonesPath);
List<ZoneDefinition>? zones = JsonSerializer.Deserialize<List<ZoneDefinition>>(zonesJson, jsonOptions);

if (zones is null || zones.Count == 0)
{
    Console.Error.WriteLine($"No zones defined in: {zonesPath}");
    return 1;
}

bool useWebcam = config.Video.Source.Equals("Webcam", StringComparison.OrdinalIgnoreCase);
string videoInputPath = string.Empty;

if (useWebcam == false)
{
    videoInputPath = ResolveProjectPath(config.Video.FilePath);

    if (File.Exists(videoInputPath) == false)
    {
        Console.Error.WriteLine($"Video not found: {videoInputPath}");
        Console.Error.WriteLine("Set Video:FilePath in appsettings.json to a valid .mp4 and re-run.");
        return 1;
    }
}

string onnxModelPath = ResolveProjectPath(config.Model.OnnxPath);

if (File.Exists(onnxModelPath) == false)
{
    Console.Error.WriteLine($"ONNX model not found: {onnxModelPath}");
    return 1;
}

Console.WriteLine($"Zones loaded: {zones.Count}");
foreach (ZoneDefinition zone in zones)
    Console.WriteLine($"  - {zone.Name} ({zone.Points.Count} points)");

using DetectionService detectionService = new DetectionService(onnxModelPath, config.Model.ConfidenceThreshold, config.Model.NmsIouThreshold);
OccupancyStateService occupancyService = new OccupancyStateService(config.Occupancy.EnterThresholdSeconds, config.Occupancy.ExitThresholdSeconds);
ChairPresenceService chairPresenceService = new ChairPresenceService(config.Chair.PresentThresholdSeconds, config.Chair.MissingThresholdSeconds);
ZoneAssignmentService<TrackedPerson> personZoneAssignmentService = new ZoneAssignmentService<TrackedPerson>(zones);
ZoneAssignmentService<TrackedChair> chairZoneAssignmentService = new ZoneAssignmentService<TrackedChair>(zones);
OverlayRenderer overlayRenderer = new OverlayRenderer();

Console.WriteLine($"Loaded ONNX Model: {detectionService.ModelInfo}");

using VideoCapture capture = useWebcam
    ? new VideoCapture(config.Video.WebcamIndex, VideoCaptureAPIs.DSHOW)
    : new VideoCapture(videoInputPath);

if (capture.IsOpened() == false)
{
    string sourceDescription = useWebcam ? $"webcam index {config.Video.WebcamIndex}" : videoInputPath;
    Console.Error.WriteLine($"Could not open video source: {sourceDescription}");

    if (useWebcam)
        Console.Error.WriteLine("Try a different Video:WebcamIndex in appsettings.json (0, 1, 2, ...).");

    return 1;
}

if (useWebcam)
{
    // Live devices often report Fps/FrameWidth/FrameHeight as 0 until explicitly Set() —
    // unlike a file, where the container's metadata is already known.
    capture.Set(VideoCaptureProperties.FrameWidth, 1280);
    capture.Set(VideoCaptureProperties.FrameHeight, 720);
    capture.Set(VideoCaptureProperties.Fps, 30);
}

double videoFps = capture.Get(VideoCaptureProperties.Fps);
int videoWidth = (int)capture.Get(VideoCaptureProperties.FrameWidth);
int videoHeight = (int)capture.Get(VideoCaptureProperties.FrameHeight);

Console.WriteLine($"Video: {videoWidth}x{videoHeight} @ {videoFps:F2}fps");

if (videoFps <= 0)
{
    Console.Error.WriteLine("Could not read video FPS; cannot compute dwell-time timestamps.");
    return 1;
}

using Mat frameMat = new Mat();
using Mat bgraMat = new Mat();
using SKBitmap skFrame = new SKBitmap(videoWidth, videoHeight, SKColorType.Bgra8888, SKAlphaType.Premul);

const string windowName = "Project 4 - Table Occupancy PoC (ESC to quit)";
Cv2.NamedWindow(windowName, WindowFlags.AutoSize);

long frameIndex = 0;
Dictionary<string, ZoneStatus> previousZoneStatuses = new Dictionary<string, ZoneStatus>();

while (true)
{
    if (capture.Read(frameMat) == false || frameMat.Empty())
    {
        // Webcam: a failed read is usually just a transient glitch — keep trying.
        // File: Read() returning false means end-of-video — must break or this spins forever.
        if (useWebcam)
            continue;

        break;
    }

    Cv2.CvtColor(frameMat, bgraMat, ColorConversionCodes.BGR2BGRA);
    skFrame.SetPixels(bgraMat.Data);

    double timestampSeconds = frameIndex / videoFps;

    DetectionResult detections = detectionService.DetectAndTrack(skFrame);
    List<TrackedPerson> trackedPersons = detections.People.Select(TrackedPerson.FromDetection).ToList();
    List<TrackedChair> trackedChairs = detections.Chairs.Select(TrackedChair.FromDetection).ToList();

    // Each person (and, separately, each chair) is assigned to at most one zone (the
    // highest-overlap one above threshold, with stickiness toward last frame's assignment) —
    // never counted toward multiple zones. Person and chair assignment are independent winner-
    // take-all pools; a chair "belongs" to whichever zone it overlaps most, recomputed every
    // frame, so a chair dragged from one zone to another is reflected automatically.
    List<ZoneAssignment> personAssignments = personZoneAssignmentService.AssignItemsToZones(trackedPersons, zones);
    List<ZoneAssignment> chairAssignments = chairZoneAssignmentService.AssignItemsToZones(trackedChairs, zones);

    Dictionary<string, List<int>> personTrackIdsByZoneName = zones.ToDictionary(zone => zone.Name, _ => new List<int>());
    Dictionary<string, List<int>> chairTrackIdsByZoneName = zones.ToDictionary(zone => zone.Name, _ => new List<int>());

    foreach (ZoneAssignment assignment in personAssignments)
    {
        if (assignment.ZoneName is not null)
            personTrackIdsByZoneName[assignment.ZoneName].Add(assignment.TrackId);
    }

    foreach (ZoneAssignment assignment in chairAssignments)
    {
        if (assignment.ZoneName is not null)
            chairTrackIdsByZoneName[assignment.ZoneName].Add(assignment.TrackId);
    }

    Dictionary<string, ZoneStatus> zoneStatuses = new Dictionary<string, ZoneStatus>();

    foreach (ZoneDefinition zone in zones)
    {
        List<int> personTrackIdsInZone = personTrackIdsByZoneName[zone.Name];
        List<int> chairTrackIdsInZone = chairTrackIdsByZoneName[zone.Name];

        // Person dwell and chair dwell are two independent hysteresis state machines — neither
        // one knows the other exists. Only ZoneStatusResolver below combines them, so a chair
        // occluded by the very person sitting on it doesn't flicker the final status.
        OccupancyTransition? transition = occupancyService.Update(zone.Name, timestampSeconds, personTrackIdsInZone);
        chairPresenceService.Update(zone.Name, timestampSeconds, chairTrackIdsInZone.Count > 0);

        ZoneStatus personStatus = occupancyService.GetStatus(zone.Name);
        bool chairPresent = chairPresenceService.IsChairPresent(zone.Name);
        ZoneStatus resolvedStatus = ZoneStatusResolver.Resolve(personStatus, chairPresent);

        bool isFirstObservation = previousZoneStatuses.TryGetValue(zone.Name, out ZoneStatus previousStatus) == false;

        if (isFirstObservation == false && resolvedStatus != previousStatus)
        {
            string previousStatusText = previousStatus.ToString().ToUpperInvariant();
            string newStatusText = resolvedStatus.ToString().ToUpperInvariant();
            string timestampText = LogTimestamp(timestampSeconds);

            string logLine = transition?.TriggeringTrackId is int triggeringTrackId
                ? $"[{timestampText}] {zone.Name}: {previousStatusText} -> {newStatusText} (dipicu track #{triggeringTrackId})"
                : $"[{timestampText}] {zone.Name}: {previousStatusText} -> {newStatusText}";

            Console.WriteLine(logLine);
        }

        previousZoneStatuses[zone.Name] = resolvedStatus;
        zoneStatuses[zone.Name] = resolvedStatus;
    }

    overlayRenderer.DrawFrame(skFrame, detections, personAssignments, chairAssignments, zones, zoneStatuses);

    using Mat displayMat = Mat.FromPixelData(videoHeight, videoWidth, MatType.CV_8UC4, skFrame.GetPixels(), 0L);
    Cv2.ImShow(windowName, displayMat);

    if (Cv2.WaitKey(1) == 27) // ESC
        break;

    frameIndex++;
}

Console.WriteLine();
Console.WriteLine("Video processing completed.");

return 0;
