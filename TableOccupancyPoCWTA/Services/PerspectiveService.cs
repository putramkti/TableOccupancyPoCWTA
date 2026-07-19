using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCvSharp;
using TableOccupancyPoCWTA.Models;

namespace TableOccupancyPoCWTA.Services
{
    public static class PerspectiveService
    {
        public static void TransformZonesFile(string inputPath, string outputPath)
        {
            if (!File.Exists(inputPath))
            {
                throw new FileNotFoundException($"Input zones file not found: {inputPath}");
            }

            // 1. Read input zones
            string json = File.ReadAllText(inputPath);
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            List<ZoneDefinition>? zones = JsonSerializer.Deserialize<List<ZoneDefinition>>(json, options);

            if (zones == null || zones.Count == 0)
            {
                throw new InvalidOperationException("No zones defined or failed to parse zones.");
            }

            // 2. Automatically find the source control points and target top-down points
            Point2f[] srcPoints;
            Point2f[] dstPoints;
            
            try
            {
                DetectControlPoints(zones, out srcPoints, out dstPoints);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PerspectiveService] Auto-detection failed: {ex.Message}. Falling back to default calibration.");
                
                // Robust fallback values matching the current video scene
                srcPoints = new Point2f[]
                {
                    new Point2f(822f, 50f),
                    new Point2f(342f, 291f),
                    new Point2f(452f, 342f),
                    new Point2f(907f, 71f)
                };
                dstPoints = new Point2f[]
                {
                    new Point2f(100f, 100f),
                    new Point2f(820f, 100f),
                    new Point2f(820f, 220f),
                    new Point2f(100f, 220f)
                };
            }

            Console.WriteLine($"[PerspectiveService] Calibrating homography matrix using:");
            Console.WriteLine($"  - Top-Left Source: ({srcPoints[0].X}, {srcPoints[0].Y}) -> Destination: ({dstPoints[0].X}, {dstPoints[0].Y})");
            Console.WriteLine($"  - Top-Right Source: ({srcPoints[1].X}, {srcPoints[1].Y}) -> Destination: ({dstPoints[1].X}, {dstPoints[1].Y})");
            Console.WriteLine($"  - Bottom-Right Source: ({srcPoints[2].X}, {srcPoints[2].Y}) -> Destination: ({dstPoints[2].X}, {dstPoints[2].Y})");
            Console.WriteLine($"  - Bottom-Left Source: ({srcPoints[3].X}, {srcPoints[3].Y}) -> Destination: ({dstPoints[3].X}, {dstPoints[3].Y})");

            // 3. Calculate the perspective transform matrix (3x3 homography matrix)
            using Mat matrix = Cv2.GetPerspectiveTransform(srcPoints, dstPoints);

            // 4. Transform all zones
            List<ZoneDefinition> transformedZones = new List<ZoneDefinition>();

            foreach (var zone in zones)
            {
                var newPoints = new List<PointDefinition>();

                foreach (var pt in zone.Points)
                {
                    newPoints.Add(WarpPoint(pt, matrix));
                }

                transformedZones.Add(new ZoneDefinition
                {
                    Name = zone.Name,
                    Points = newPoints
                });
            }

            // 5. Serialize and write the transformed zones to file
            var writeOptions = new JsonSerializerOptions { WriteIndented = true };
            string outputJson = JsonSerializer.Serialize(transformedZones, writeOptions);
            File.WriteAllText(outputPath, outputJson);

            Console.WriteLine($"[PerspectiveService] Success! Transformed zones written to: {outputPath}");
        }

        private static void DetectControlPoints(List<ZoneDefinition> zones, out Point2f[] srcPoints, out Point2f[] dstPoints)
        {
            // Clean up polygon lists (remove closing double points for topological analysis)
            var cleanedZones = zones.Select(z => {
                var uniquePoints = new List<PointDefinition>();
                foreach (var p in z.Points)
                {
                    if (!uniquePoints.Any(up => Math.Abs(up.X - p.X) < 10.0 && Math.Abs(up.Y - p.Y) < 10.0))
                    {
                        uniquePoints.Add(p);
                    }
                }
                return new { z.Name, Points = uniquePoints, Original = z };
            }).ToList();

            // Find adjacency/connections (zones sharing an edge)
            var adj = new Dictionary<string, List<string>>();
            foreach (var z in cleanedZones) adj[z.Name] = new List<string>();

            for (int i = 0; i < cleanedZones.Count; i++)
            {
                for (int j = i + 1; j < cleanedZones.Count; j++)
                {
                    if (AreSharingEdge(cleanedZones[i].Points, cleanedZones[j].Points))
                    {
                        adj[cleanedZones[i].Name].Add(cleanedZones[j].Name);
                        adj[cleanedZones[j].Name].Add(cleanedZones[i].Name);
                    }
                }
            }

            // Find connected components (rows of tables)
            var visited = new HashSet<string>();
            var components = new List<List<string>>();

            foreach (var z in cleanedZones)
            {
                if (!visited.Contains(z.Name))
                {
                    var comp = new List<string>();
                    var queue = new Queue<string>();
                    queue.Enqueue(z.Name);
                    visited.Add(z.Name);

                    while (queue.Count > 0)
                    {
                        var curr = queue.Dequeue();
                        comp.Add(curr);

                        foreach (var neighbor in adj[curr])
                        {
                            if (!visited.Contains(neighbor))
                            {
                                visited.Add(neighbor);
                                queue.Enqueue(neighbor);
                            }
                        }
                    }
                    components.Add(comp);
                }
            }

            // Find the longest row (largest component of tables)
            var largestComponentNames = components.OrderByDescending(c => c.Count).FirstOrDefault();
            if (largestComponentNames == null || largestComponentNames.Count < 2)
            {
                throw new InvalidOperationException("Could not find a connected row of at least 2 tables.");
            }

            var largestComp = cleanedZones.Where(z => largestComponentNames.Contains(z.Name)).ToList();

            // Find the two "end" tables (connected to only 1 other table in the component)
            var endTables = largestComp.Where(z => adj[z.Name].Count(neighbor => largestComponentNames.Contains(neighbor)) == 1).ToList();

            if (endTables.Count != 2)
            {
                // Fallback: if it's a loop or complex tree, just take two tables with minimal degree or end extremities
                endTables = largestComp.OrderBy(z => adj[z.Name].Count).Take(2).ToList();
            }

            var tableA = endTables[0];
            var tableB = endTables[1];

            // Find neighbor for each end table
            var neighborA = largestComp.First(z => adj[tableA.Name].Contains(z.Name));
            var neighborB = largestComp.First(z => adj[tableB.Name].Contains(z.Name));

            // Find unshared points on end tables (representing the outermost end edges of the row)
            var unsharedA = GetUnsharedPoints(tableA.Points, neighborA.Points);
            var unsharedB = GetUnsharedPoints(tableB.Points, neighborB.Points);

            if (unsharedA.Count != 2 || unsharedB.Count != 2)
            {
                throw new InvalidOperationException("Failed to isolate exactly 2 outer corner points at each end table.");
            }

            // Classify points on each end by Y-coordinate (further away has smaller Y, closer has larger Y)
            var topA = unsharedA.OrderBy(p => p.Y).First();
            var bottomA = unsharedA.OrderBy(p => p.Y).Last();

            var topB = unsharedB.OrderBy(p => p.Y).First();
            var bottomB = unsharedB.OrderBy(p => p.Y).Last();

            // Sort ends physically: the end table with the smaller X centroid (leftmost in camera view) goes to the Left end
            double centroidXA = tableA.Points.Average(p => p.X);
            double centroidXB = tableB.Points.Average(p => p.X);

            var topL = centroidXA < centroidXB ? topA : topB;
            var bottomL = centroidXA < centroidXB ? bottomA : bottomB;

            var topR = centroidXA < centroidXB ? topB : topA;
            var bottomR = centroidXA < centroidXB ? bottomB : bottomA;

            // Set source perspective points
            srcPoints = new Point2f[]
            {
                new Point2f((float)topL.X, (float)topL.Y),
                new Point2f((float)topR.X, (float)topR.Y),
                new Point2f((float)bottomR.X, (float)bottomR.Y),
                new Point2f((float)bottomL.X, (float)bottomL.Y)
            };

            // Calculate average table dimensions (long side and short side)
            double sumLongSide = 0;
            double sumShortSide = 0;
            int countTables = 0;

            foreach (var z in largestComp)
            {
                if (z.Points.Count >= 4)
                {
                    // Compute length of all 4 edges
                    var lengths = new double[4];
                    for (int i = 0; i < 4; i++)
                    {
                        var p1 = z.Points[i];
                        var p2 = z.Points[(i + 1) % 4];
                        lengths[i] = Math.Sqrt(Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2));
                    }
                    Array.Sort(lengths);

                    // Average of 2 smaller = short side, average of 2 larger = long side
                    sumShortSide += (lengths[0] + lengths[1]) / 2.0;
                    sumLongSide += (lengths[2] + lengths[3]) / 2.0;
                    countTables++;
                }
            }

            double avgLongSide = countTables > 0 ? (sumLongSide / countTables) : 180.0;
            double avgShortSide = countTables > 0 ? (sumShortSide / countTables) : 120.0;

            // Compute total destination dimensions
            float totalWidth = (float)Math.Round(largestComp.Count * avgLongSide);
            float totalHeight = (float)Math.Round(avgShortSide);

            // Set destination points starting at (200, 100) to keep all transformed coordinates positive
            dstPoints = new Point2f[]
            {
                new Point2f(200f, 100f),
                new Point2f(200f + totalWidth, 100f),
                new Point2f(200f + totalWidth, 100f + totalHeight),
                new Point2f(200f, 100f + totalHeight)
            };

            Console.WriteLine($"[PerspectiveService] Detected row '{string.Join(",", largestComponentNames)}' with {largestComp.Count} tables.");
            Console.WriteLine($"[PerspectiveService] Auto-calculated top-down dimensions: {totalWidth:F1}x{totalHeight:F1} px.");
        }

        private static bool AreSharingEdge(List<PointDefinition> pointsA, List<PointDefinition> pointsB)
        {
            // Share a boundary if they share at least 2 vertices (within 10 pixels tolerance)
            int count = 0;
            foreach (var pa in pointsA)
            {
                if (pointsB.Any(pb => Math.Sqrt(Math.Pow(pa.X - pb.X, 2) + Math.Pow(pa.Y - pb.Y, 2)) < 10.0))
                {
                    count++;
                }
            }
            return count >= 2;
        }

        private static List<PointDefinition> GetUnsharedPoints(List<PointDefinition> target, List<PointDefinition> reference)
        {
            // Points in target that are not close to any point in reference
            return target.Where(pt => !reference.Any(refPt => Math.Sqrt(Math.Pow(pt.X - refPt.X, 2) + Math.Pow(pt.Y - refPt.Y, 2)) < 10.0)).ToList();
        }

        // Manually apply perspective matrix transformation to prevent array-wrapping issues in OpenCvSharp.
        private static PointDefinition WarpPoint(PointDefinition pt, Mat matrix)
        {
            double m11 = matrix.At<double>(0, 0);
            double m12 = matrix.At<double>(0, 1);
            double m13 = matrix.At<double>(0, 2);
            double m21 = matrix.At<double>(1, 0);
            double m22 = matrix.At<double>(1, 1);
            double m23 = matrix.At<double>(1, 2);
            double m31 = matrix.At<double>(2, 0);
            double m32 = matrix.At<double>(2, 1);
            double m33 = matrix.At<double>(2, 2);

            double denom = (m31 * pt.X) + (m32 * pt.Y) + m33;
            if (Math.Abs(denom) < 1e-9) denom = 1e-9;

            double x = ((m11 * pt.X) + (m12 * pt.Y) + m13) / denom;
            double y = ((m21 * pt.X) + (m22 * pt.Y) + m23) / denom;

            return new PointDefinition
            {
                X = Math.Round(x, 1),
                Y = Math.Round(y, 1)
            };
        }
    }
}
