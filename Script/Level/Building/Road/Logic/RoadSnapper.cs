using System;
using System.Collections.Generic;
using System.Linq;
using static JustCity.Script.Level.Building.Road.Logic.RoadConstruction;
using static JustCity.Script.Level.Building.Road.Logic.RoadCurves;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.Logic;

public static class RoadSnapper
{
    public static LaneCreationPoint Absolute(double x, double y, double elevation, int lanes)
    {
        return new LaneCreationPoint
        {
            Type = LaneCreationPointType.Absolute,
            X = x,
            Y = y,
            Elevation = elevation,
            LanesWide = lanes,
            AllowedStatus = LaneCreationPointAllowedStatus.Allowed
        };
    }

    public static LaneCreationPoint Snap(WorldState world, RoadIndex index, double x, double y, double zoom, bool isStart, RoadDefinition def, double elevation, bool allowAdoptDirection = false, LaneCreationPoint startPoint = null)
    {
        int lanes = def.Lanes.Count;
        double slack = Math.Min(10.0 / zoom, LaneWidth * 0.5);
        double reach = LaneWidth * 1.2 + slack;

        if (startPoint != null && startPoint.Type == LaneCreationPointType.GluedPoint)
        {
            HashSet<int> sameChain = CollectContinuousChain(world.LaneSections, startPoint.Locator.LaneSectionId);
            List<RoadIndex.Entry> glueCandidates = [];
            index.Query(x, y, reach, glueCandidates);

            var orderedGlue = glueCandidates.Where(e => sameChain.Contains(e.Section) && world.LaneSections.TryGetValue(e.Section, out LaneSection s) && e.Index < s.Points.Count).Select(e => {
                    LanePoint p = world.LaneSections[e.Section].Points[e.Index];
                    double dSq = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                    return (e.Section, e.Index, dSq);
                }).Where(c => c.dSq <= reach * reach).OrderBy(c => c.dSq);

            foreach (var c in orderedGlue)
            {
                LaneCreationPoint hit = TryGlued(world, c.Section, c.Index, x, y, lanes, slack);
                if (hit != null && hit.GluedToLocatorOn == startPoint.GluedToLocatorOn) return hit;
            }
        }

        LaneCreationPoint end = TryOpenEnd(world, index, x, y, slack, isStart, def, allowAdoptDirection);
        if (end != null) return end;

        List<RoadIndex.Entry> candidates = [];
        index.Query(x, y, reach, candidates);

        var ordered = candidates.Where(e => world.LaneSections.TryGetValue(e.Section, out LaneSection s) && e.Index < s.Points.Count).Select(e =>
            {
                LanePoint p = world.LaneSections[e.Section].Points[e.Index];
                double dSq = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                double elevDiff = Math.Abs(p.Elevation - elevation);
                return (e.Section, e.Index, dSq, elevDiff);
            }).Where(c => c.dSq <= reach * reach && c.elevDiff <= 0.5).OrderBy(c => c.dSq);

        foreach (var c in ordered)
        {
            LaneCreationPoint hit = TryMidpoint(world, c.Section, c.Index, x, y, lanes) ?? TryGlued(world, c.Section, c.Index, x, y, lanes, slack);
            if (hit != null) return hit;
        }

        return Absolute(x, y, elevation, lanes);
    }

    private static bool IsOpenAt(WorldState world, LanePointLocator loc)
    {
        if (!world.LaneSections.TryGetValue(loc.LaneSectionId, out LaneSection s) || s.Points.Count < 2) return false;
        if (loc.PointIndex == 0) return RoadIndex.IsOpenStart(s);
        return loc.PointIndex == s.Points.Count - 1 && RoadIndex.IsOpenEnd(s);
    }

    private static LaneCreationPoint TryOpenEnd(WorldState world, RoadIndex index, double x, double y, double slack, bool isStart, RoadDefinition def, bool allowAdoptDirection)
    {
        int lanes = def.Lanes.Count;
        double reach = LaneWidth * (lanes * 0.5 + 0.6) + slack;
        int bestSection = -1, bestIndex = -1;
        double best = double.MaxValue;
        foreach ((int sectionId, int idx) in index.OpenEnds)
        {
            if (!world.LaneSections.TryGetValue(sectionId, out LaneSection s) || idx >= s.Points.Count) continue;
            LanePoint p = s.Points[idx];
            double d = Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
            if (d >= reach || d >= best) continue;
            best = d;
            bestSection = sectionId;
            bestIndex = idx;
        }
        if (bestSection < 0) return null;

        LanePointLocator first = new() { LaneSectionId = bestSection, PointIndex = bestIndex };
        List<GluedSpanEntry> span = [.. GetGluedLaneSpan(world.LaneSections, world.DrivingSide, first, "open ends only", null).Where(e => IsOpenAt(world, e.Locator))];
        if (span.Count == 0) return null;

        List<(LanePointLocator Loc, LanePoint Pt)> ends = [.. span.Select(e => (e.Locator, GetLanePointFromLocator(world.LaneSections, e.Locator)))];
        double cx = ends.Average(e => e.Pt.X), cy = ends.Average(e => e.Pt.Y);
        if (Math.Sqrt((cx - x) * (cx - x) + (cy - y) * (cy - y)) > LaneWidth * (Math.Max(lanes, ends.Count) * 0.5 + 0.35) + slack) return null;

        LanePoint head = GetLanePointFromLocator(world.LaneSections, first);
        double extension = head.Angle + (bestIndex == 0 ? Math.PI : 0.0);
        double along = (x - head.X) * Math.Cos(extension) + (y - head.Y) * Math.Sin(extension);
        double rx = -Math.Sin(extension), ry = Math.Cos(extension);
        double cursorLatFromCenter = Math.Abs((x - cx) * rx + (y - cy) * ry);

        if (along < 2.0 && cursorLatFromCenter >= ends.Count * LaneWidth * 0.5) return null;

        double latX = isStart ? rx : -rx;
        double latY = isStart ? ry : -ry;
        List<(LanePointLocator Loc, double Lat)> sorted = [.. ends.Select(e => (e.Loc, (e.Pt.X - cx) * latX + (e.Pt.Y - cy) * latY)).OrderBy(e => e.Item2)];
        double cursorLat = (x - cx) * latX + (y - cy) * latY;

        int take = Math.Min(lanes, sorted.Count);
        int startAt = 0;
        double bestDiff = double.MaxValue;
        bool foundMatchingWindow = false;
        for (int w = 0; w + take <= sorted.Count; w++)
        {
            bool windowCanMatch = false;
            for (int offset = 0; offset <= Math.Max(0, lanes - take); offset++)
            {
                bool ok = true;
                for (int j = 0; j < take; j++)
                {
                    bool entryStartsHere = sorted[w + j].Loc.PointIndex == 0;
                    bool needOpposite = isStart ? entryStartsHere : !entryStartsHere;
                    if (def.Lanes[offset + j].OppositeDirection != needOpposite)
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) { windowCanMatch = true; break; }
            }

            double avg = sorted.Skip(w).Take(take).Average(e => e.Lat);
            double diff = Math.Abs(avg - cursorLat);
            if (windowCanMatch && !foundMatchingWindow)
            {
                foundMatchingWindow = true;
                bestDiff = diff;
                startAt = w;
            }
            else if (windowCanMatch == foundMatchingWindow && diff < bestDiff)
            {
                bestDiff = diff;
                startAt = w;
            }
        }

        List<LanePointLocator> chosen = [.. sorted.Skip(startAt).Take(take).Select(e => e.Loc)];

        int alignLeft = 0;
        bool matches = false;
        int maxOffset = Math.Max(0, lanes - chosen.Count);
        double bestCenterDiff = double.MaxValue;

        for (int offset = 0; offset <= maxOffset; offset++)
        {
            bool ok = true;
            for (int j = 0; j < chosen.Count; j++)
            {
                bool entryStartsHere = chosen[j].PointIndex == 0;
                bool needOpposite = isStart ? entryStartsHere : !entryStartsHere;
                if (def.Lanes[offset + j].OppositeDirection != needOpposite)
                {
                    ok = false;
                    break;
                }
            }
            if (!ok) continue;

            double newCenterLat = sorted[startAt].Lat + ((lanes - 1) * 0.5 - offset) * LaneWidth;
            double diff = Math.Abs(newCenterLat - cursorLat);
            if (!matches || diff < bestCenterDiff)
            {
                matches = true;
                alignLeft = offset;
                bestCenterDiff = diff;
            }
        }

        if (!matches && allowAdoptDirection && chosen.Count <= lanes)
        {
            for (int offset = 0; offset <= maxOffset; offset++)
            {
                double newCenterLat = sorted[startAt].Lat + ((lanes - 1) * 0.5 - offset) * LaneWidth;
                double diff = Math.Abs(newCenterLat - cursorLat);
                if (!matches || diff < bestCenterDiff)
                {
                    matches = true;
                    alignLeft = offset;
                    bestCenterDiff = diff;
                }
            }
        }

        return new LaneCreationPoint
        {
            Type = isStart ? LaneCreationPointType.SnappedRoadEndOut : LaneCreationPointType.SnappedRoadEndIn,
            Locator = chosen[0],
            AdditionalLanesLeft = alignLeft,
            AdditionalLanesRight = chosen.Count - 1,
            RoadEndLocators = chosen,
            LanesWide = lanes,
            AllowedStatus = matches ? LaneCreationPointAllowedStatus.Allowed : LaneCreationPointAllowedStatus.BlockedLanesDontMatch
        };
    }

    private static double RightOffset(LanePoint p, double x, double y)
    {
        return (x - p.X) * -Math.Sin(p.Angle) + (y - p.Y) * Math.Cos(p.Angle);
    }

    private static LaneCreationPoint TryMidpoint(WorldState world, int section, int index, double x, double y, int lanes)
    {
        LaneSection s = world.LaneSections[section];
        if (index < 10 || index > s.Points.Count - 11) return null;
        if (Math.Abs(RightOffset(s.Points[index], x, y)) > LaneWidth * 0.5) return null;

        List<GluedSpanEntry> span = GetGluedLaneSpan(world.LaneSections, world.DrivingSide, new LanePointLocator { LaneSectionId = section, PointIndex = index }, "all glued lane points", section);
        if (span.Count == 0) return null;
        foreach (GluedSpanEntry e in span)
        {
            int length = world.LaneSections[e.Locator.LaneSectionId].Points.Count;
            if (e.Locator.PointIndex < 10 || e.Locator.PointIndex > length - 11) return null;
        }

        return new LaneCreationPoint
        {
            Type = LaneCreationPointType.Midpoint,
            SpanEndLocators = [span[0].Locator, span[^1].Locator],
            LanesWide = lanes,
            AllowedStatus = LaneCreationPointAllowedStatus.Allowed
        };
    }

    private static LaneCreationPoint TryGlued(WorldState world, int section, int index, double x, double y, int lanes, double slack)
    {
        LaneSection s = world.LaneSections[section];
        if (index == 0 && (s.JunctionIdAtStart.HasValue || s.IntersectionIdAtStart.HasValue)) return null;
        if (index == s.Points.Count - 1 && (s.JunctionIdAtEnd.HasValue || s.IntersectionIdAtEnd.HasValue)) return null;
        double right = RightOffset(s.Points[index], x, y);
        double distance = Math.Abs(right);
        if (distance < LaneWidth * 0.5 || distance > LaneWidth * 1.15 + slack * 0.5) return null;

        bool leftSide = right < 0;
        bool leftNeighbor = s.LeftGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Right && s.OppositeDirectionGluedLaneSectionId.HasValue);
        bool rightNeighbor = s.RightGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Left && s.OppositeDirectionGluedLaneSectionId.HasValue);
        if (leftSide ? leftNeighbor : rightNeighbor) return null;

        return new LaneCreationPoint
        {
            Type = LaneCreationPointType.GluedPoint,
            Locator = new LanePointLocator { LaneSectionId = section, PointIndex = index },
            GluedToLocatorOn = leftSide ? GluedSide.Left : GluedSide.Right,
            LanesWide = lanes,
            AllowedStatus = LaneCreationPointAllowedStatus.Allowed
        };
    }
    
    public static bool ShouldSnapAnglesDuringRoadPlacement(WorldState world) => world.AngleSnappingEnabled != world.DisableSnappingHeld;

    public static double GetAngleSnapDistanceWorld(WorldState world) => Math.Min(12.0 / world.CameraZoom, 18.0);

    private static double AdjustSweepSign(double sweep, bool positive)
    {
        while (positive && sweep < 0) sweep += 2.0 * Math.PI;
        while (!positive && sweep > 0) sweep -= 2.0 * Math.PI;
        while (sweep > 2.0 * Math.PI) sweep -= 2.0 * Math.PI;
        while (sweep < -2.0 * Math.PI) sweep += 2.0 * Math.PI;
        return sweep;
    }

    public static List<double> BuildWorldAxisSnapAnglesRad()
    {
        var set = new HashSet<double>();
        for (int i = -6; i <= 6; i++) set.Add(i * Math.PI / 6.0);
        for (int i = -4; i <= 4; i++) set.Add(i * Math.PI / 4.0);
        return [.. set];
    }

    public static (double x, double y, double? snappedRelAngle) SnapAbsolutePointToRaysFromR(
        Vec2 anchor, Vec2 target, double baseAngle, IEnumerable<double> relAngles, double maxSnapDist, bool skipZero)
    {
        Vec2 best = target;
        double bestDist = maxSnapDist + 1.0;
        double? snappedRel = null;
        double dx = target.X - anchor.X, dy = target.Y - anchor.Y;

        foreach (double rel in relAngles)
        {
            if (skipZero && Math.Abs(rel) < 1e-9) continue;
            double a = baseAngle + rel;
            double cos = Math.Cos(a), sin = Math.Sin(a);
            double proj = dx * cos + dy * sin;
            double px = proj <= 0 ? anchor.X : anchor.X + proj * cos;
            double py = proj <= 0 ? anchor.Y : anchor.Y + proj * sin;
            double dist = Math.Sqrt((target.X - px) * (target.X - px) + (target.Y - py) * (target.Y - py));
            if (dist < bestDist)
            {
                bestDist = dist;
                best = new Vec2(px, py);
                snappedRel = rel;
            }
        }

        return bestDist <= maxSnapDist ? (best.X, best.Y, snappedRel) : (target.X, target.Y, null);
    }

    public static (List<PathComponent> components, double arcLength) GetPathComponentsForCurvyRoadPlacement(LanePoint start, Vec2 end, string mode, bool snapAngles, double snapDist, bool skipZero, IEnumerable<double> extraSnapAngles = null)
    {
        bool towards = mode == "towards angled point";
        double heading = towards ? NormalizeAngle(start.Angle + Math.PI) : start.Angle;
        Vec2 pEnd = end;
        if (snapAngles && snapDist > 0)
        {
            var headings = BuildWorldAxisSnapAnglesRad();
            if (extraSnapAngles != null) headings.AddRange(extraSnapAngles);
            var chordAngles = new List<double>();
            foreach (var h in headings)
            {
                if (skipZero && Math.Abs(NormalizeAngle(h - heading)) < 1e-9) continue;
                chordAngles.Add(NormalizeAngle(heading + NormalizeAngle(h - heading) / 2.0));
            }
            var (x, y, _) = SnapAbsolutePointToRaysFromR(new Vec2(start.X, start.Y), pEnd, 0, chordAngles, snapDist, false);
            pEnd = new Vec2(x, y);
        }

        var mid = new Vec2((start.X + pEnd.X) / 2.0, (start.Y + pEnd.Y) / 2.0);
        double chordAngle = Math.Atan2(pEnd.Y - start.Y, pEnd.X - start.X);
        double startAngle = heading;
        var n1 = new Vec2(Math.Cos(startAngle + Math.PI / 2.0), Math.Sin(startAngle + Math.PI / 2.0));
        var n2 = new Vec2(Math.Cos(chordAngle + Math.PI / 2.0), Math.Sin(chordAngle + Math.PI / 2.0));
        double cross = n1.X * n2.Y - n1.Y * n2.X;

        bool positiveSweep = n1.X * (mid.X - start.X) + n1.Y * (mid.Y - start.Y) >= 0;
        if (towards) positiveSweep = !positiveSweep;

        PathComponent comp;
        double arcLen;
        if (Math.Abs(cross) < 1e-4)
        {
            double along = (pEnd.X - start.X) * Math.Cos(startAngle) + (pEnd.Y - start.Y) * Math.Sin(startAngle);
            if (along <= 0) return (new List<PathComponent>(), 0);
            comp = new PathComponent
            {
                IsArc = false,
                StartX = towards ? pEnd.X : start.X,
                StartY = towards ? pEnd.Y : start.Y,
                EndX = towards ? start.X : pEnd.X,
                EndY = towards ? start.Y : pEnd.Y
            };
            arcLen = Math.Sqrt((pEnd.X - start.X) * (pEnd.X - start.X) + (pEnd.Y - start.Y) * (pEnd.Y - start.Y));
        }
        else
        {
            double t = ((mid.X - start.X) * n2.Y - (mid.Y - start.Y) * n2.X) / cross;
            double cx = start.X + n1.X * t, cy = start.Y + n1.Y * t;
            double r = Math.Sqrt((cx - start.X) * (cx - start.X) + (cy - start.Y) * (cy - start.Y));
            double aStart = AdjustSweepSign(Math.Atan2(start.Y - cy, start.X - cx), positiveSweep);
            double aEnd = AdjustSweepSign(Math.Atan2(pEnd.Y - cy, pEnd.X - cx), positiveSweep);
            double sweep = AdjustSweepSign(towards ? aStart - aEnd : aEnd - aStart, positiveSweep);
            if ((pEnd.X - start.X) * Math.Cos(startAngle) + (pEnd.Y - start.Y) * Math.Sin(startAngle) > 0 && Math.Abs(sweep) > 1.95 * Math.PI)
            {
                sweep -= 2.0 * Math.Sign(sweep) * Math.PI;
                if (Math.Abs(sweep) < 1e-5 || (positiveSweep ? sweep < 0 : sweep > 0))
                {
                    comp = new PathComponent
                    {
                        IsArc = false,
                        StartX = towards ? pEnd.X : start.X,
                        StartY = towards ? pEnd.Y : start.Y,
                        EndX = towards ? start.X : pEnd.X,
                        EndY = towards ? start.Y : pEnd.Y
                    };
                    arcLen = Math.Sqrt((pEnd.X - start.X) * (pEnd.X - start.X) + (pEnd.Y - start.Y) * (pEnd.Y - start.Y));
                    if (arcLen > MaxCurvyRoadArcLength) return (new List<PathComponent>(), 0);
                    return (new List<PathComponent> { comp }, arcLen);
                }
            }
            if (Math.Abs(sweep) > MaxCurvySweep) return (new List<PathComponent>(), 0);

            comp = new PathComponent
            {
                IsArc = true,
                CenterX = cx,
                CenterY = cy,
                RadiusToCenterOfRoad = r,
                StartAngle = towards ? aEnd : aStart,
                SweepAngle = sweep
            };
            arcLen = Math.Abs(sweep) * r;
        }

        if (arcLen > MaxCurvyRoadArcLength) return (new List<PathComponent>(), 0);

        return (new List<PathComponent> { comp }, arcLen);
    }
    
    public static (List<PathComponent> components, double arcLength) GetPathComponentsForStraightArcRoadPlacement(LanePoint start, Vec2 end, string mode, int lanesWide, double minRadius)
    {
        double radius = minRadius + LaneWidth * lanesWide / 2.0;
        double dirAngle = mode == "from angled point" ? start.Angle : start.Angle + Math.PI;
        double relChord = NormalizeAngle(Math.Atan2(end.Y - start.Y, end.X - start.X) - dirAngle);
        bool turnLeft = relChord < 0;
        double circleAngle = turnLeft ? dirAngle - Math.PI / 2.0 : dirAngle + Math.PI / 2.0;
        double cx = start.X + radius * Math.Cos(circleAngle);
        double cy = start.Y + radius * Math.Sin(circleAngle);
        double startArcAng = turnLeft ? dirAngle + Math.PI / 2.0 : dirAngle - Math.PI / 2.0;

        if (Math.Abs(Math.Sin(relChord)) < 1e-4 && Math.Cos(relChord) > 0.0)
        {
            return (new List<PathComponent>
            {
                new() {
                    IsArc = false,
                    StartX = mode == "towards angled point" ? end.X : start.X,
                    StartY = mode == "towards angled point" ? end.Y : start.Y,
                    EndX = mode == "towards angled point" ? start.X : end.X,
                    EndY = mode == "towards angled point" ? start.Y : end.Y
                }
            }, Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y)));
        }

        double dx = end.X - cx, dy = end.Y - cy;
        double distSq = dx * dx + dy * dy;
        if (distSq <= radius * radius) return (new List<PathComponent>(), 0);

        double baseA = Math.Atan2(dy, dx);
        double offsetA = Math.PI / 2.0 - Math.Asin(radius / Math.Sqrt(distSq));
        double tAng = turnLeft ? NormalizeAngle(baseA + offsetA) : NormalizeAngle(baseA - offsetA);
        double tx = cx + radius * Math.Cos(tAng), ty = cy + radius * Math.Sin(tAng);
        double sweep = AdjustSweepSign(!turnLeft ? Math.PI / 2.0 + tAng - dirAngle : tAng - dirAngle - Math.PI / 2.0, !turnLeft);

        List<PathComponent> comps = mode == "from angled point" ?
            [
                new() { IsArc = true, CenterX = cx, CenterY = cy, RadiusToCenterOfRoad = radius, StartAngle = startArcAng, SweepAngle = sweep },
                new() { IsArc = false, StartX = tx, StartY = ty, EndX = end.X, EndY = end.Y }
            ]
            :
            [
                new() { IsArc = false, StartX = end.X, StartY = end.Y, EndX = tx, EndY = ty },
                new() { IsArc = true, CenterX = cx, CenterY = cy, RadiusToCenterOfRoad = radius, StartAngle = startArcAng + sweep, SweepAngle = -sweep }
            ];

        return (comps, Math.Abs(sweep) * radius + Math.Sqrt((tx - end.X) * (tx - end.X) + (ty - end.Y) * (ty - end.Y)));
    }

    public static (ConstructionAction action, double arcLength) CreateArcToAbsolute(WorldState world, LanePoint start, LaneCreationPoint endPoint, string mode, RoadDefinition roadDef, List<int> newIds, List<int?> continuesFrom, List<int?> continuesTo, RoadPlacementMode placementMode, double startElevation, double endElevation, bool snapAngles, double minRadius, bool skipZeroAngleSnap, bool fallbackToStraightArc = true)
    {
        
        double snapDist = GetAngleSnapDistanceWorld(world);
        var endPos = GetPositionFromLaneCreationPoint(world.LaneSections, endPoint);
        var (comps, arcLen) = placementMode == RoadPlacementMode.Curvy ? GetPathComponentsForCurvyRoadPlacement(start, endPos, mode, snapAngles, snapDist, skipZeroAngleSnap, [mode == "towards angled point" ? NormalizeAngle(start.Angle + Math.PI) : NormalizeAngle(start.Angle)]) : GetPathComponentsForStraightArcRoadPlacement(start, endPos, mode, roadDef.Lanes.Count, minRadius);

        double minCenterRadius = minRadius + roadDef.Lanes.Count * LaneWidth * 0.5;
        if (placementMode == RoadPlacementMode.Curvy && comps.Any(c => c.IsArc && c.RadiusToCenterOfRoad < minCenterRadius)) comps.Clear();
        if (comps.Count == 0 && placementMode == RoadPlacementMode.Curvy && fallbackToStraightArc) (comps, arcLen) = GetPathComponentsForStraightArcRoadPlacement(start, endPos, mode, roadDef.Lanes.Count, minRadius);
        if (comps.Count == 0) return (new ConstructionAction { Exists = false, Why = "arc not possible" }, arcLen);

        var generated = GenerateRoadLaneSectionsAlongPath(comps, roadDef, newIds, startElevation, endElevation);
        bool prohibited = IsRampTooShort(startElevation, endElevation, generated[0].Points.Count);

        var endLocators = new List<LanePointLocator>(generated.Count);
        var steps = new List<ConstructionStep>(generated.Count);
        for (int i = 0; i < generated.Count; i++)
        {
            var sec = generated[i];
            sec.ContinuesFrom = continuesFrom[i];
            sec.ContinuesTo = continuesTo[i];
            steps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = sec, IsProhibited = prohibited });
            endLocators.Add(new LanePointLocator
            {
                LaneSectionId = sec.Id,
                PointIndex = roadDef.Lanes[i].OppositeDirection ? 0 : sec.Points.Count - 1
            });
        }

        return (new ConstructionAction
        {
            Exists = true,
            Steps = steps,
            LaneCreationPointAfter = new LaneCreationPoint
            {
                Type = LaneCreationPointType.SnappedRoadEndOut,
                Locator = endLocators[0],
                AdditionalLanesLeft = 0,
                AdditionalLanesRight = endLocators.Count - 1,
                RoadEndLocators = endLocators,
                AllowedStatus = LaneCreationPointAllowedStatus.Allowed,
                LanesWide = roadDef.Lanes.Count,
            }
        }, arcLen);
    }

    private static HashSet<int> CollectContinuousChain(Dictionary<int, LaneSection> sections, int startId)
    {
        HashSet<int> chain = [];
        int cur = startId;
        for (int i = 0; i < 1000 && chain.Add(cur); i++)
        {
            if (!sections.TryGetValue(cur, out LaneSection s) || !s.ContinuesTo.HasValue) break;
            cur = s.ContinuesTo.Value;
        }
        cur = startId;
        for (int i = 0; i < 1000; i++)
        {
            if (!sections.TryGetValue(cur, out LaneSection s) || !s.ContinuesFrom.HasValue) break;
            cur = s.ContinuesFrom.Value;
            if (!chain.Add(cur)) break;
        }
        return chain;
    }
}
