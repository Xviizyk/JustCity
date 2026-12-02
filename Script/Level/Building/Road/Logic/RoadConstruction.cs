using System;
using System.Collections.Generic;
using System.Linq;
using static JustCity.Script.Level.Building.Road.Logic.RoadCurves;
using static JustCity.Script.Level.Building.Road.Logic.RoadSnapper;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.Logic;

public enum RoadPlacementMode { Straight, Curvy }

public enum LaneCreationPointType
{
    Absolute,
    SnappedRoadEndIn,
    SnappedRoadEndOut,
    GluedPoint,
    Midpoint,
    SnappedIntersectionCenter
}

public enum LaneCreationPointAllowedStatus
{
    Allowed = 0,
    BlockedWrongWayGlue = 1,
    BlockedLanesDontMatch = 2,
    BlockedOverlapsAdjacentJunction = 3,
    BlockedOverlapsBuilding = 4
}

public enum ConstructionStepType
{
    CreateLaneSection,
    SplitLaneSection,
    DeleteLaneSection,
    CreateJunction,
    UpdateJunctionWithNewGluedLanes,
    UpdateIntersectionWithNewGluedLanes,
    UpdateIntersectionWithNewRoadEnd,
    CreateIntersection
}

public class LaneCreationPoint
{
    public LaneCreationPointType Type;
    public double X;
    public double Y;
    public double Elevation;
    public int LanesWide;
    public LanePointLocator Locator;
    public int AdditionalLanesLeft;
    public int AdditionalLanesRight;
    public List<LanePointLocator> RoadEndLocators = [];
    public List<LanePointLocator> SpanEndLocators = [];
    public GluedSide GluedToLocatorOn;
    public int IntersectionId;
    public LaneCreationPointAllowedStatus AllowedStatus;
}

public class ConstructionStep
{
    public ConstructionStepType Type;
    public LaneSection LaneSection;
    public bool IsProhibited;
    public int LaneSectionToSplitId;
    public List<LaneSection> NewLaneSections;
    public bool WasOppositeDirectionInRoadSplit;
    public int LaneSectionId;
    public Junction Junction;
    public int JunctionId;
    public List<LanePointLocator> FullUpdatedLaneEnds;
    public LanePointLocator NewLeftTargetLanePoint;
    public LanePointLocator NewRightTargetLanePoint;
    public int IntersectionId;
    public List<IntersectionRoadEnd> FullUpdatedRoadEnds;
    public Dictionary<int, List<int>> FullUpdatedPhaseGreenLaneIds;
    public IntersectionPhase NewPhase;
}

public class ConstructionAction
{
    public bool Exists;
    public string Why = string.Empty;
    public List<ConstructionStep> Steps = [];
    public LaneCreationPoint LaneCreationPointAfter;
    public LaneCreationPoint OppositeDirectionLaneCreationPointAfter;
    public bool IsGluedAlong;
    public bool CreditsDeletedLanes;
    public string DeniedWhy;
}

public class DraftIdAllocator
{
    private int _nextLaneSectionId = -100000000;
    private int _nextCrossableId = -100010000;
    private int _nextPhaseId = -100020000;

    public int AllocateLaneSectionId() => _nextLaneSectionId--;
    public int AllocateCrossableId() => _nextCrossableId--;
    public int AllocateIntersectionPhaseId() => _nextPhaseId--;
}

public static class RoadConstruction
{

    public const double MinimumTurnRadius = 30.0;
    public const double MaxCurvyRoadArcLength = 4000.0;
    public const int IntersectionPlacementCost = 400;
    public const int JunctionPlacementCost = 200;
    public const double MinimumTurningApproachAngle = 0.4 * Math.PI;
    public const double DefaultDouglasPeuckerTolerance = 0.4;
    public const double MaxCurvySweep = 1.5 * Math.PI;

    public static ConstructionAction GetRoadConstructionAction(WorldState world, RoadDefinition roadDef, LaneCreationPoint startPoint, LaneCreationPoint endPoint)
    {
        if (endPoint.Type == LaneCreationPointType.SnappedRoadEndOut) throw new ArgumentException("SnappedRoadEndOut cannot be end point");
        if (startPoint.Type == LaneCreationPointType.SnappedRoadEndIn) throw new ArgumentException("SnappedRoadEndIn cannot be start point");

        var allocator = new DraftIdAllocator();
        var newIds = new List<int>(roadDef.Lanes.Count);
        for (int i = 0; i < roadDef.Lanes.Count; i++) newIds.Add(allocator.AllocateLaneSectionId());

        if (startPoint.Type == LaneCreationPointType.Absolute && endPoint.Type == LaneCreationPointType.Absolute) return CreateStraightRoad(world, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.Absolute && endPoint.Type == LaneCreationPointType.SnappedRoadEndIn)
        {
            var res = CreateRoadFromAbsoluteToAngledEndIn(world, roadDef, startPoint, endPoint, newIds);
            if (res.Exists) res.LaneCreationPointAfter = null;
            return res;
        }
        if (startPoint.Type == LaneCreationPointType.Absolute && endPoint.Type == LaneCreationPointType.GluedPoint) return CreateRoadFromAbsoluteToGluedPoint(world, allocator, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.Absolute && endPoint.Type == LaneCreationPointType.Midpoint) return CreateRoadFromAbsoluteToMidpoint(world, allocator, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.SnappedRoadEndOut && endPoint.Type == LaneCreationPointType.Absolute) return CreateRoadFromAngledEndOutToAbsolute(world, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.SnappedRoadEndOut && endPoint.Type == LaneCreationPointType.SnappedRoadEndIn)
        {
            var res = CreateRoadBetweenTwoAngledEnds(world, allocator, roadDef, startPoint, endPoint, newIds);
            if (res.Exists) res.LaneCreationPointAfter = null;
            return res;
        }
        if (startPoint.Type == LaneCreationPointType.SnappedRoadEndOut && endPoint.Type == LaneCreationPointType.GluedPoint) return CreateRoadBetweenTwoAngledEnds(world, allocator, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.SnappedRoadEndOut && endPoint.Type == LaneCreationPointType.Midpoint)
        {
            var res = CreateRoadFromAngledEndOutToMidpoint(world, allocator, startPoint, endPoint, roadDef, newIds);
            if (res.Exists) res.LaneCreationPointAfter = null;
            return res;
        }
        if (startPoint.Type == LaneCreationPointType.GluedPoint && endPoint.Type == LaneCreationPointType.Absolute) return CreateRoadFromGluedPointToAbsolute(world, allocator, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.GluedPoint && endPoint.Type == LaneCreationPointType.SnappedRoadEndIn)
        {
            var res = CreateRoadBetweenTwoAngledEnds(world, allocator, roadDef, startPoint, endPoint, newIds);
            if (res.Exists) res.LaneCreationPointAfter = null;
            return res;
        }
        if (startPoint.Type == LaneCreationPointType.GluedPoint && endPoint.Type == LaneCreationPointType.GluedPoint)
        {
            var glued = CreateRoadGluedAlong(world, allocator, roadDef, startPoint, endPoint);
            if (glued.Exists) return glued;
            return CreateRoadBetweenTwoAngledEnds(world, allocator, roadDef, startPoint, endPoint, newIds);
        }
        if (startPoint.Type == LaneCreationPointType.GluedPoint && endPoint.Type == LaneCreationPointType.Midpoint)
        {
            var res = CreateRoadFromAngledEndOutToMidpoint(world, allocator, startPoint, endPoint, roadDef, newIds);
            if (res.Exists) res.LaneCreationPointAfter = null;
            return res;
        }
        if (startPoint.Type == LaneCreationPointType.Midpoint && endPoint.Type == LaneCreationPointType.Absolute) return CreateRoadFromMidpointToAbsolute(world, allocator, roadDef, startPoint, endPoint, newIds);
        if (startPoint.Type == LaneCreationPointType.Midpoint && endPoint.Type == LaneCreationPointType.SnappedRoadEndIn) return CreateRoadFromMidpointToAngledEndIn(world, allocator, startPoint, endPoint, roadDef, newIds);
        if (startPoint.Type == LaneCreationPointType.Midpoint && endPoint.Type == LaneCreationPointType.GluedPoint) return CreateRoadFromMidpointToGluedPoint(world, allocator, startPoint, endPoint, roadDef, newIds);
        if (startPoint.Type == LaneCreationPointType.Midpoint && endPoint.Type == LaneCreationPointType.Midpoint) return CreateRoadFromMidpointToMidpoint(world, allocator, roadDef, startPoint, endPoint, newIds);

        return new ConstructionAction { Exists = false, Why = $"Unhandled {startPoint.Type} -> {endPoint.Type}" };
    }

    public static ConstructionAction CreateStraightRoad(WorldState world, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var p1 = GetPositionFromLaneCreationPoint(world.LaneSections, start);
        var p2 = GetPositionFromLaneCreationPoint(world.LaneSections, end);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));

        var comps = new List<PathComponent>
        {
            new() { IsArc = false, StartX = p1.X, StartY = p1.Y, EndX = p2.X, EndY = p2.Y }
        };
        var generated = GenerateRoadLaneSectionsAlongPath(comps, roadDef, newIds, e1, e2);
        bool prohibited = IsRampTooShort(e1, e2, generated[0].Points.Count);

        var steps = generated.Select(sec => new ConstructionStep
        {
            Type = ConstructionStepType.CreateLaneSection,
            LaneSection = sec,
            IsProhibited = prohibited
        }).ToList();

        var endLocs = generated.Select((sec, i) => new LanePointLocator
        {
            LaneSectionId = sec.Id,
            PointIndex = roadDef.Lanes[i].OppositeDirection ? 0 : sec.Points.Count - 1
        }).ToList();

        return new ConstructionAction
        {
            Exists = true,
            Steps = steps,
            LaneCreationPointAfter = new LaneCreationPoint
            {
                Type = LaneCreationPointType.SnappedRoadEndOut,
                Locator = endLocs[0],
                AdditionalLanesLeft = 0,
                AdditionalLanesRight = endLocs.Count - 1,
                RoadEndLocators = endLocs,
                AllowedStatus = LaneCreationPointAllowedStatus.Allowed,
                LanesWide = roadDef.Lanes.Count,
            }
        };
    }

    private static (double midX, double midY, double angle, List<int?> continuationLanes) GetRoadMidpointAndContinuationLanes(WorldState world, LaneCreationPoint point, RoadDefinition roadDef, bool isStart)
    {
        var lp = GetLanePointFromLocator(world.LaneSections, point.Locator);
        double normalX = -Math.Sin(lp.Angle), normalY = Math.Cos(lp.Angle);
        double midX, midY;
        var cont = new List<int?>(Enumerable.Repeat<int?>(null, roadDef.Lanes.Count));

        if (point.Type == LaneCreationPointType.SnappedRoadEndOut || point.Type == LaneCreationPointType.SnappedRoadEndIn)
        {
            double offset = roadDef.Lanes.Count * LaneWidth / 2.0 - (point.AdditionalLanesLeft * LaneWidth + LaneWidth / 2.0);
            double sign = isStart ? (point.Locator.PointIndex == 0 ? -1.0 : 1.0) : (point.Locator.PointIndex == 0 ? 1.0 : -1.0);
            midX = lp.X + sign * offset * normalX;
            midY = lp.Y + sign * offset * normalY;
            int idx = point.RoadEndLocators.FindIndex(l => l.Equals(point.Locator));
            if (idx >= 0)
            {
                int lo = Math.Max(0, idx - point.AdditionalLanesLeft);
                int hi = Math.Min(point.RoadEndLocators.Count - 1, idx + point.AdditionalLanesRight);
                for (int k = lo; k <= hi; k++)
                {
                    int laneIdx = (k - idx) + point.AdditionalLanesLeft;
                    if (laneIdx >= 0 && laneIdx < cont.Count) cont[laneIdx] = point.RoadEndLocators[k].LaneSectionId;
                }
            }
        }
        else
        {
            double sideSign = GetSideGluedToLocatorOn(world, point) == "left" ? -1.0 : 1.0;
            double dist = (0.5 + roadDef.Lanes.Count / 2.0) * LaneWidth * sideSign;
            midX = lp.X + dist * normalX;
            midY = lp.Y + dist * normalY;
        }

        double ang = isStart ? lp.Angle + (point.Type == LaneCreationPointType.SnappedRoadEndOut && point.Locator.PointIndex == 0 ? Math.PI : 0.0) : lp.Angle + (point.Type == LaneCreationPointType.SnappedRoadEndIn && point.Locator.PointIndex > 0 ? Math.PI : 0.0);

        return (midX, midY, ang, cont);
    }

    public static ConstructionAction CreateRoadFromAngledEndOutToAbsolute(WorldState world, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var (mx, my, ang, cont) = GetRoadMidpointAndContinuationLanes(world, start, roadDef, true);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        return CreateArcToAbsolute(
            world,
            new LanePoint { X = mx, Y = my, Angle = ang },
            end,
            "from angled point",
            roadDef,
            newIds,
            [.. cont.Select((id, i) => !roadDef.Lanes[i].OppositeDirection ? id : null)],
            [.. cont.Select((id, i) => roadDef.Lanes[i].OppositeDirection ? id : null)],
            world.RoadPlacementMode,
            e1, e2,
            ShouldSnapAnglesDuringRoadPlacement(world),
            60.0,
            start.Type == LaneCreationPointType.GluedPoint
        ).action;
    }

    public static ConstructionAction CreateRoadFromAbsoluteToAngledEndIn(WorldState world, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var (mx, my, ang, cont) = GetRoadMidpointAndContinuationLanes(world, end, roadDef, false);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        return CreateArcToAbsolute(
            world,
            new LanePoint { X = mx, Y = my, Angle = ang },
            start,
            "towards angled point",
            roadDef,
            newIds,
            [.. cont.Select((id, i) => roadDef.Lanes[i].OppositeDirection ? id : null)],
            [.. cont.Select((id, i) => !roadDef.Lanes[i].OppositeDirection ? id : null)],
            world.RoadPlacementMode,
            e2, e1,
            ShouldSnapAnglesDuringRoadPlacement(world),
            60.0,
            false
        ).action;
    }

    public static ConstructionAction CreateRoadFromAbsoluteToGluedPoint(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var (mx, my, ang, _) = GetRoadMidpointAndContinuationLanes(world, end, roadDef, false);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        var emptyCont = Enumerable.Repeat<int?>(null, roadDef.Lanes.Count).ToList();

        var (action, arcLength) = CreateArcToAbsolute(world, new LanePoint { X = mx, Y = my, Angle = ang }, start, "towards angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e2, e1, ShouldSnapAnglesDuringRoadPlacement(world), 60.0, false);
        var rev = CreateArcToAbsolute(world, new LanePoint { X = mx, Y = my, Angle = ang + Math.PI }, start, "towards angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e2, e1, ShouldSnapAnglesDuringRoadPlacement(world), 60.0, false);

        var chosen = action;
        bool opp = false;
        if (GetSideGluedToLocatorOn(world, end) != (world.DrivingSide == DrivingSide.Right ? "right" : "left"))
        {
            if (rev.action.Exists && (!action.Exists || rev.arcLength < arcLength))
            {
                chosen = rev.action;
                opp = true;
            }
        }
        if (!chosen.Exists) return chosen;

        var splits = GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, end);
        ApplyEndOnlyGlue(world, end, opp, splits, roadDef, chosen.Steps[0].LaneSection, chosen.Steps[^1].LaneSection, isStartPoint: false);
        return new ConstructionAction
        {
            Exists = true,
            Steps = [.. splits, .. chosen.Steps]
        };
    }

    public static ConstructionAction CreateRoadFromGluedPointToAbsolute(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var (mx, my, ang, _) = GetRoadMidpointAndContinuationLanes(world, start, roadDef, true);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        var emptyCont = Enumerable.Repeat<int?>(null, roadDef.Lanes.Count).ToList();

        var (action, arcLength) = CreateArcToAbsolute(world, new LanePoint { X = mx, Y = my, Angle = ang }, end, "from angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e1, e2, ShouldSnapAnglesDuringRoadPlacement(world), 60.0, true);
        var rev = CreateArcToAbsolute(world, new LanePoint { X = mx, Y = my, Angle = ang + Math.PI }, end, "from angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e1, e2, ShouldSnapAnglesDuringRoadPlacement(world), 60.0, true);

        var chosen = action;
        bool opp = false;
        if (GetSideGluedToLocatorOn(world, start) != (world.DrivingSide == DrivingSide.Right ? "right" : "left"))
        {
            if (rev.action.Exists && (!action.Exists || rev.arcLength < arcLength))
            {
                chosen = rev.action;
                opp = true;
            }
        }
        if (!chosen.Exists) return chosen;

        var splits = GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, start);
        ApplyEndOnlyGlue(world, start, opp, splits, roadDef, chosen.Steps[0].LaneSection, chosen.Steps[^1].LaneSection, isStartPoint: true);
        return new ConstructionAction
        {
            Exists = true,
            Steps = [.. splits, .. chosen.Steps],
            LaneCreationPointAfter = chosen.LaneCreationPointAfter
        };
    }

    public static ConstructionAction CreateRoadBetweenTwoAngledEnds(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var (sx, sy, sang, sCont) = GetRoadMidpointAndContinuationLanes(world, start, roadDef, true);
        var (ex, ey, eang, eCont) = GetRoadMidpointAndContinuationLanes(world, end, roadDef, false);

        var candidates = new List<(ConnectResult conn, bool oppStart, bool oppEnd)>();
        for (int i = 0; i < 4; i++)
        {
            bool oppS = (i & 2) != 0;
            bool oppE = (i & 1) != 0;
            if (start.Type != LaneCreationPointType.GluedPoint && oppS) continue;
            if (end.Type != LaneCreationPointType.GluedPoint && oppE) continue;

            var conn = ConnectDirectedPoints(
                sx, sy, sang + (oppS ? Math.PI : 0),
                ex, ey, eang + (oppE ? Math.PI : 0),
                MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0,
                world.RoadPlacementMode == RoadPlacementMode.Straight &&
                start.Type == LaneCreationPointType.SnappedRoadEndOut &&
                end.Type == LaneCreationPointType.SnappedRoadEndIn);
            if (conn.Success) candidates.Add((conn, oppS, oppE));
        }

        if (candidates.Count == 0) return new ConstructionAction { Exists = false, Why = "angled roads too difficult to connect" };

        var best = candidates.OrderBy(c => c.conn.TotalDistance).First();
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        var generated = GenerateRoadLaneSectionsAlongPath(best.conn.PathComponents, roadDef, newIds, e1, e2);
        bool prohibited = IsRampTooShort(e1, e2, generated[0].Points.Count);

        var steps = new List<ConstructionStep>();
        for (int i = 0; i < generated.Count; i++)
        {
            var sec = generated[i];
            if (start.Type == LaneCreationPointType.SnappedRoadEndOut)
            {
                if (roadDef.Lanes[i].OppositeDirection) sec.ContinuesTo = sCont[i];
                else sec.ContinuesFrom = sCont[i];
            }
            if (end.Type == LaneCreationPointType.SnappedRoadEndIn)
            {
                if (roadDef.Lanes[i].OppositeDirection) sec.ContinuesFrom = eCont[i];
                else sec.ContinuesTo = eCont[i];
            }
            steps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = sec, IsProhibited = prohibited });
        }

        bool startGlue = start.Type == LaneCreationPointType.GluedPoint;
        bool endGlue = end.Type == LaneCreationPointType.GluedPoint;

        if (startGlue && endGlue)
        {
            var startSpan = GetGluedLaneSpan(world.LaneSections, world.DrivingSide, start.Locator, "all glued lane points", start.Locator.LaneSectionId);
            int endEntryIdx = startSpan.FindIndex(e => e.Locator.LaneSectionId == end.Locator.LaneSectionId);
            if (endEntryIdx != -1)
            {
                var startSec = world.LaneSections[start.Locator.LaneSectionId];
                var endSec = world.LaneSections[end.Locator.LaneSectionId];
                bool startInner = start.Locator.PointIndex > 0 && start.Locator.PointIndex < startSec.Points.Count - 1;
                bool endInner = end.Locator.PointIndex > 0 && end.Locator.PointIndex < endSec.Points.Count - 1;

                int endInStartFrame = startSpan[endEntryIdx].DirectionOfTravel == 1 ? end.Locator.PointIndex : endSec.Points.Count - 1 - end.Locator.PointIndex;

                var locators = new List<LanePointLocator>();
                if (startInner) locators.Add(start.Locator);
                if (endInner && (!startInner || endInStartFrame != start.Locator.PointIndex)) locators.Add(new LanePointLocator { LaneSectionId = start.Locator.LaneSectionId, PointIndex = endInStartFrame });

                var sharedSplits = locators.Count > 0 ? SplitRoad(world, allocator, locators) : [];
                List<ConstructionStep> SelectPair(int targetIdx, bool active)
                {
                    if (!active || sharedSplits.Count == 0) return [];
                    var sorted = locators.Select(l => l.PointIndex).Distinct().OrderBy(i => i).ToList();
                    if (sorted.Count == 1) return sharedSplits;
                    int k = sorted.IndexOf(targetIdx);
                    return [.. sharedSplits.Select(s =>
                    {
                        int baseIdx = s.WasOppositeDirectionInRoadSplit ? s.NewLaneSections.Count - 2 - k : k;
                        return new ConstructionStep
                        {
                            Type = ConstructionStepType.SplitLaneSection,
                            LaneSectionToSplitId = s.LaneSectionToSplitId,
                            WasOppositeDirectionInRoadSplit = s.WasOppositeDirectionInRoadSplit,
                            NewLaneSections = [s.NewLaneSections[baseIdx], s.NewLaneSections[baseIdx + 1]]
                        };
                    })];
                }

                ApplyEndOnlyGlue(world, start, best.oppStart, SelectPair(start.Locator.PointIndex, startInner), roadDef, steps[0].LaneSection, steps[^1].LaneSection, isStartPoint: true);
                ApplyEndOnlyGlue(world, end, best.oppEnd, SelectPair(endInStartFrame, endInner), roadDef, steps[0].LaneSection, steps[^1].LaneSection, isStartPoint: false);

                return new ConstructionAction
                {
                    Exists = true,
                    Steps = [.. sharedSplits, .. steps]
                };
            }
        }

        var splitS = startGlue ? GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, start) : [];
        var splitE = endGlue ? GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, end) : [];

        if (startGlue) ApplyEndOnlyGlue(world, start, best.oppStart, splitS, roadDef, steps[0].LaneSection, steps[^1].LaneSection, isStartPoint: true);
        if (endGlue) ApplyEndOnlyGlue(world, end, best.oppEnd, splitE, roadDef, steps[0].LaneSection, steps[^1].LaneSection, isStartPoint: false);

        return new ConstructionAction
        {
            Exists = true,
            Steps = [.. splitS, .. splitE, .. steps]
        };
    }

    public static ConstructionAction CreateRoadFromAbsoluteToMidpoint(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var hostLoc = GetMidpointLocatorCloserTo(world.LaneSections, end, start.X, start.Y);
        var hostPt = GetLanePointFromLocator(world.LaneSections, hostLoc);
        double approach = Math.Atan2(hostPt.Y - start.Y, hostPt.X - start.X);
        double rel = NormalizeAngle(approach - hostPt.Angle);

        List<ConstructionStep> roadSteps;
        if (Math.Abs(rel) < MinimumTurningApproachAngle || Math.Abs(NormalizeAngle(rel + Math.PI)) < MinimumTurningApproachAngle)
        {
            double targetAng = Math.Abs(NormalizeAngle(rel + Math.PI)) < Math.Abs(rel) ? NormalizeAngle(hostPt.Angle + Math.PI + (rel > 0 ? -MinimumTurningApproachAngle : MinimumTurningApproachAngle)) : NormalizeAngle(hostPt.Angle + (rel > 0 ? MinimumTurningApproachAngle : -MinimumTurningApproachAngle));
            double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
            double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
            var emptyCont = Enumerable.Repeat<int?>(null, roadDef.Lanes.Count).ToList();
            var (action, arcLength) = CreateArcToAbsolute(world, new LanePoint { X = hostPt.X, Y = hostPt.Y, Angle = targetAng }, start, "towards angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e2, e1, ShouldSnapAnglesDuringRoadPlacement(world), 100.0, false);
            if (!action.Exists) return action;
            roadSteps = action.Steps;
        }
        else
        {
            roadSteps = CreateStraightRoad(world, roadDef, start, end, newIds).Steps;
        }

        return AttachJunctionsAtEnds(world, allocator, roadDef, null, end, roadSteps, newIds);
    }

    public static ConstructionAction CreateRoadFromMidpointToAbsolute(
        WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var hostLoc = GetMidpointLocatorCloserTo(world.LaneSections, start, end.X, end.Y);
        var hostPt = GetLanePointFromLocator(world.LaneSections, hostLoc);
        double depart = Math.Atan2(end.Y - hostPt.Y, end.X - hostPt.X);
        double rel = NormalizeAngle(depart - hostPt.Angle);

        List<ConstructionStep> roadSteps;
        if (Math.Abs(rel) < MinimumTurningApproachAngle || Math.Abs(NormalizeAngle(rel + Math.PI)) < MinimumTurningApproachAngle)
        {
            double startAng = Math.Abs(NormalizeAngle(rel + Math.PI)) < Math.Abs(rel) ? NormalizeAngle(hostPt.Angle + Math.PI + (rel > 0 ? -MinimumTurningApproachAngle : MinimumTurningApproachAngle)) : NormalizeAngle(hostPt.Angle + (rel > 0 ? MinimumTurningApproachAngle : -MinimumTurningApproachAngle));
            double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
            double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
            var emptyCont = Enumerable.Repeat<int?>(null, roadDef.Lanes.Count).ToList();
            var (action, arcLength) = CreateArcToAbsolute(world, new LanePoint { X = hostPt.X, Y = hostPt.Y, Angle = startAng }, end, "from angled point", roadDef, newIds, emptyCont, emptyCont, world.RoadPlacementMode, e1, e2, ShouldSnapAnglesDuringRoadPlacement(world), 100.0, false);
            if (!action.Exists) return action;
            roadSteps = action.Steps;
        }
        else roadSteps = CreateStraightRoad(world, roadDef, start, end, newIds).Steps;

        return AttachJunctionsAtEnds(world, allocator, roadDef, start, null, roadSteps, newIds);
    }

    public static ConstructionAction CreateRoadFromAngledEndOutToMidpoint(WorldState world, DraftIdAllocator allocator, LaneCreationPoint start, LaneCreationPoint end, RoadDefinition roadDef, List<int> newIds)
    {
        var startPt = GetLanePointFromLocator(world.LaneSections, start.Locator);
        var hostLoc = GetMidpointLocatorCloserTo(world.LaneSections, end, startPt.X, startPt.Y);
        var hostPt = GetLanePointFromLocator(world.LaneSections, hostLoc);
        var absEnd = new LaneCreationPoint { Type = LaneCreationPointType.Absolute, X = hostPt.X, Y = hostPt.Y, Elevation = Math.Round(hostPt.Elevation), LanesWide = 1 };

        var (mx, my, ang, cont) = GetRoadMidpointAndContinuationLanes(world, start, roadDef, true);
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));

        List<ConstructionStep> curveSteps = null;
        bool oppStart = false;

        void TryArc(bool opp)
        {
            var emptyCont = Enumerable.Repeat<int?>(null, roadDef.Lanes.Count).ToList();
            var fromCont = opp ? emptyCont : cont.Select((id, i) => !roadDef.Lanes[i].OppositeDirection ? id : null).ToList();
            var toCont = opp ? emptyCont : cont.Select((id, i) => roadDef.Lanes[i].OppositeDirection ? id : null).ToList();
            var (arc, _) = CreateArcToAbsolute(
                world,
                new LanePoint { X = mx, Y = my, Angle = ang + (opp ? Math.PI : 0.0) },
                absEnd,
                "from angled point",
                roadDef,
                newIds,
                fromCont,
                toCont,
                world.RoadPlacementMode,
                e1, e2,
                ShouldSnapAnglesDuringRoadPlacement(world),
                60.0,
                start.Type == LaneCreationPointType.GluedPoint
            );
            if (arc.Exists && arc.Steps.Count > 0)
            {
                var pts = arc.Steps[0].LaneSection.Points;
                double endA = pts[roadDef.Lanes[0].OppositeDirection ? 0 : pts.Count - 1].Angle;
                double diff = Math.Abs(NormalizeAngle(endA - hostPt.Angle));
                if (diff > Math.PI / 3.0 && diff < 2.0 * Math.PI / 3.0)
                {
                    curveSteps = arc.Steps;
                    oppStart = opp;
                }
            }
        }

        TryArc(false);
        if (curveSteps == null && start.Type == LaneCreationPointType.GluedPoint) TryArc(true);

        if (curveSteps == null)
        {
            double[] candidateOffsets = { Math.PI / 3.0, -Math.PI / 3.0, 2.0 * Math.PI / 3.0, -2.0 * Math.PI / 3.0 };
            double bestAngle = hostPt.Angle + candidateOffsets[0];
            double bestD = double.PositiveInfinity;
            foreach (double off in candidateOffsets)
            {
                double a = hostPt.Angle + off;
                double d = Math.Sqrt((startPt.X - hostPt.X + Math.Cos(a) * LaneWidth) * (startPt.X - hostPt.X + Math.Cos(a) * LaneWidth) + (startPt.Y - hostPt.Y + Math.Sin(a) * LaneWidth) * (startPt.Y - hostPt.Y + Math.Sin(a) * LaneWidth));
                if (d < bestD) { bestD = d; bestAngle = a; }
            }

            var connFwd = ConnectDirectedPoints(mx, my, ang, hostPt.X, hostPt.Y, bestAngle, MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0);
            var connRev = start.Type == LaneCreationPointType.GluedPoint ? ConnectDirectedPoints(mx, my, ang + Math.PI, hostPt.X, hostPt.Y, bestAngle, MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0) : default;

            bool useRev = connRev.Success && (!connFwd.Success || connRev.TotalDistance < connFwd.TotalDistance);
            var conn = useRev ? connRev : connFwd;
            if (!conn.Success) return new ConstructionAction { Exists = false, Why = "cannot connect to midpoint" };
            oppStart = useRev;

            var gen = GenerateRoadLaneSectionsAlongPath(conn.PathComponents, roadDef, newIds, e1, e2);
            bool prohibited = IsRampTooShort(e1, e2, gen[0].Points.Count);
            curveSteps = [];
            for (int i = 0; i < gen.Count; i++)
            {
                if (start.Type != LaneCreationPointType.GluedPoint)
                {
                    if (roadDef.Lanes[i].OppositeDirection) gen[i].ContinuesTo = cont[i];
                    else gen[i].ContinuesFrom = cont[i];
                }
                curveSteps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = gen[i], IsProhibited = prohibited });
            }
        }

        var built = AttachJunctionsAtEnds(world, allocator, roadDef, null, end, curveSteps, newIds);
        if (!built.Exists || start.Type != LaneCreationPointType.GluedPoint) return built;

        var created = built.Steps.Where(st => st.Type == ConstructionStepType.CreateLaneSection).ToList();
        if (created.Count == 0) return built;
        var splits = GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, start);
        ApplyEndOnlyGlue(world, start, oppStart, splits, roadDef, created[0].LaneSection, created[^1].LaneSection, isStartPoint: true);
        built.Steps = [.. splits, .. built.Steps];
        return built;
    }

    public static ConstructionAction CreateRoadFromMidpointToAngledEndIn(WorldState world, DraftIdAllocator allocator, LaneCreationPoint start, LaneCreationPoint end, RoadDefinition roadDef, List<int> newIds)
    {
        var endPt = GetLanePointFromLocator(world.LaneSections, end.Locator);
        var hostLoc = GetMidpointLocatorCloserTo(world.LaneSections, start, endPt.X, endPt.Y);
        var hostPt = GetLanePointFromLocator(world.LaneSections, hostLoc);
        var absStart = new LaneCreationPoint { Type = LaneCreationPointType.Absolute, X = hostPt.X, Y = hostPt.Y, Elevation = Math.Round(hostPt.Elevation), LanesWide = 1 };

        var arc = CreateRoadFromAbsoluteToAngledEndIn(world, roadDef, absStart, end, newIds);
        List<ConstructionStep> curveSteps = null;
        if (arc.Exists && arc.Steps.Count > 0)
        {
            var pts = arc.Steps[0].LaneSection.Points;
            double startA = pts[roadDef.Lanes[0].OppositeDirection ? pts.Count - 1 : 0].Angle;
            double diff = Math.Abs(NormalizeAngle(startA - hostPt.Angle));
            if (diff > Math.PI / 3.0 && diff < 2.0 * Math.PI / 3.0)
                curveSteps = arc.Steps;
        }

        if (curveSteps == null)
        {
            var (mx, my, ang, cont) = GetRoadMidpointAndContinuationLanes(world, end, roadDef, false);
            double[] candidateOffsets = { Math.PI / 3.0, -Math.PI / 3.0, 2.0 * Math.PI / 3.0, -2.0 * Math.PI / 3.0 };
            double bestAngle = hostPt.Angle + candidateOffsets[0];
            double bestD = double.PositiveInfinity;
            foreach (double off in candidateOffsets)
            {
                double a = hostPt.Angle + off;
                double d = Math.Sqrt((endPt.X - hostPt.X - Math.Cos(a) * LaneWidth) * (endPt.X - hostPt.X - Math.Cos(a) * LaneWidth) +
                                        (endPt.Y - hostPt.Y - Math.Sin(a) * LaneWidth) * (endPt.Y - hostPt.Y - Math.Sin(a) * LaneWidth));
                if (d < bestD) { bestD = d; bestAngle = a; }
            }

            var conn = ConnectDirectedPoints(hostPt.X, hostPt.Y, bestAngle, mx, my, ang, MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0);
            if (!conn.Success) return new ConstructionAction { Exists = false, Why = "cannot connect from midpoint" };

            double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
            double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
            var gen = GenerateRoadLaneSectionsAlongPath(conn.PathComponents, roadDef, newIds, e1, e2);
            bool prohibited = IsRampTooShort(e1, e2, gen[0].Points.Count);
            curveSteps = [];
            for (int i = 0; i < gen.Count; i++)
            {
                if (roadDef.Lanes[i].OppositeDirection) gen[i].ContinuesFrom = cont[i];
                else gen[i].ContinuesTo = cont[i];
                curveSteps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = gen[i], IsProhibited = prohibited });
            }
        }

        return AttachJunctionsAtEnds(world, allocator, roadDef, start, null, curveSteps, newIds);
    }

    public static ConstructionAction CreateRoadFromMidpointToGluedPoint(WorldState world, DraftIdAllocator allocator, LaneCreationPoint start, LaneCreationPoint end, RoadDefinition roadDef, List<int> newIds)
    {
        var endPt = GetLanePointFromLocator(world.LaneSections, end.Locator);
        var hostLoc = GetMidpointLocatorCloserTo(world.LaneSections, start, endPt.X, endPt.Y);
        var hostPt = GetLanePointFromLocator(world.LaneSections, hostLoc);
        var (mx, my, ang, _) = GetRoadMidpointAndContinuationLanes(world, end, roadDef, false);

        double minTurn = MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0;
        var candidates = new List<(ConnectResult conn, bool oppEnd)>();
        foreach (double startOffset in new[] { Math.PI / 2.0, -Math.PI / 2.0 })
        {
            foreach (bool opp in new[] { false, true })
            {
                var c = ConnectDirectedPoints(hostPt.X, hostPt.Y, hostPt.Angle + startOffset, mx, my, ang + (opp ? Math.PI : 0.0), minTurn);
                if (c.Success) candidates.Add((c, opp));
            }
        }
        if (candidates.Count == 0) return new ConstructionAction { Exists = false, Why = "cannot connect midpoint to glued point" };

        var best = candidates.OrderBy(c => c.conn.TotalDistance).First();
        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        var gen = GenerateRoadLaneSectionsAlongPath(best.conn.PathComponents, roadDef, newIds, e1, e2);
        bool prohibited = IsRampTooShort(e1, e2, gen[0].Points.Count);
        var steps = gen.Select(s => new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = s, IsProhibited = prohibited }).ToList();

        var withJunc = AttachJunctionsAtEnds(world, allocator, roadDef, start, null, steps, newIds);
        if (!withJunc.Exists) return withJunc;

        var splits = GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(world, allocator, end);
        var firstCreated = withJunc.Steps.First(s => s.Type == ConstructionStepType.CreateLaneSection).LaneSection;
        var lastCreated = withJunc.Steps.Last(s => s.Type == ConstructionStepType.CreateLaneSection).LaneSection;
        ApplyEndOnlyGlue(world, end, best.oppEnd, splits, roadDef, firstCreated, lastCreated, isStartPoint: false);

        return new ConstructionAction { Exists = true, Steps = [.. withJunc.Steps, .. splits] };
    }

    public static ConstructionAction CreateRoadFromMidpointToMidpoint(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint start, LaneCreationPoint end, List<int> newIds)
    {
        var pStart = GetPositionFromLaneCreationPoint(world.LaneSections, start);
        var pEnd = GetPositionFromLaneCreationPoint(world.LaneSections, end);
        var pt1 = GetLanePointFromLocator(world.LaneSections, GetMidpointLocatorCloserTo(world.LaneSections, start, pEnd.X, pEnd.Y));
        var pt2 = GetLanePointFromLocator(world.LaneSections, GetMidpointLocatorCloserTo(world.LaneSections, end, pStart.X, pStart.Y));

        double chord = Math.Atan2(pt2.Y - pt1.Y, pt2.X - pt1.X);
        bool ok1 = Math.Abs(NormalizeAngle(chord - pt1.Angle)) >= MinimumTurningApproachAngle && Math.Abs(NormalizeAngle(chord - pt1.Angle + Math.PI)) >= MinimumTurningApproachAngle;
        bool ok2 = Math.Abs(NormalizeAngle(chord - pt2.Angle)) >= MinimumTurningApproachAngle && Math.Abs(NormalizeAngle(chord - pt2.Angle + Math.PI)) >= MinimumTurningApproachAngle;

        if (ok1 && ok2)
        {
            var straight = CreateStraightRoad(world, roadDef, start, end, newIds);
            return AttachJunctionsAtEnds(world, allocator, roadDef, start, end, straight.Steps, newIds);
        }

        double ClampToMinTurn(double hostA, double desiredA)
        {
            double a = NormalizeAngle(hostA + MinimumTurningApproachAngle);
            double b = NormalizeAngle(hostA - MinimumTurningApproachAngle);
            return Math.Abs(NormalizeAngle(a - desiredA)) <= Math.Abs(NormalizeAngle(b - desiredA)) ? a : b;
        }

        double a1 = ok1 ? chord : ClampToMinTurn(pt1.Angle, chord);
        double a2 = ok2 ? chord : ClampToMinTurn(pt2.Angle, chord);

        var conn = ConnectDirectedPoints(pt1.X, pt1.Y, a1, pt2.X, pt2.Y, a2, MinimumTurnRadius + LaneWidth * roadDef.Lanes.Count / 2.0);
        if (!conn.Success) return new ConstructionAction { Exists = false, Why = "could not connect" };

        double e1 = Math.Round(GetElevationFromLaneCreationPoint(world, start));
        double e2 = Math.Round(GetElevationFromLaneCreationPoint(world, end));
        var gen = GenerateRoadLaneSectionsAlongPath(conn.PathComponents, roadDef, newIds, e1, e2);
        bool prohibited = IsRampTooShort(e1, e2, gen[0].Points.Count);
        var steps = gen.Select(s => new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = s, IsProhibited = prohibited }).ToList();

        return AttachJunctionsAtEnds(world, allocator, roadDef, start, end, steps, newIds);
    }

    private static ConstructionAction AttachJunctionsAtEnds(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint startMidpoint, LaneCreationPoint endMidpoint, List<ConstructionStep> roadSteps, List<int> newIds)
    {
        bool hasStart = startMidpoint != null;
        bool hasEnd = endMidpoint != null;
        int minChop = (int)Math.Ceiling(MinJunctionChopDistance / LanePointSpacing);
        int maxChop = (int)Math.Ceiling(((roadDef.Lanes.Count == 1 ? 2.25 : 1.5) * LaneWidth * roadDef.Lanes.Count) / LanePointSpacing);

        int startLen = hasStart ? minChop : 0;
        int endLen = hasEnd ? minChop : 0;
        double overlapThreshold = Math.Max(MinJunctionChopDistance, LaneWidth * (1.0 + 0.1 * roadSteps.Count * (2.0 / 3.0)));

        var newIdSet = new HashSet<int>(newIds);
        for (int laneIdx = 0; laneIdx < roadSteps.Count; laneIdx++)
        {
            var pts = roadSteps[laneIdx].LaneSection.Points;
            bool opp = roadDef.Lanes[laneIdx].OppositeDirection;
            int sIdx = opp ? pts.Count - 1 : 0;
            int eIdx = opp ? 0 : pts.Count - 1;

            for (int i = 0; i < pts.Count; i++)
            {
                bool nearStart = hasStart && Math.Sqrt((pts[i].X - pts[sIdx].X) * (pts[i].X - pts[sIdx].X) + (pts[i].Y - pts[sIdx].Y) * (pts[i].Y - pts[sIdx].Y)) <= 1.5 * maxChop * LanePointSpacing;
                bool nearEnd = hasEnd && Math.Sqrt((pts[i].X - pts[eIdx].X) * (pts[i].X - pts[eIdx].X) + (pts[i].Y - pts[eIdx].Y) * (pts[i].Y - pts[eIdx].Y)) <= 1.5 * maxChop * LanePointSpacing;
                if (!nearStart && !nearEnd) continue;

                if (!HitsExistingLane(world, newIdSet, pts[i], overlapThreshold)) continue;

                int fromStart = opp ? pts.Count - i : i + 1;
                int fromEnd = opp ? i + 1 : pts.Count - i;
                if (nearStart && nearEnd)
                {
                    if (fromStart <= fromEnd) startLen = Math.Max(startLen, fromStart);
                    else endLen = Math.Max(endLen, fromEnd);
                }
                else if (nearStart) startLen = Math.Max(startLen, fromStart);
                else endLen = Math.Max(endLen, fromEnd);
            }
        }

        if ((hasStart && startLen > maxChop) || (hasEnd && endLen > maxChop)) return new ConstructionAction { Exists = false, Why = "cannot create junction" };
        if (roadSteps.Any(s => startLen + endLen >= s.LaneSection.Points.Count - 1)) return new ConstructionAction { Exists = false, Why = "road too short for junction" };

        var trimmedPoints = new List<List<LanePoint>>(roadSteps.Count);
        for (int i = 0; i < roadSteps.Count; i++)
        {
            var orig = roadSteps[i].LaneSection.Points;
            bool opp = roadDef.Lanes[i].OppositeDirection;
            int lo = opp ? endLen : startLen;
            int hi = opp ? orig.Count - startLen : orig.Count - endLen;
            var slice = orig.GetRange(lo, hi - lo);
            double e0 = orig[0].Elevation, e1 = orig[^1].Elevation;
            for (int k = 0; k < slice.Count; k++)
            {
                var p = slice[k];
                p.Elevation = slice.Count == 1 ? (lo == 0 ? e0 : e1) : SmoothstepElevation(k / (double)(slice.Count - 1), e0, e1);
                slice[k] = p;
            }
            trimmedPoints.Add(slice);
        }

        var reGlued = AddGlueToRoadLanes(trimmedPoints, roadDef, newIds);
        var outSteps = new List<ConstructionStep>();
        for (int i = 0; i < roadSteps.Count; i++)
        {
            var sec = roadSteps[i].LaneSection;
            sec.Points = reGlued[i].Points;
            sec.LeftGluedLaneSectionId = reGlued[i].LeftGluedLaneSectionId;
            sec.RightGluedLaneSectionId = reGlued[i].RightGluedLaneSectionId;
            sec.OppositeDirectionGluedLaneSectionId = reGlued[i].OppositeDirectionGluedLaneSectionId;
            outSteps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = sec, IsProhibited = roadSteps[i].IsProhibited });
        }

        Junction BuildJunctionForEnd(LaneCreationPoint mp, bool isStart)
        {
            var span = GetGluedLaneSpan(world.LaneSections, world.DrivingSide, mp.SpanEndLocators[0], "all glued lane points", null);
            if (span.Count == 0) return null;
            var p0 = GetLanePointFromLocator(world.LaneSections, span[0].Locator);
            var p1 = GetLanePointFromLocator(world.LaneSections, span[^1].Locator);
            double spanAng = span.Count > 1 ? Math.Atan2(p1.Y - p0.Y, p1.X - p0.X) : p0.Angle + Math.PI / 2.0;

            bool endAtTip = !roadDef.Lanes[0].OppositeDirection;
            if (isStart) endAtTip = !endAtTip;
            var firstPts = outSteps[0].LaneSection.Points;
            int tipIdx = endAtTip ? firstPts.Count - 1 : 0;
            int prevIdx = endAtTip ? firstPts.Count - 2 : 1;
            double roadAng = Math.Atan2(firstPts[tipIdx].Y - firstPts[prevIdx].Y, firstPts[tipIdx].X - firstPts[prevIdx].X);
            bool awayFromCurve = Math.Abs(NormalizeAngle(roadAng - spanAng)) < Math.PI / 2.0;
            var joinLoc = awayFromCurve ? span[0].Locator : span[^1].Locator;
            var joinPt = GetLanePointFromLocator(world.LaneSections, joinLoc);
            var jDir = NormalizeAngle(roadAng - joinPt.Angle) > 0 ? JunctionDirection.Left : JunctionDirection.Right;

            var mouthPts = outSteps.Select((s, idx) =>
            {
                bool tip = !roadDef.Lanes[idx].OppositeDirection;
                if (isStart) tip = !tip;
                return s.LaneSection.Points[tip ? s.LaneSection.Points.Count - 1 : 0];
            }).ToList();

            var fwd = WalkFromLocatorOutsideBand(joinLoc, mouthPts, world.LaneSections, forward: true);
            var bwd = WalkFromLocatorOutsideBand(joinLoc, mouthPts, world.LaneSections, forward: false);
            if (!fwd.HasValue || !bwd.HasValue) return null;

            var laneEnds = outSteps.Select((s, idx) => new LanePointLocator
            {
                LaneSectionId = s.LaneSection.Id,
                PointIndex = roadDef.Lanes[idx].OppositeDirection == isStart ? s.LaneSection.Points.Count - 1 : 0
            }).ToList();
            if (isStart) laneEnds.Reverse();

            return new Junction
            {
                Id = allocator.AllocateCrossableId(),
                Direction = jDir,
                LeftTargetLanePoint = jDir == JunctionDirection.Left ? fwd.Value : bwd.Value,
                RightTargetLanePoint = jDir == JunctionDirection.Left ? bwd.Value : fwd.Value,
                LaneEnds = laneEnds
            };
        }

        if (hasStart)
        {
            var j = BuildJunctionForEnd(startMidpoint, true);
            if (j == null) return new ConstructionAction { Exists = false, Why = "cannot create start junction" };
            outSteps.Add(new ConstructionStep { Type = ConstructionStepType.CreateJunction, Junction = j });
        }
        if (hasEnd)
        {
            var j = BuildJunctionForEnd(endMidpoint, false);
            if (j == null) return new ConstructionAction { Exists = false, Why = "cannot create end junction" };
            outSteps.Add(new ConstructionStep { Type = ConstructionStepType.CreateJunction, Junction = j });
        }

        return new ConstructionAction { Exists = true, Steps = outSteps };
    }

    private static bool HitsExistingLane(WorldState world, HashSet<int> skip, LanePoint p, double radius)
    {
        double rSq = radius * radius;
        if (world.SpatialIndex == null)
        {
            foreach (var kv in world.LaneSections)
            {
                if (skip.Contains(kv.Key)) continue;
                foreach (var ep in kv.Value.Points)
                {
                    double dx = p.X - ep.X, dy = p.Y - ep.Y;
                    if (dx * dx + dy * dy < rSq) return true;
                }
            }
            return false;
        }

        List<RoadIndex.Entry> near = [];
        world.SpatialIndex.Query(p.X, p.Y, radius, near);
        foreach (RoadIndex.Entry e in near)
        {
            if (skip.Contains(e.Section) || !world.LaneSections.TryGetValue(e.Section, out LaneSection other) || e.Index >= other.Points.Count) continue;
            LanePoint ep = other.Points[e.Index];
            double dx = p.X - ep.X, dy = p.Y - ep.Y;
            if (dx * dx + dy * dy < rSq) return true;
        }
        return false;
    }

    private static LanePointLocator? WalkFromLocatorOutsideBand(LanePointLocator start, List<LanePoint> mouthPoints, Dictionary<int, LaneSection> laneSections, bool forward)
    {
        double threshold = 1.6 * LaneWidth * (2.0 / 3.0);
        double MinPerpDist(LanePoint pt)
        {
            double min = double.PositiveInfinity;
            foreach (var mp in mouthPoints)
            {
                double perpAng = mp.Angle + Math.PI / 2.0;
                double d = Math.Abs((pt.X - mp.X) * Math.Cos(perpAng) + (pt.Y - mp.Y) * Math.Sin(perpAng));
                if (d < min) min = d;
            }
            return min;
        }

        bool startInside = MinPerpDist(GetLanePointFromLocator(laneSections, start)) <= threshold;
        bool seenInside = startInside;
        var cur = start;

        for (int step = 0; step < 2500; step++)
        {
            var next = forward ? GetNextPoint(laneSections, cur) : GetPreviousPoint(laneSections, cur);
            if (!next.HasValue) return startInside && step >= 1 ? cur : null;
            cur = next.Value;
            double dist = MinPerpDist(GetLanePointFromLocator(laneSections, cur));
            bool inside = dist <= threshold;
            if (inside) seenInside = true;
            if (startInside ? (seenInside && !inside) : dist > threshold)
                return cur;
        }
        return null;
    }

    public static List<ConstructionStep> SplitRoad(WorldState world, DraftIdAllocator allocator, List<LanePointLocator> locators)
    {
        if (locators.Count == 0) return [];
        int hostId = locators[0].LaneSectionId;
        var host = world.LaneSections[hostId];
        if (host.Points.Count < 3) return [];
        var sortedIndices = locators.Select(l => Math.Clamp(l.PointIndex, 1, host.Points.Count - 2)).Distinct().OrderBy(i => i).ToList();
        if (sortedIndices.Count == 0) return [];

        var span = GetGluedLaneSpan(world.LaneSections, world.DrivingSide, new LanePointLocator { LaneSectionId = hostId, PointIndex = sortedIndices[0] }, "all glued lane points", hostId);
        if (span.Count == 0 || span.Any(e => !world.LaneSections.TryGetValue(e.Locator.LaneSectionId, out var s) || s.Points.Count < sortedIndices.Count + 2)) return [];

        var idMatrix = span.Select(_ => Enumerable.Range(0, sortedIndices.Count + 1).Select(__ => allocator.AllocateLaneSectionId()).ToList()).ToList();
        var splitSteps = new List<ConstructionStep>();

        for (int sIdx = 0; sIdx < span.Count; sIdx++)
        {
            var sec = world.LaneSections[span[sIdx].Locator.LaneSectionId];
            var pieces = new List<LaneSection>();
            int cursor = 0;

            for (int k = 0; k <= sortedIndices.Count; k++)
            {
                int splitPt = k < sortedIndices.Count ? Math.Clamp(span[sIdx].DirectionOfTravel == 1 ? sortedIndices[k] : sec.Points.Count - 1 - sortedIndices[sortedIndices.Count - 1 - k], cursor + 1, sec.Points.Count - 2) : sec.Points.Count - 1;

                var ptSlice = sec.Points.GetRange(cursor, splitPt - cursor + 1);
                cursor = splitPt;

                pieces.Add(new LaneSection
                {
                    Id = idMatrix[sIdx][k],
                    Points = ptSlice,
                    ContinuesFrom = k == 0 ? sec.ContinuesFrom : idMatrix[sIdx][k - 1],
                    ContinuesTo = k == sortedIndices.Count ? sec.ContinuesTo : idMatrix[sIdx][k + 1],
                    JunctionIdAtStart = k == 0 ? sec.JunctionIdAtStart : null,
                    JunctionIdAtEnd = k == sortedIndices.Count ? sec.JunctionIdAtEnd : null,
                    IntersectionIdAtStart = k == 0 ? sec.IntersectionIdAtStart : null,
                    IntersectionIdAtEnd = k == sortedIndices.Count ? sec.IntersectionIdAtEnd : null,
                    IsSmallRoundabout = sec.IsSmallRoundabout
                });
            }

            for (int k = 0; k <= sortedIndices.Count; k++)
            {
                var piece = pieces[k];
                if (sIdx > 0)
                {
                    if (span[sIdx].DirectionOfTravel == -1)
                    {
                        if (span[sIdx - 1].DirectionOfTravel == -1) piece.RightGluedLaneSectionId = idMatrix[sIdx - 1][k];
                        else piece.OppositeDirectionGluedLaneSectionId = idMatrix[sIdx - 1][sortedIndices.Count - k];
                    }
                    else
                    {
                        if (span[sIdx - 1].DirectionOfTravel == -1) piece.OppositeDirectionGluedLaneSectionId = idMatrix[sIdx - 1][sortedIndices.Count - k];
                        else piece.LeftGluedLaneSectionId = idMatrix[sIdx - 1][k];
                    }
                }
                if (sIdx < span.Count - 1)
                {
                    if (span[sIdx].DirectionOfTravel == -1)
                    {
                        if (span[sIdx + 1].DirectionOfTravel == -1) piece.LeftGluedLaneSectionId = idMatrix[sIdx + 1][k];
                        else piece.OppositeDirectionGluedLaneSectionId = idMatrix[sIdx + 1][sortedIndices.Count - k];
                    }
                    else
                    {
                        if (span[sIdx + 1].DirectionOfTravel == -1) piece.OppositeDirectionGluedLaneSectionId = idMatrix[sIdx + 1][sortedIndices.Count - k];
                        else piece.RightGluedLaneSectionId = idMatrix[sIdx + 1][k];
                    }
                }
            }

            if (pieces.Count > 0)
            {
                pieces[0].OppositeDirectionStartGluedLaneSectionId = sec.OppositeDirectionStartGluedLaneSectionId;
                pieces[^1].OppositeDirectionEndGluedLaneSectionId = sec.OppositeDirectionEndGluedLaneSectionId;

                if (sec.EndOnlyGluedLaneSectionIds.HasValue)
                {
                    var e = sec.EndOnlyGluedLaneSectionIds.Value;
                    if (e.BackLeft.HasValue || e.BackRight.HasValue || e.BackOppositeDirection.HasValue)
                    {
                        pieces[0].EndOnlyGluedLaneSectionIds = new EndOnlyGluedLaneSectionIds
                        {
                            BackLeft = e.BackLeft,
                            BackRight = e.BackRight,
                            BackOppositeDirection = e.BackOppositeDirection
                        };
                    }
                    if (e.FrontLeft.HasValue || e.FrontRight.HasValue || e.FrontOppositeDirection.HasValue)
                    {
                        var cur = pieces[^1].EndOnlyGluedLaneSectionIds ?? new EndOnlyGluedLaneSectionIds();
                        cur.FrontLeft = e.FrontLeft;
                        cur.FrontRight = e.FrontRight;
                        cur.FrontOppositeDirection = e.FrontOppositeDirection;
                        pieces[^1].EndOnlyGluedLaneSectionIds = cur;
                    }
                }
            }

            splitSteps.Add(new ConstructionStep
            {
                Type = ConstructionStepType.SplitLaneSection,
                LaneSectionToSplitId = sec.Id,
                NewLaneSections = pieces,
                WasOppositeDirectionInRoadSplit = span[sIdx].DirectionOfTravel == -1
            });
        }

        return splitSteps;
    }

    private static List<ConstructionStep> GetSplitStepsForGluedPointIfNotAtLaneSectionEnd(WorldState world, DraftIdAllocator allocator, LaneCreationPoint gluedPoint)
    {
        int len = world.LaneSections[gluedPoint.Locator.LaneSectionId].Points.Count;
        if (gluedPoint.Locator.PointIndex == 0 || gluedPoint.Locator.PointIndex == len - 1) return [];
        return SplitRoad(world, allocator, [gluedPoint.Locator]);
    }

    private static void ApplyEndOnlyGlue(WorldState world, LaneCreationPoint pt, bool oppDir, List<ConstructionStep> splits, RoadDefinition roadDef, LaneSection firstSec, LaneSection lastSec, bool isStartPoint)
    {
        int? firstBefore;
        int? lastBefore;
        int? lastAfter;
        int? firstAfter;

        if (splits.Count > 0)
        {
            static (int before, int after) Pair(ConstructionStep s) => s.WasOppositeDirectionInRoadSplit ? (s.NewLaneSections[1].Id, s.NewLaneSections[0].Id) : (s.NewLaneSections[0].Id, s.NewLaneSections[1].Id);

            (firstBefore, firstAfter) = Pair(splits[0]);
            (lastBefore, lastAfter) = Pair(splits[^1]);
        }
        else
        {
            var sec = world.LaneSections[pt.Locator.LaneSectionId];
            bool atStart = pt.Locator.PointIndex == 0;
            if (atStart)
            {
                firstBefore = lastBefore = sec.ContinuesFrom ?? sec.Id;
                firstAfter = lastAfter = sec.Id;
            }
            else
            {
                firstBefore = lastBefore = sec.Id;
                firstAfter = lastAfter = sec.ContinuesTo ?? sec.Id;
            }
        }

        int sideSign = GetSideGluedToLocatorOn(world, pt) == "left" ? -1 : 1;
        bool targetIsFirst = (sideSign == 1) != oppDir;
        LaneSection targetSec = targetIsFirst ? firstSec : lastSec;
        bool laneOpp = targetIsFirst ? roadDef.Lanes[0].OppositeDirection : roadDef.Lanes[^1].OppositeDirection;

        int? hostBefore = sideSign == 1 ? lastBefore : firstBefore;
        int? hostAfter = sideSign == 1 ? lastAfter : firstAfter;

        bool atSecStart = isStartPoint != laneOpp;
        bool secOppositeToHost = oppDir != laneOpp;

        var g = targetSec.EndOnlyGluedLaneSectionIds ?? new EndOnlyGluedLaneSectionIds();
        if (atSecStart)
        {
            if (secOppositeToHost) g.BackOppositeDirection = hostBefore;
            else if (sideSign == 1) g.BackLeft = hostAfter;
            else g.BackRight = hostAfter;
        }
        else
        {
            if (secOppositeToHost) g.FrontOppositeDirection = hostAfter;
            else if (sideSign == 1) g.FrontLeft = hostBefore;
            else g.FrontRight = hostBefore;
        }
        targetSec.EndOnlyGluedLaneSectionIds = g;
    }

    public static ConstructionAction CreateRoadGluedAlong(WorldState world, DraftIdAllocator allocator, RoadDefinition roadDef, LaneCreationPoint startPt, LaneCreationPoint endPt)
    {
        if (GetSideGluedToLocatorOn(world, startPt) != GetSideGluedToLocatorOn(world, endPt)) return new ConstructionAction { Exists = false, Why = "cannot cross lane with another lane" };

        var path = FindContinuousLanePath(world.LaneSections, startPt.Locator.LaneSectionId, startPt.Locator.PointIndex, endPt.Locator.LaneSectionId, endPt.Locator.PointIndex);
        if (path == null) return new ConstructionAction { Exists = false, Why = "no continuous host path" };

        var splitSteps = new List<ConstructionStep>();
        var hostTargets = new List<(int TargetHostId, int PStart, int PEnd, List<LanePoint> Points)>();

        for (int i = 0; i < path.LaneSectionIds.Count; i++)
        {
            int origId = path.LaneSectionIds[i];
            var hostSec = world.LaneSections[origId];
            bool sideLeft = GetSideGluedToLocatorOn(world, startPt) == "left";
            bool occupied = sideLeft ? hostSec.LeftGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Right && hostSec.OppositeDirectionGluedLaneSectionId.HasValue) : hostSec.RightGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Left && hostSec.OppositeDirectionGluedLaneSectionId.HasValue);
            if (occupied) return new ConstructionAction { Exists = false, Why = "side occupied" };
            int pStart = i == 0 ? path.StartPointIndexInFirstLaneSection : 0;
            int pEnd = i == path.LaneSectionIds.Count - 1 ? path.EndPointIndexInLastLaneSection : hostSec.Points.Count - 1;
            if (pEnd - pStart < 1) continue;

            bool splitStart = pStart > 0 && pStart < hostSec.Points.Count - 1;
            bool splitEnd = pEnd > 0 && pEnd < hostSec.Points.Count - 1;

            int targetHostId = origId;
            if (splitStart || splitEnd)
            {
                var locators = new List<LanePointLocator>();
                if (splitStart) locators.Add(new LanePointLocator { LaneSectionId = origId, PointIndex = pStart });
                if (splitEnd) locators.Add(new LanePointLocator { LaneSectionId = origId, PointIndex = pEnd });

                var splits = SplitRoad(world, allocator, locators);
                splitSteps.AddRange(splits);

                var hostSplit = splits.First(s => s.LaneSectionToSplitId == origId);
                int pieceIndex = splitStart ? 1 : 0;
                targetHostId = hostSplit.NewLaneSections[pieceIndex].Id;
            }

            hostTargets.Add((targetHostId, pStart, pEnd, hostSec.Points.GetRange(pStart, pEnd - pStart + 1)));
        }

        if (hostTargets.Count == 0) return new ConstructionAction { Exists = false, Why = "too short" };

        var newIdMatrix = new List<List<int>>(hostTargets.Count);
        for (int i = 0; i < hostTargets.Count; i++)
        {
            var row = new List<int>(roadDef.Lanes.Count);
            for (int j = 0; j < roadDef.Lanes.Count; j++) row.Add(allocator.AllocateLaneSectionId());
            newIdMatrix.Add(row);
        }

        bool glueLeft = GetSideGluedToLocatorOn(world, startPt) == "left";
        bool canOppGlueRight = world.DrivingSide == DrivingSide.Left;
        bool canOppGlueLeft = world.DrivingSide == DrivingSide.Right;
        var createdGroups = new List<List<LaneSection>>();

        for (int i = 0; i < hostTargets.Count; i++)
        {
            var (targetHostId, _, _, hostSlice) = hostTargets[i];

            var ptsPerLane = new List<List<LanePoint>>();
            for (int l = 0; l < roadDef.Lanes.Count; l++)
            {
                bool opp = roadDef.Lanes[l].OppositeDirection;
                double mult = (l + (glueLeft ? -roadDef.Lanes.Count : 1)) * LaneWidth;
                var lanePts = new List<LanePoint>(hostSlice.Count);
                for (int k = 0; k < hostSlice.Count; k++)
                {
                    var hp = hostSlice[opp ? hostSlice.Count - 1 - k : k];
                    lanePts.Add(new LanePoint
                    {
                        X = hp.X - Math.Sin(hp.Angle) * mult,
                        Y = hp.Y + Math.Cos(hp.Angle) * mult,
                        Angle = hp.Angle + (opp ? Math.PI : 0.0),
                        Elevation = hp.Elevation,
                        Curvature = hp.Curvature
                    });
                }
                ptsPerLane.Add(lanePts);
            }

            var glued = AddGlueToRoadLanes(ptsPerLane, roadDef, newIdMatrix[i]);
            bool attached = false;

            for (int l = 0; l < roadDef.Lanes.Count; l++)
            {
                if (l == 0 && !glueLeft)
                {
                    if (roadDef.Lanes[l].OppositeDirection)
                    {
                        if (canOppGlueRight)
                        {
                            glued[l].OppositeDirectionGluedLaneSectionId = targetHostId;
                            attached = true;
                        }
                    }
                    else
                    {
                        glued[l].LeftGluedLaneSectionId = targetHostId;
                        attached = true;
                    }
                }
                if (l == roadDef.Lanes.Count - 1 && glueLeft)
                {
                    if (roadDef.Lanes[l].OppositeDirection)
                    {
                        if (canOppGlueLeft)
                        {
                            glued[l].OppositeDirectionGluedLaneSectionId = targetHostId;
                            attached = true;
                        }
                    }
                    else
                    {
                        glued[l].RightGluedLaneSectionId = targetHostId;
                        attached = true;
                    }
                }

                int? prevId = i > 0 ? newIdMatrix[i - 1][l] : null;
                int? nextId = i < hostTargets.Count - 1 ? newIdMatrix[i + 1][l] : null;
                glued[l].ContinuesFrom = roadDef.Lanes[l].OppositeDirection ? nextId : prevId;
                glued[l].ContinuesTo = roadDef.Lanes[l].OppositeDirection ? prevId : nextId;
            }

            if (!attached) return new ConstructionAction { Exists = false, Why = "cannot glue on this side" };
            createdGroups.Add(glued);
        }

        var steps = new List<ConstructionStep>(splitSteps);
        foreach (var grp in createdGroups) foreach (var sec in grp) steps.Add(new ConstructionStep { Type = ConstructionStepType.CreateLaneSection, LaneSection = sec });

        return new ConstructionAction
        {
            Exists = true,
            Steps = steps,
            IsGluedAlong = true,
            LaneCreationPointAfter = null
        };
    }

    internal class ContinuousLanePath
    {
        public List<int> LaneSectionIds = [];
        public int StartPointIndexInFirstLaneSection;
        public int EndPointIndexInLastLaneSection;
    }

    internal static ContinuousLanePath FindContinuousLanePath(Dictionary<int, LaneSection> laneSections, int startId, int startIdx, int endId, int endIdx)
    {
        if (startId == endId)
        {
            if (Math.Abs(endIdx - startIdx) <= 3) return null;
            bool forward = startIdx < endIdx;
            return new ContinuousLanePath
            {
                LaneSectionIds = [startId],
                StartPointIndexInFirstLaneSection = forward ? startIdx : endIdx,
                EndPointIndexInLastLaneSection = forward ? endIdx : startIdx
            };
        }

        static List<int> WalkForward(Dictionary<int, LaneSection> sections, int fromId, int toId)
        {
            var ids = new List<int> { fromId };
            int cur = fromId;
            while (cur != toId)
            {
                if (!sections.TryGetValue(cur, out var sec) || !sec.ContinuesTo.HasValue) return null;
                cur = sec.ContinuesTo.Value;
                ids.Add(cur);
                if (ids.Count > 1000) return null;
            }
            return ids;
        }

        var forwardIds = WalkForward(laneSections, startId, endId);
        if (forwardIds != null)
        {
            return new ContinuousLanePath
            {
                LaneSectionIds = forwardIds,
                StartPointIndexInFirstLaneSection = startIdx,
                EndPointIndexInLastLaneSection = endIdx
            };
        }

        var backwardIds = WalkForward(laneSections, endId, startId);
        if (backwardIds != null)
        {
            return new ContinuousLanePath
            {
                LaneSectionIds = backwardIds,
                StartPointIndexInFirstLaneSection = endIdx,
                EndPointIndexInLastLaneSection = startIdx
            };
        }

        return null;
    }
}
