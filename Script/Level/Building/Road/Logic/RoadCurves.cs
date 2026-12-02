using System;
using System.Collections.Generic;
using System.Linq;
using static JustCity.Script.Level.Building.Road.Logic.RoadConstruction;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.Logic;

public class PathComponent
{
    public bool IsArc;
    public double StartX;
    public double StartY;
    public double EndX;
    public double EndY;
    public double CenterX;
    public double CenterY;
    public double RadiusToCenterOfRoad;
    public double StartAngle;
    public double SweepAngle;
}

public struct ConnectResult
{
    public bool Success;
    public string ReasonOrCase;
    public List<PathComponent> PathComponents;
    public double TotalDistance;
}

public static class RoadCurves
{
    private static double PositiveMod2Pi(double angle)
    {
        double twoPi = 2.0 * Math.PI;
        return angle - twoPi * Math.Floor(angle / twoPi);
    }

    private static double DirectedArcDelta(double startAngle, double endAngle, bool clockwisePositive)
    {
        double delta = endAngle - startAngle;
        if (clockwisePositive)
        {
            while (delta <= 0) delta += 2.0 * Math.PI;
            while (delta > 2.0 * Math.PI) delta -= 2.0 * Math.PI;
        }
        else
        {
            while (delta >= 0) delta -= 2.0 * Math.PI;
            while (delta < -2.0 * Math.PI) delta += 2.0 * Math.PI;
        }
        return delta;
    }

    private static double? SolvePositiveQuadratic(double a, double b, double c)
    {
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) < 1e-12) return null;
            double root = -c / b;
            return root > 1e-8 ? root : null;
        }
        double disc = b * b - 4.0 * a * c;
        if (disc < -1e-10) return null;
        double sqrtD = Math.Sqrt(Math.Max(0.0, disc));
        double r1 = (-b + sqrtD) / (2.0 * a);
        double r2 = (-b - sqrtD) / (2.0 * a);
        double? best = null;
        if (r1 > 1e-8) best = r1;
        if (r2 > 1e-8 && (!best.HasValue || r2 > best.Value)) best = r2;
        return best;
    }

    public static ConnectResult ConnectDirectedPoints(double x1, double y1, double a1, double x2, double y2, double a2, double minTurnRadius, bool preferFixedFillet = false)
    {
        double angleDiff = Math.Abs(NormalizeAngle(a1 - a2));
        if (angleDiff < 0.05 || angleDiff > Math.PI - 0.05)
        {
            double chordAngle = Math.Atan2(y2 - y1, x2 - x1);
            double d1 = Math.Abs(NormalizeAngle(a1 - chordAngle));
            double d2 = Math.Abs(NormalizeAngle(a2 - chordAngle));
            if ((d1 < 0.1 && d2 < 0.1) || (d1 > Math.PI - 0.1 && d2 > Math.PI - 0.1))
            {
                if (d1 > Math.PI / 2.0) return new ConnectResult { Success = false, ReasonOrCase = "backwards perfect line" };

                double dist = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                return new ConnectResult
                {
                    Success = true,
                    ReasonOrCase = "line",
                    TotalDistance = dist,
                    PathComponents =
                    [
                        new() { IsArc = false, StartX = x1, StartY = y1, EndX = x2, EndY = y2 }
                    ]
                };
            }
        }

        if (preferFixedFillet)
        {
            var fillet = TrySingleArcFixedRadius(x1, y1, a1, x2, y2, a2, minTurnRadius);
            if (fillet.HasValue)
            {
                double chordDist = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                if (fillet.Value.totalDistance <= 2.0 * chordDist)
                {
                    return new ConnectResult
                    {
                        Success = true,
                        ReasonOrCase = "single arc",
                        PathComponents = fillet.Value.components,
                        TotalDistance = fillet.Value.totalDistance
                    };
                }
            }
        }

        var single = TrySingleArc(x1, y1, a1, x2, y2, a2, minTurnRadius);
        if (single.HasValue)
        {
            return new ConnectResult
            {
                Success = true,
                ReasonOrCase = "single arc",
                PathComponents = single.Value.components,
                TotalDistance = single.Value.totalDistance
            };
        }

        var doubleLeft = TryDoubleArc(x1, y1, a1, x2, y2, a2, true, minTurnRadius);
        var doubleRight = TryDoubleArc(x1, y1, a1, x2, y2, a2, false, minTurnRadius);
        var bestDouble = doubleLeft;
        if (doubleRight.HasValue && (!bestDouble.HasValue || doubleRight.Value.radius > bestDouble.Value.radius))
            bestDouble = doubleRight;

        if (bestDouble.HasValue)
        {
            return new ConnectResult
            {
                Success = true,
                ReasonOrCase = "double arc",
                PathComponents = bestDouble.Value.components,
                TotalDistance = bestDouble.Value.totalDistance
            };
        }

        var dubins = TryDubins(x1, y1, a1, x2, y2, a2, Math.Max(MinimumTurnRadius, minTurnRadius));
        if (dubins.HasValue)
        {
            double chordDist = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (dubins.Value.totalDistance <= 2.0 * chordDist)
            {
                return new ConnectResult
                {
                    Success = true,
                    ReasonOrCase = "dubins",
                    PathComponents = dubins.Value.components,
                    TotalDistance = dubins.Value.totalDistance
                };
            }
        }

        return new ConnectResult { Success = false, ReasonOrCase = "could not connect" };
    }

    private static (List<PathComponent> components, double totalDistance)? TrySingleArc(double x1, double y1, double a1, double x2, double y2, double a2, double minTurnRadius)
    {
        double c1 = Math.Cos(a1), s1 = Math.Sin(a1);
        double c2 = Math.Cos(a2), s2 = Math.Sin(a2);
        double det = -(c1 * s2) + s1 * c2;
        if (Math.Abs(det) < 1e-10) return null;

        double t = (-((x2 - x1) * s2) + (y2 - y1) * c2) / det;
        double ix = x1 + t * c1, iy = y1 + t * s1;
        if ((ix - x1) * c1 + (iy - y1) * s1 < 0 || (ix - x2) * c2 + (iy - y2) * s2 > 0) return null;

        double d1 = Math.Sqrt((ix - x1) * (ix - x1) + (iy - y1) * (iy - y1));
        double d2 = Math.Sqrt((ix - x2) * (ix - x2) + (iy - y2) * (iy - y2));

        double trim1 = 0, trim2 = 0;
        double ax = x1, ay = y1, bx = x2, by = y2;
        if (d1 < d2) { trim2 = d2 - d1; bx = x2 - c2 * trim2; by = y2 - s2 * trim2; }
        else { trim1 = d1 - d2; ax = x1 + c1 * trim1; ay = y1 + s1 * trim1; }

        double n1x = -s1, n1y = c1, n2x = -s2, n2y = c2;
        double ndet = -(n1x * n2y) + n1y * n2x;
        if (Math.Abs(ndet) < 1e-10) return null;

        double s = (-((bx - ax) * n2y) + (by - ay) * n2x) / ndet;
        double cx = ax + n1x * s, cy = ay + n1y * s;
        double radius = Math.Sqrt((cx - ax) * (cx - ax) + (cy - ay) * (cy - ay));
        if (radius <= 1e-8 || radius < minTurnRadius) return null;

        double startAngle = Math.Atan2(ay - cy, ax - cx);
        double sweepAngle = NormalizeAngle(Math.Atan2(by - cy, bx - cx) - startAngle);

        var list = new List<PathComponent>();
        double dist = 0;
        if (trim1 > 1e-5) { list.Add(new PathComponent { IsArc = false, StartX = x1, StartY = y1, EndX = ax, EndY = ay }); dist += trim1; }
        list.Add(new PathComponent { IsArc = true, CenterX = cx, CenterY = cy, RadiusToCenterOfRoad = radius, StartAngle = startAngle, SweepAngle = sweepAngle });
        dist += radius * Math.Abs(sweepAngle);
        if (trim2 > 1e-5) { list.Add(new PathComponent { IsArc = false, StartX = bx, StartY = by, EndX = x2, EndY = y2 }); dist += trim2; }
        return (list, dist);
    }

    private static (List<PathComponent> components, double totalDistance)? TrySingleArcFixedRadius(double x1, double y1, double a1, double x2, double y2, double a2, double radius)
    {
        if (radius <= 1e-8) return null;
        double c1 = Math.Cos(a1), s1 = Math.Sin(a1);
        double c2 = Math.Cos(a2), s2 = Math.Sin(a2);
        double det = -(c1 * s2) + s1 * c2;
        if (Math.Abs(det) < 1e-10) return null;

        double t = (-((x2 - x1) * s2) + (y2 - y1) * c2) / det;
        double ix = x1 + t * c1, iy = y1 + t * s1;
        if ((ix - x1) * c1 + (iy - y1) * s1 < 0 || (ix - x2) * c2 + (iy - y2) * s2 > 0) return null;

        double d1 = Math.Sqrt((ix - x1) * (ix - x1) + (iy - y1) * (iy - y1));
        double d2 = Math.Sqrt((ix - x2) * (ix - x2) + (iy - y2) * (iy - y2));
        double sweep = NormalizeAngle(a2 - a1);
        if (Math.Abs(sweep) < 1e-8 || Math.Abs(Math.Abs(sweep) - Math.PI) < 1e-6) return null;

        double tangentLen = radius * Math.Tan(Math.Abs(sweep) / 2.0);
        if (tangentLen > d1 - 1e-8 || tangentLen > d2 - 1e-8) return null;

        double tx = ix - tangentLen * c1, ty = iy - tangentLen * s1;
        double sign = sweep > 0 ? 1.0 : -1.0;
        double cx = tx - sign * radius * s1, cy = ty + sign * radius * c1;
        double startAngle = Math.Atan2(ty - cy, tx - cx);

        var list = new List<PathComponent>();
        double dist = 0;
        if (d1 - tangentLen > 1e-5)
        {
            list.Add(new PathComponent { IsArc = false, StartX = x1, StartY = y1, EndX = tx, EndY = ty });
            dist += d1 - tangentLen;
        }
        list.Add(new PathComponent { IsArc = true, CenterX = cx, CenterY = cy, RadiusToCenterOfRoad = radius, StartAngle = startAngle, SweepAngle = sweep });
        dist += radius * Math.Abs(sweep);
        if (d2 - tangentLen > 1e-5)
        {
            list.Add(new PathComponent { IsArc = false, StartX = ix + tangentLen * c2, StartY = iy + tangentLen * s2, EndX = x2, EndY = y2 });
            dist += d2 - tangentLen;
        }
        return (list, dist);
    }

    private static (List<PathComponent> components, double totalDistance, double radius)? TryDoubleArc(double x1, double y1, double a1, double x2, double y2, double a2, bool firstLeft, double minRadius)
    {
        double c1 = Math.Cos(a1), s1 = Math.Sin(a1);
        double dx = x2 - x1, dy = y2 - y1;
        double localX = dx * c1 + dy * s1;
        double localY = -dx * s1 + dy * c1;
        double relA = NormalizeAngle(a2 - a1);
        double cosRel = Math.Cos(relA), sinRel = Math.Sin(relA);

        double bCoeff = firstLeft ? 2.0 * (localX * sinRel - localY * (cosRel + 1.0)) : 2.0 * (-localX * sinRel + localY * (cosRel + 1.0));
        double? radius = SolvePositiveQuadratic(-2.0 * (1.0 - cosRel), bCoeff, localX * localX + localY * localY);
        if (!radius.HasValue || radius.Value < minRadius) return null;

        double r = radius.Value;
        double sign1 = firstLeft ? 1.0 : -1.0;
        double sign2 = firstLeft ? -1.0 : 1.0;
        double cx1 = x1 - sign1 * r * s1, cy1 = y1 + sign1 * r * c1;
        double cx2 = x2 - sign2 * r * Math.Sin(a2), cy2 = y2 + sign2 * r * Math.Cos(a2);

        double centerDist = Math.Sqrt((cx2 - cx1) * (cx2 - cx1) + (cy2 - cy1) * (cy2 - cy1));
        if (Math.Abs(centerDist - 2.0 * r) > 1e-4 * Math.Max(1.0, r)) return null;

        double mx = (cx1 + cx2) / 2.0, my = (cy1 + cy2) / 2.0;
        double sAng1 = Math.Atan2(y1 - cy1, x1 - cx1);
        double eAng1 = Math.Atan2(my - cy1, mx - cx1);
        double sAng2 = Math.Atan2(my - cy2, mx - cx2);
        double eAng2 = Math.Atan2(y2 - cy2, x2 - cx2);
        double sweep1 = DirectedArcDelta(sAng1, eAng1, firstLeft);
        double sweep2 = DirectedArcDelta(sAng2, eAng2, !firstLeft);
        double maxSweep = Math.PI + 1e-6;
        if (Math.Abs(sweep1) < 1e-8 || Math.Abs(sweep2) < 1e-8 || Math.Abs(sweep1) > maxSweep || Math.Abs(sweep2) > maxSweep) return null;

        return (
            new List<PathComponent>
            {
                new() { IsArc = true, CenterX = cx1, CenterY = cy1, RadiusToCenterOfRoad = r, StartAngle = sAng1, SweepAngle = sweep1 },
                new() { IsArc = true, CenterX = cx2, CenterY = cy2, RadiusToCenterOfRoad = r, StartAngle = sAng2, SweepAngle = sweep2 }
            },
            r * (Math.Abs(sweep1) + Math.Abs(sweep2)),
            r
        );
    }

    private static (List<PathComponent> components, double totalDistance)? TryDubins(double x1, double y1, double a1, double x2, double y2, double a2, double radius)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double d = Math.Sqrt(dx * dx + dy * dy) / radius;
        double theta = d > 0 ? PositiveMod2Pi(Math.Atan2(dy, dx)) : 0;
        double alpha = PositiveMod2Pi(a1 - theta);
        double beta = PositiveMod2Pi(a2 - theta);

        string[] kinds = { "LSL", "LSR", "RSL", "RSR" };
        string bestKind = null;
        double bestT = 0, bestP = 0, bestQ = 0, bestCost = double.PositiveInfinity;

        foreach (var kind in kinds)
        {
            double t, p, q;
            if (kind == "LSL")
            {
                double tmp0 = d + Math.Sin(alpha) - Math.Sin(beta);
                double pSq = 2 + d * d - 2 * Math.Cos(alpha - beta) + 2 * d * (Math.Sin(alpha) - Math.Sin(beta));
                if (pSq < 0) continue;
                double tmp1 = Math.Atan2(Math.Cos(beta) - Math.Cos(alpha), tmp0);
                t = PositiveMod2Pi(tmp1 - alpha); p = Math.Sqrt(pSq); q = PositiveMod2Pi(beta - tmp1);
            }
            else if (kind == "RSR")
            {
                double tmp0 = d - Math.Sin(alpha) + Math.Sin(beta);
                double pSq = 2 + d * d - 2 * Math.Cos(alpha - beta) + 2 * d * (Math.Sin(beta) - Math.Sin(alpha));
                if (pSq < 0) continue;
                double tmp1 = Math.Atan2(Math.Cos(alpha) - Math.Cos(beta), tmp0);
                t = PositiveMod2Pi(alpha - tmp1); p = Math.Sqrt(pSq); q = PositiveMod2Pi(-beta + tmp1);
            }
            else if (kind == "LSR")
            {
                double pSq = -2 + d * d + 2 * Math.Cos(alpha - beta) + 2 * d * (Math.Sin(alpha) + Math.Sin(beta));
                if (pSq < 0) continue;
                p = Math.Sqrt(pSq);
                double tmp2 = Math.Atan2(-Math.Cos(alpha) - Math.Cos(beta), d + Math.Sin(alpha) + Math.Sin(beta)) - Math.Atan2(-2, p);
                t = PositiveMod2Pi(tmp2 - alpha); q = PositiveMod2Pi(tmp2 - beta);
            }
            else
            {
                double pSq = d * d - 2 + 2 * Math.Cos(alpha - beta) - 2 * d * (Math.Sin(alpha) + Math.Sin(beta));
                if (pSq < 0) continue;
                p = Math.Sqrt(pSq);
                double tmp2 = Math.Atan2(Math.Cos(alpha) + Math.Cos(beta), d - Math.Sin(alpha) - Math.Sin(beta)) - Math.Atan2(2, p);
                t = PositiveMod2Pi(alpha - tmp2); q = PositiveMod2Pi(beta - tmp2);
            }

            double cost = t + p + q;
            if (cost < bestCost) { bestCost = cost; bestKind = kind; bestT = t; bestP = p; bestQ = q; }
        }

        if (bestKind == null) return null;

        var list = new List<PathComponent>();
        double totalDist = 0, cx = x1, cy = y1, ca = a1;

        void AddTurn(bool left, double arcRad)
        {
            if (arcRad <= 1e-8) return;
            double sign = left ? 1.0 : -1.0;
            double centerX = cx - sign * radius * Math.Sin(ca);
            double centerY = cy + sign * radius * Math.Cos(ca);
            double startAng = Math.Atan2(cy - centerY, cx - centerX);
            double sweep = left ? arcRad : -arcRad;
            list.Add(new PathComponent { IsArc = true, CenterX = centerX, CenterY = centerY, RadiusToCenterOfRoad = radius, StartAngle = startAng, SweepAngle = sweep });
            totalDist += radius * arcRad;
            ca = NormalizeAngle(ca + sweep);
            cx = centerX + radius * Math.Cos(startAng + sweep);
            cy = centerY + radius * Math.Sin(startAng + sweep);
        }

        AddTurn(bestKind == "LSL" || bestKind == "LSR", bestT);
        if (bestP * radius > 1e-8)
        {
            double len = bestP * radius;
            double nx = cx + Math.Cos(ca) * len, ny = cy + Math.Sin(ca) * len;
            list.Add(new PathComponent { IsArc = false, StartX = cx, StartY = cy, EndX = nx, EndY = ny });
            totalDist += len; cx = nx; cy = ny;
        }
        AddTurn(bestKind == "LSL" || bestKind == "RSL", bestQ);

        return list.Count > 0 ? (list, totalDist) : null;
    }

    public static double SmoothstepElevation(double t, double startElev, double endElev) => startElev + t * t * (3.0 - 2.0 * t) * (endElev - startElev);

    public static bool IsRampTooShort(double startElev, double endElev, int pointCount)
    {
        double diff = Math.Abs(endElev - startElev);
        return diff != 0.0 && pointCount < MinimumRampDistance * diff;
    }

    private static double ComputeCurvature(double sweepAngle, double arcLength)
    {
        double absSweep = Math.Abs(sweepAngle);
        double steps = arcLength / LanePointSpacing;
        if (absSweep <= 0) return 0;
        return Math.Max(0.0, Math.Min(1.0, 1.0 - steps / (200.0 * absSweep / Math.PI)));
    }

    public static List<LanePoint> GeneratePointsAlongPath(List<PathComponent> pathComponents, double laneOffset, bool oppositeDirection, double startElevation, double endElevation)
    {
        var lengths = new List<double>(pathComponents.Count);
        double totalLength = 0;
        foreach (var c in pathComponents)
        {
            double len = !c.IsArc ? Math.Sqrt((c.EndX - c.StartX) * (c.EndX - c.StartX) + (c.EndY - c.StartY) * (c.EndY - c.StartY)) : Math.Abs(c.RadiusToCenterOfRoad * c.SweepAngle);
            lengths.Add(len);
            totalLength += len;
        }

        var result = new List<LanePoint>();

        List<LanePoint> SampleLine(double x1, double y1, double x2, double y2, Func<double, double> elev, int count)
        {
            var pts = new List<LanePoint>();
            double dx = x2 - x1, dy = y2 - y1;
            double ang = Math.Atan2(dy, dx);
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)Math.Max(1, count - 1);
                pts.Add(new LanePoint { X = x1 + t * dx, Y = y1 + t * dy, Angle = ang, Elevation = elev(t), Curvature = 0 });
            }
            if (pts.Count == 0) pts.Add(new LanePoint { X = x1, Y = y1, Angle = ang, Elevation = elev(0.0), Curvature = 0 });
            if (pts.Count < 2) pts.Add(new LanePoint { X = x2, Y = y2, Angle = ang, Elevation = elev(1.0), Curvature = 0 });
            return pts;
        }

        List<LanePoint> SampleArc(double cx, double cy, double r, double startAng, double sweepAng, int count, Func<double, double> elev, double curv)
        {
            var pts = new List<LanePoint>();
            double safeR = Math.Max(0.1, r);
            double sign = sweepAng >= 0 ? 1.0 : -1.0;
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)(count - 1);
                double ang = startAng + t * sweepAng;
                pts.Add(new LanePoint
                {
                    X = cx + safeR * Math.Cos(ang),
                    Y = cy + safeR * Math.Sin(ang),
                    Angle = ang + (Math.PI / 2.0) * sign,
                    Elevation = elev(t),
                    Curvature = curv
                });
            }
            return pts;
        }

        if (oppositeDirection)
        {
            for (int idx = pathComponents.Count - 1; idx >= 0; idx--)
            {
                var comp = pathComponents[idx];
                double len = lengths[idx];
                double prefix = 0;
                for (int k = 0; k < idx; k++) prefix += lengths[k];
                double t0 = totalLength > 0 ? prefix / totalLength : 0;
                double t1 = totalLength > 0 ? (prefix + len) / totalLength : 1;
                Func<double, double> elev = u => SmoothstepElevation(t1 - u * (t1 - t0), startElevation, endElevation);

                List<LanePoint> seg;
                if (!comp.IsArc)
                {
                    double dx = comp.EndX - comp.StartX, dy = comp.EndY - comp.StartY;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < 1e-9) continue;
                    double ox = -dy / d * laneOffset, oy = dx / d * laneOffset;
                    int count = Math.Max(2, (int)Math.Ceiling(len / LanePointSpacing) + 1);
                    seg = SampleLine(comp.EndX + ox, comp.EndY + oy, comp.StartX + ox, comp.StartY + oy, elev, count);
                }
                else
                {
                    double arcLen = Math.Abs(comp.RadiusToCenterOfRoad * comp.SweepAngle);
                    int count = Math.Max(2, (int)Math.Ceiling(arcLen / LanePointSpacing) + 1);
                    double r = comp.RadiusToCenterOfRoad + (comp.SweepAngle > 0 ? -laneOffset : laneOffset);
                    seg = SampleArc(comp.CenterX, comp.CenterY, r, comp.StartAngle + comp.SweepAngle, -comp.SweepAngle, count, elev, ComputeCurvature(comp.SweepAngle, arcLen));
                }
                if (idx > 0 && seg.Count > 0) seg.RemoveAt(seg.Count - 1);
                result.AddRange(seg);
            }
        }
        else
        {
            double prefix = 0;
            for (int idx = 0; idx < pathComponents.Count; idx++)
            {
                var comp = pathComponents[idx];
                double len = lengths[idx];
                double t0 = totalLength > 0 ? prefix / totalLength : 0;
                double t1 = totalLength > 0 ? (prefix + len) / totalLength : 1;
                prefix += len;
                Func<double, double> elev = u => SmoothstepElevation(t0 + u * (t1 - t0), startElevation, endElevation);

                List<LanePoint> seg;
                if (!comp.IsArc)
                {
                    double dx = comp.EndX - comp.StartX, dy = comp.EndY - comp.StartY;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < 1e-9) continue;
                    double ox = -dy / d * laneOffset, oy = dx / d * laneOffset;
                    int count = Math.Max(2, (int)Math.Ceiling(len / LanePointSpacing) + 1);
                    seg = SampleLine(comp.StartX + ox, comp.StartY + oy, comp.EndX + ox, comp.EndY + oy, elev, count);
                }
                else
                {
                    double arcLen = Math.Abs(comp.RadiusToCenterOfRoad * comp.SweepAngle);
                    int count = Math.Max(2, (int)Math.Ceiling(arcLen / LanePointSpacing) + 1);
                    double r = comp.RadiusToCenterOfRoad + (comp.SweepAngle > 0 ? -laneOffset : laneOffset);
                    seg = SampleArc(comp.CenterX, comp.CenterY, r, comp.StartAngle, comp.SweepAngle, count, elev, ComputeCurvature(comp.SweepAngle, arcLen));
                }
                if (idx > 0 && seg.Count > 0) seg.RemoveAt(0);
                result.AddRange(seg);
            }
        }

        return result;
    }

    public static List<LaneSection> AddGlueToRoadLanes(List<List<LanePoint>> pointsPerLane, RoadDefinition roadDef, List<int> newIds)
    {
        var sections = new List<LaneSection>(roadDef.Lanes.Count);
        for (int i = 0; i < roadDef.Lanes.Count; i++)
        {
            var lane = roadDef.Lanes[i];
            var sec = new LaneSection { Id = newIds[i], Points = pointsPerLane[i] };

            if (i > 0)
            {
                var leftNeighbor = roadDef.Lanes[i - 1];
                if (lane.OppositeDirection)
                {
                    if (leftNeighbor.OppositeDirection) sec.RightGluedLaneSectionId = newIds[i - 1];
                    else sec.OppositeDirectionGluedLaneSectionId = newIds[i - 1];
                }
                else
                {
                    if (leftNeighbor.OppositeDirection) sec.OppositeDirectionGluedLaneSectionId = newIds[i - 1];
                    else sec.LeftGluedLaneSectionId = newIds[i - 1];
                }
            }
            if (i < roadDef.Lanes.Count - 1)
            {
                var rightNeighbor = roadDef.Lanes[i + 1];
                if (lane.OppositeDirection)
                {
                    if (rightNeighbor.OppositeDirection) sec.LeftGluedLaneSectionId = newIds[i + 1];
                    else sec.OppositeDirectionGluedLaneSectionId = newIds[i + 1];
                }
                else
                {
                    if (rightNeighbor.OppositeDirection) sec.OppositeDirectionGluedLaneSectionId = newIds[i + 1];
                    else sec.RightGluedLaneSectionId = newIds[i + 1];
                }
            }
            sections.Add(sec);
        }
        return sections;
    }

    public static List<LaneSection> GenerateRoadLaneSectionsAlongPath(List<PathComponent> pathComponents, RoadDefinition roadDef, List<int> newIds, double startElevation, double endElevation)
    {
        var lanesPoints = new List<List<LanePoint>>(roadDef.Lanes.Count);
        for (int i = 0; i < roadDef.Lanes.Count; i++)
        {
            double offset = -(roadDef.Lanes.Count - 1) * LaneWidth / 2.0 + i * LaneWidth;
            lanesPoints.Add(GeneratePointsAlongPath(pathComponents, offset, roadDef.Lanes[i].OppositeDirection, startElevation, endElevation));
        }
        return AddGlueToRoadLanes(lanesPoints, roadDef, newIds);
    }
}
