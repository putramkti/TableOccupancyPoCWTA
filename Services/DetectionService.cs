using SkiaSharp;
using YoloDotNet;
using YoloDotNet.Enums;
using YoloDotNet.ExecutionProvider.Cpu;
using YoloDotNet.Extensions;
using YoloDotNet.Models;
using YoloDotNet.Trackers;

namespace TableOccupancyPoCWTA.Services;

// One frame's person and chair detections, each already SORT-tracked with a stable TrackId —
// kept as two separate lists (rather than one mixed list) since every downstream consumer
// (ZoneAssignmentService<T>, overlay drawing) needs to treat the two classes independently.
public sealed record DetectionResult(List<ObjectDetection> People, List<ObjectDetection> Chairs);

// Wraps the single YoloDotNet Yolo instance used by this app: one object-detection pass
// filtered to "person" and "chair", plus built-in SORT tracking — one tracker per class, so a
// person track ID and a chair track ID never collide (they're unrelated identity spaces, and
// ZoneAssignmentService<T> keeps separate per-class sticky-assignment memory anyway). Video
// reading/display is owned by Program.cs via OpenCvSharp — this service only ever sees
// individual frames, never the video source.
public sealed class DetectionService : IDisposable
{
    private readonly Yolo _yolo;
    private readonly SortTracker _personTracker;
    private readonly SortTracker _chairTracker;
    private readonly double _confidenceThreshold;
    private readonly double _iouThreshold;

    // iouThreshold is YoloDotNet's NMS suppression threshold (the `iou` parameter of
    // RunObjectDetection below — confirmed against YoloDotNet 4.2.0's public Yolo.cs API,
    // which only exposes a hard IoU cutoff for NMS; no Soft-NMS variant is available in this
    // version). Lowered from the library's own default of 0.7 to 0.45 (within the 0.4-0.5
    // range) because people sitting shoulder-to-shoulder at a shared table produce boxes that
    // legitimately overlap a lot — standard NMS at 0.7 was suppressing one of two adjacent
    // seated people as a "duplicate" detection of the other. Needs retuning once real seating
    // density is observed on video; too low risks the opposite failure (one person's box
    // split into two detections). Chairs pushed in tight rows have the same overlap concern,
    // so the same threshold is reused for both classes rather than adding a second knob.
    public DetectionService(string onnxModelPath, double confidenceThreshold, double iouThreshold = 0.45)
    {
        _confidenceThreshold = confidenceThreshold;
        _iouThreshold = iouThreshold;

        _yolo = new Yolo(new YoloOptions
        {
            ExecutionProvider = new CpuExecutionProvider(onnxModelPath),
            ImageResize = ImageResize.Proportional,
            SamplingOptions = new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)
        });

        // costThreshold/maxAge/tailLength have no dedicated config entries in appsettings.json
        // (PRD doesn't call for tuning these yet); maxAge=30 tolerates ~1s of occlusion at 30fps.
        // Chairs get the same tracker settings as people for now — chairs move far less than
        // people frame-to-frame, so if anything this is a looser tolerance than they need.
        _personTracker = new SortTracker(costThreshold: 0.3f, maxAge: 30, tailLength: 1);
        _chairTracker = new SortTracker(costThreshold: 0.3f, maxAge: 30, tailLength: 1);
    }

    public string ModelInfo => _yolo.ModelInfo;

    public DetectionResult DetectAndTrack(SKBitmap frame)
    {
        List<ObjectDetection> allDetections = _yolo.RunObjectDetection(frame, _confidenceThreshold, _iouThreshold);

        List<ObjectDetection> personDetections = allDetections.FilterLabels(["person"]);
        List<ObjectDetection> chairDetections = allDetections.FilterLabels(["chair"]);

        personDetections.Track(_personTracker);
        chairDetections.Track(_chairTracker);

        return new DetectionResult(personDetections, chairDetections);
    }

    public void Dispose() => _yolo.Dispose();
}
