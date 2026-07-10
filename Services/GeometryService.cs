using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services;

// Pure geometry logic — no YoloDotNet, no file I/O. Deliberately kept free of any framework
// dependency so it stays trivial to reason about/unit-test in isolation.
//
// Replaces 4-TableOccupancyPoC's point-in-polygon approach with bounding-box overlap ratio:
// instead of asking "does this one point (foot point) fall inside the zone polygon", this asks
// "what fraction of the person's whole bounding box overlaps the zone polygon". A single point
// is fragile to small per-frame noise in an occluded box (it can flip in/out of the polygon
// from a few pixels of jitter without the person actually moving); an area ratio changes
// gradually with that same noise instead of flipping binary. See TrackedPerson.cs for why the
// foot point specifically breaks down for seated/occluded people.
public static class GeometryService
{
    // KNOWN LIMITATION: Sutherland-Hodgman clipping requires the clip polygon (the zone) to be
    // convex. That covers the rectangular/trapezoidal table shapes this PoC targets (including
    // ones drawn at an angle from camera perspective). An L-shaped or other concave zone would
    // clip incorrectly and needs a different algorithm (e.g. Weiler-Atherton) — out of scope
    // here, just flagged for whoever draws a concave zone later.
    public sealed record OverlapResult(double Ratio, IReadOnlyList<PointDefinition> IntersectionPolygon);

    // zoneArea is the zone polygon's own area, precomputed once by the caller (see
    // ZoneAssignmentService's constructor) rather than recalculated every call. Ratio is
    // intersection-area / zone-area — deliberately NOT / person-box-area: a person's box
    // height varies a lot frame-to-frame depending on how much of their body happens to be
    // visible above the table, so it makes an inconsistent denominator. The zone's area is
    // calibrated once and stays fixed, so it's a stable reference for "how much of this
    // zone is this person covering".
    public static OverlapResult CalculateOverlapRatio(
        double personMinX, double personMinY, double personMaxX, double personMaxY,
        IReadOnlyList<PointDefinition> zonePolygon, double zoneArea)
    {
        double personBoxArea = (personMaxX - personMinX) * (personMaxY - personMinY);

        if (personBoxArea <= 0 || zoneArea <= 0 || zonePolygon.Count < 3)
            return new OverlapResult(0, Array.Empty<PointDefinition>());

        List<PointDefinition> personBox = new List<PointDefinition>
        {
            new PointDefinition { X = personMinX, Y = personMinY },
            new PointDefinition { X = personMaxX, Y = personMinY },
            new PointDefinition { X = personMaxX, Y = personMaxY },
            new PointDefinition { X = personMinX, Y = personMaxY }
        };

        // The Sutherland-Hodgman inside-test below assumes a specific winding direction for
        // the clip polygon. The zone was hand-drawn point-by-point in the calibration tool, so
        // nothing guarantees its winding order — normalize it so clipping is correct no matter
        // which direction the admin happened to click around the table.
        List<PointDefinition> normalizedZone = NormalizeToClockwise(zonePolygon);

        List<PointDefinition> intersectionPolygon = ClipPolygon(personBox, normalizedZone);
        double intersectionArea = CalculatePolygonArea(intersectionPolygon);

        return new OverlapResult(intersectionArea / zoneArea, intersectionPolygon);
    }

    // Sutherland-Hodgman: clips subjectPolygon against every edge of clipPolygon in turn,
    // keeping only the portion of subjectPolygon that's inside each edge. clipPolygon must be
    // convex and clockwise (in image space, Y-down) — see NormalizeToClockwise. Each vertex is
    // emitted at most once per pass (the standard Wikipedia/textbook formulation) so the output
    // polygon doesn't end up with duplicate points.
    public static List<PointDefinition> ClipPolygon(IReadOnlyList<PointDefinition> subjectPolygon, IReadOnlyList<PointDefinition> clipPolygon)
    {
        List<PointDefinition> outputPolygon = new List<PointDefinition>(subjectPolygon);

        for (int edgeIndex = 0; edgeIndex < clipPolygon.Count; edgeIndex++)
        {
            if (outputPolygon.Count == 0)
                break;

            PointDefinition edgeStart = clipPolygon[edgeIndex];
            PointDefinition edgeEnd = clipPolygon[(edgeIndex + 1) % clipPolygon.Count];

            List<PointDefinition> inputPolygon = outputPolygon;
            outputPolygon = new List<PointDefinition>();

            for (int vertexIndex = 0; vertexIndex < inputPolygon.Count; vertexIndex++)
            {
                PointDefinition current = inputPolygon[vertexIndex];
                PointDefinition next = inputPolygon[(vertexIndex + 1) % inputPolygon.Count];

                bool currentIsInside = IsInsideEdge(current, edgeStart, edgeEnd);
                bool nextIsInside = IsInsideEdge(next, edgeStart, edgeEnd);

                if (currentIsInside)
                {
                    outputPolygon.Add(current);

                    if (nextIsInside == false)
                        outputPolygon.Add(IntersectLines(current, next, edgeStart, edgeEnd));
                }
                else if (nextIsInside)
                {
                    outputPolygon.Add(IntersectLines(current, next, edgeStart, edgeEnd));
                }
            }
        }

        return outputPolygon;
    }

    // Shoelace formula.
    public static double CalculatePolygonArea(IReadOnlyList<PointDefinition> polygon)
    {
        return polygon.Count < 3 ? 0 : Math.Abs(CalculateSignedArea(polygon));
    }

    private static List<PointDefinition> NormalizeToClockwise(IReadOnlyList<PointDefinition> polygon)
    {
        List<PointDefinition> ordered = new List<PointDefinition>(polygon);

        if (CalculateSignedArea(polygon) < 0)
            ordered.Reverse();

        return ordered;
    }

    private static double CalculateSignedArea(IReadOnlyList<PointDefinition> polygon)
    {
        double sum = 0;
        int vertexCount = polygon.Count;

        for (int i = 0; i < vertexCount; i++)
        {
            PointDefinition current = polygon[i];
            PointDefinition next = polygon[(i + 1) % vertexCount];
            sum += (current.X * next.Y) - (next.X * current.Y);
        }

        // Positive => clockwise in image space (Y-down). Not halved: only the sign matters for
        // NormalizeToClockwise; CalculatePolygonArea halves it separately after Math.Abs.
        return sum;
    }

    // "Inside" here means "on the same side as the polygon's own interior", using the cross
    // product of the edge vector and the point vector. Combined with NormalizeToClockwise
    // above, a non-negative cross product means inside for a clockwise polygon in image space.
    private static bool IsInsideEdge(PointDefinition point, PointDefinition edgeStart, PointDefinition edgeEnd)
    {
        double cross = ((edgeEnd.X - edgeStart.X) * (point.Y - edgeStart.Y))
            - ((edgeEnd.Y - edgeStart.Y) * (point.X - edgeStart.X));

        return cross >= 0;
    }

    private static PointDefinition IntersectLines(
        PointDefinition segmentStart, PointDefinition segmentEnd,
        PointDefinition edgeStart, PointDefinition edgeEnd)
    {
        double a1 = segmentEnd.Y - segmentStart.Y;
        double b1 = segmentStart.X - segmentEnd.X;
        double c1 = (a1 * segmentStart.X) + (b1 * segmentStart.Y);

        double a2 = edgeEnd.Y - edgeStart.Y;
        double b2 = edgeStart.X - edgeEnd.X;
        double c2 = (a2 * edgeStart.X) + (b2 * edgeStart.Y);

        double determinant = (a1 * b2) - (a2 * b1);

        if (Math.Abs(determinant) < 1e-9)
            return segmentEnd; // Parallel lines — shouldn't occur mid-clip; fall back safely.

        double x = ((b2 * c1) - (b1 * c2)) / determinant;
        double y = ((a1 * c2) - (a2 * c1)) / determinant;

        return new PointDefinition { X = x, Y = y };
    }
}
