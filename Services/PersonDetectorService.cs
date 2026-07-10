using SkiaSharp;
using YoloDotNet;
using YoloDotNet.Enums;
using YoloDotNet.ExecutionProvider.Cpu;
using YoloDotNet.Extensions;
using YoloDotNet.Models;
using YoloDotNet.Trackers;

namespace TableOccupancyPoCWTA.Services;

// Wraps the single YoloDotNet Yolo instance used by this app: object detection filtered to
// "person" plus built-in SORT tracking. Video reading/display is owned by Program.cs via
// OpenCvSharp — this service only ever sees individual frames, never the video source.
public sealed class PersonDetectorService : IDisposable
{
    private readonly Yolo _yolo;
    private readonly SortTracker _tracker;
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
    // split into two detections).
    public PersonDetectorService(string onnxModelPath, double confidenceThreshold, double iouThreshold = 0.45)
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
        _tracker = new SortTracker(costThreshold: 0.3f, maxAge: 30, tailLength: 1);
    }

    public string ModelInfo => _yolo.ModelInfo;

    public List<ObjectDetection> DetectAndTrack(SKBitmap frame)
    {
        List<ObjectDetection> detections = _yolo
            .RunObjectDetection(frame, _confidenceThreshold, _iouThreshold)
            .FilterLabels(["person"]);

        detections.Track(_tracker);

        return detections;
    }

    public void Dispose() => _yolo.Dispose();
}
