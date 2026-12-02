using System;
using System.Collections.Generic;
using System.Linq;
using static JustCity.Script.Level.Building.Road.Logic.RoadConstruction;

namespace JustCity.Script.Level.Building.Road.Logic;

public class Ids
{
    public int Lane = 1;
    public int Junction = 1;

    public Ids Copy()
    {
        return new Ids { Lane = Lane, Junction = Junction };
    }
}

public class RoadDelta
{
    public Dictionary<int, LaneSection> LaneBefore = [];
    public Dictionary<int, LaneSection> LaneAfter = [];
    public Dictionary<int, Junction> JunctionBefore = [];
    public Dictionary<int, Junction> JunctionAfter = [];
    public int NextLaneBefore;
    public int NextLaneAfter;
    public int NextJunctionBefore;
    public int NextJunctionAfter;
    public double Cost;
}

public class ApplyResult
{
    public Dictionary<int, int> Lanes = [];
    public Dictionary<int, int> Junctions = [];
    public List<int> Created = [];
    public List<Junction> NewJunctions = [];
    public HashSet<int> Deleted = [];
}

public enum DrivingSide { Left, Right }

public enum ElevationFilterMode { All, Level }

public enum JunctionDirection { Left, Right }

public enum GluedSide { Left, Right, OppositeDirection }

public struct Vec2(double x, double y)
{
    public double X = x;
    public double Y = y;
}

public struct LanePoint
{
    public double X;
    public double Y;
    public double Angle;
    public double Elevation;
    public double Curvature;
}

public struct LanePointLocator : IEquatable<LanePointLocator>
{
    public int LaneSectionId;
    public int PointIndex;

    public readonly bool Equals(LanePointLocator other) => LaneSectionId == other.LaneSectionId && PointIndex == other.PointIndex;
    public override readonly bool Equals(object obj) => obj is LanePointLocator other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(LaneSectionId, PointIndex);

    public static bool operator ==(LanePointLocator left, LanePointLocator right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(LanePointLocator left, LanePointLocator right)
    {
        return !(left == right);
    }
}

public struct EndOnlyGluedLaneSectionIds
{
    public int? FrontLeft;
    public int? FrontRight;
    public int? BackLeft;
    public int? BackRight;
    public int? FrontOppositeDirection;
    public int? BackOppositeDirection;
}

public class LaneSection
{
    public int Id;
    public List<LanePoint> Points = [];
    public int? ContinuesFrom;
    public int? ContinuesTo;
    public int? LeftGluedLaneSectionId;
    public int? RightGluedLaneSectionId;
    public int? OppositeDirectionGluedLaneSectionId;
    public int? OppositeDirectionStartGluedLaneSectionId;
    public int? OppositeDirectionEndGluedLaneSectionId;
    public EndOnlyGluedLaneSectionIds? EndOnlyGluedLaneSectionIds;
    public int? JunctionIdAtStart;
    public int? JunctionIdAtEnd;
    public int? IntersectionIdAtStart;
    public int? IntersectionIdAtEnd;
    public List<int> JunctionIdsOnLeft = [];
    public List<int> JunctionIdsOnRight = [];
    public bool IsSmallRoundabout;
    public double? StraightLineAngle;
    public List<int> ForkLaneSectionIds = [];
    public List<int> MergeLaneSectionIds = [];
    public double PaidCost;
}

public class RoadLaneSpec
{
    public bool OppositeDirection;
}

public class RoadDefinition
{
    public string Name = string.Empty;
    public List<RoadLaneSpec> Lanes = [];
}

public class CrossablePathPoint
{
    public double X;
    public double Y;
    public double Angle;
    public double Curvature;
}

public class CrossablePath
{
    public int SourceLaneSectionId;
    public int TargetLaneSectionId;
    public LanePointLocator SourceLanePointLocator;
    public LanePointLocator TargetLanePointLocator;
    public List<CrossablePathPoint> Points = [];
    public List<LanePointLocator> PointLocators = [];
    public string PathType = "passing";
}

public class Junction
{
    public int Id;
    public JunctionDirection Direction;
    public LanePointLocator LeftTargetLanePoint;
    public LanePointLocator RightTargetLanePoint;
    public List<LanePointLocator> LaneEnds = [];
    public Dictionary<int, Dictionary<int, CrossablePath>> CrossablePathSet = [];
    public int LockCount;
    public int? JunctionGroupLeaderId;
}

public class IntersectionLaneEnd
{
    public LanePointLocator LanePointLocator;
    public List<int> TargetLaneSectionIds = [];
}

public class IntersectionRoadEnd
{
    public List<IntersectionLaneEnd> LaneEnds = [];
}

public class IntersectionPhase
{
    public int Id;
    public double DurationSeconds;
    public List<int> LaneEndsWithGreenLight = [];
}

public class Intersection
{
    public int Id;
    public List<IntersectionRoadEnd> RoadEnds = [];
    public List<int> PhaseIds = [];
    public Dictionary<int, IntersectionPhase> Phases = [];
    public int CurrentPhaseId;
    public bool AreAmberLightsShowing;
    public int DeferredLaneRefund;
}

public class WorldState
{
    public DrivingSide DrivingSide = DrivingSide.Right;
    public RoadPlacementMode RoadPlacementMode = RoadPlacementMode.Curvy;
    public double RoadPlacementElevation;
    public double CameraZoom = 1.0;
    public bool AngleSnappingEnabled = true;
    public bool DisableSnappingHeld;
    public Dictionary<int, LaneSection> LaneSections = [];
    public Dictionary<int, Junction> Junctions = [];
    public Dictionary<int, Intersection> Intersections = [];
    public List<RoadDefinition> RoadDefinitions = [];
    public bool IsTrafficFlowView;
    public RoadIndex SpatialIndex;
}

public struct GluedSpanEntry
{
    public LanePointLocator Locator;
    public int Offset;
    public int DirectionOfTravel;
}

public static class RoadWorld
{
    public const double LanePointSpacing = 3.0;
    public const double LaneWidth = 20.0;
    public const double GiveWaySetback = 1.0;
    public const double SidewalkWidth = 3.0;
    public const double MinJunctionChopDistance = 20.0;
    public const double MinimumRampDistance = 20.0;
    public const double ElevationShadowDistance = 20.0;
    public const int MaxDiscreteRoadElevation = 3;
    public const double OverlapDistanceThreshold = 19.85;
    public const double OverlapElevationThreshold = 0.9;
    public const int MergeSegmentLength = 8;
    public const int LaneLevelCount = 7;
    public const int LaneSwitchPointCountForRouting = 15;
    public const int MinSlipRoadGlueStreakPointCount = 37;
    public static readonly int[] DiscreteRoadElevations = { 0, 1, 2, 3 };
    
    public static LaneSection CloneLane(LaneSection s)
    {
        return new LaneSection
        {
            Id = s.Id,
            Points = [.. s.Points],
            ContinuesFrom = s.ContinuesFrom,
            ContinuesTo = s.ContinuesTo,
            LeftGluedLaneSectionId = s.LeftGluedLaneSectionId,
            RightGluedLaneSectionId = s.RightGluedLaneSectionId,
            OppositeDirectionGluedLaneSectionId = s.OppositeDirectionGluedLaneSectionId,
            OppositeDirectionStartGluedLaneSectionId = s.OppositeDirectionStartGluedLaneSectionId,
            OppositeDirectionEndGluedLaneSectionId = s.OppositeDirectionEndGluedLaneSectionId,
            EndOnlyGluedLaneSectionIds = s.EndOnlyGluedLaneSectionIds,
            JunctionIdAtStart = s.JunctionIdAtStart,
            JunctionIdAtEnd = s.JunctionIdAtEnd,
            IntersectionIdAtStart = s.IntersectionIdAtStart,
            IntersectionIdAtEnd = s.IntersectionIdAtEnd,
            JunctionIdsOnLeft = [.. s.JunctionIdsOnLeft],
            JunctionIdsOnRight = [.. s.JunctionIdsOnRight],
            IsSmallRoundabout = s.IsSmallRoundabout,
            StraightLineAngle = s.StraightLineAngle,
            ForkLaneSectionIds = [.. s.ForkLaneSectionIds],
            MergeLaneSectionIds = [.. s.MergeLaneSectionIds],
            PaidCost = s.PaidCost,
        };
    }

    public static Junction CloneJunction(Junction j)
    {
        return new Junction
        {
            Id = j.Id,
            Direction = j.Direction,
            LeftTargetLanePoint = j.LeftTargetLanePoint,
            RightTargetLanePoint = j.RightTargetLanePoint,
            LaneEnds = [.. j.LaneEnds],
            CrossablePathSet = j.CrossablePathSet,
            LockCount = j.LockCount,
            JunctionGroupLeaderId = j.JunctionGroupLeaderId
        };
    }

    public static WorldState Scratch(WorldState w)
    {
        return new WorldState
        {
            DrivingSide = w.DrivingSide,
            RoadPlacementMode = w.RoadPlacementMode,
            RoadPlacementElevation = w.RoadPlacementElevation,
            CameraZoom = w.CameraZoom,
            AngleSnappingEnabled = w.AngleSnappingEnabled,
            DisableSnappingHeld = w.DisableSnappingHeld,
            LaneSections = new Dictionary<int, LaneSection>(w.LaneSections),
            Junctions = new Dictionary<int, Junction>(w.Junctions),
            Intersections = new Dictionary<int, Intersection>(w.Intersections)
        };
    }

    public static RoadDefinition MakeDefinition(int forward, int backward, DrivingSide side)
    {
        RoadDefinition def = new() { Name = backward > 0 ? $"{forward}+{backward}" : $"{forward}" };
        void Add(int count, bool opposite)
        {
            for (int i = 0; i < count; i++) def.Lanes.Add(new RoadLaneSpec { OppositeDirection = opposite });
        }
        if (side == DrivingSide.Right)
        {
            Add(backward, true);
            Add(forward, false);
        }
        else
        {
            Add(forward, false);
            Add(backward, true);
        }
        return def;
    }

    public static ConstructionAction TryBuild(WorldState world, RoadDefinition def, LaneCreationPoint start, LaneCreationPoint end)
    {
        try
        {
            ConstructionAction action = GetRoadConstructionAction(world, def, start, end);
            if (action.Exists && action.Steps.Any(s => s.Type == ConstructionStepType.CreateLaneSection && s.LaneSection.Points.Any(p => double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y)))) return new ConstructionAction { Exists = false, Why = "invalid geometry" };
            return action;
        }
        catch (Exception)
        {
            return new ConstructionAction { Exists = false, Why = "cannot build" };
        }
    }

    public static ConstructionAction DeleteAction(WorldState world, IEnumerable<int> ids)
    {
        ConstructionAction action = new() { Exists = true, CreditsDeletedLanes = true };
        foreach (int id in ids.Distinct()) if (world.LaneSections.ContainsKey(id)) action.Steps.Add(new ConstructionStep { Type = ConstructionStepType.DeleteLaneSection, LaneSectionId = id });
        action.Exists = action.Steps.Count > 0;
        return action;
    }

    public static HashSet<int> WithGluedSpans(WorldState world, IEnumerable<int> ids)
    {
        HashSet<int> all = [.. ids];
        foreach (int id in all.ToList())
        {
            if (!world.LaneSections.TryGetValue(id, out LaneSection s) || s.Points.Count == 0) continue;
            foreach (GluedSpanEntry e in GetGluedLaneSpan(world.LaneSections, world.DrivingSide, new LanePointLocator { LaneSectionId = id, PointIndex = 0 }, "all glued lane points", null)) all.Add(e.Locator.LaneSectionId);
        }
        return all;
    }

    public static ApplyResult PreviewApply(WorldState world, Ids ids, ConstructionAction action, out WorldState scratch)
    {
        scratch = Scratch(world);
        return Apply(scratch, ids.Copy(), action, new RoadDelta());
    }

    public static ApplyResult Apply(WorldState world, Ids ids, ConstructionAction action, RoadDelta delta)
    {
        ApplyResult res = new();
        delta.NextLaneBefore = ids.Lane;
        delta.NextJunctionBefore = ids.Junction;
        HashSet<int> owned = [];
        HashSet<int> ownedJunctions = [];

        int RealLane(int id)
        {
            if (id >= 0) return id;
            if (!res.Lanes.TryGetValue(id, out int real))
            {
                real = ids.Lane++;
                res.Lanes[id] = real;
            }
            return real;
        }
        int? RealLaneN(int? id) => id.HasValue ? RealLane(id.Value) : null;
        int RealJunction(int id)
        {
            if (id >= 0) return id;
            if (!res.Junctions.TryGetValue(id, out int real))
            {
                real = ids.Junction++;
                res.Junctions[id] = real;
            }
            return real;
        }
        int? RealJunctionN(int? id) => id.HasValue ? RealJunction(id.Value) : null;
        LanePointLocator RemapLocator(LanePointLocator l) => new() { LaneSectionId = RealLane(l.LaneSectionId), PointIndex = l.PointIndex };

        LaneSection Edit(int id)
        {
            if (owned.Contains(id)) return world.LaneSections[id];
            if (!world.LaneSections.TryGetValue(id, out LaneSection current)) return null;
            if (!delta.LaneBefore.ContainsKey(id)) delta.LaneBefore[id] = CloneLane(current);
            LaneSection copy = CloneLane(current);
            world.LaneSections[id] = copy;
            owned.Add(id);
            return copy;
        }
        void Put(LaneSection s)
        {
            if (!delta.LaneBefore.ContainsKey(s.Id)) delta.LaneBefore[s.Id] = world.LaneSections.TryGetValue(s.Id, out LaneSection current) ? CloneLane(current) : null;
            world.LaneSections[s.Id] = s;
            owned.Add(s.Id);
        }
        Junction EditJunction(int id)
        {
            if (ownedJunctions.Contains(id)) return world.Junctions[id];
            if (!world.Junctions.TryGetValue(id, out Junction current)) return null;
            if (!delta.JunctionBefore.ContainsKey(id)) delta.JunctionBefore[id] = CloneJunction(current);
            Junction copy = CloneJunction(current);
            world.Junctions[id] = copy;
            ownedJunctions.Add(id);
            return copy;
        }
        void RemoveJunction(int id)
        {
            if (!world.Junctions.TryGetValue(id, out Junction current)) return;
            if (!delta.JunctionBefore.ContainsKey(id)) delta.JunctionBefore[id] = CloneJunction(current);
            world.Junctions.Remove(id);
            ownedJunctions.Remove(id);
        }

        LaneSection Remap(LaneSection d)
        {
            EndOnlyGluedLaneSectionIds? eo = null;
            if (d.EndOnlyGluedLaneSectionIds.HasValue)
            {
                EndOnlyGluedLaneSectionIds e = d.EndOnlyGluedLaneSectionIds.Value;
                eo = new EndOnlyGluedLaneSectionIds
                {
                    FrontLeft = RealLaneN(e.FrontLeft),
                    FrontRight = RealLaneN(e.FrontRight),
                    BackLeft = RealLaneN(e.BackLeft),
                    BackRight = RealLaneN(e.BackRight),
                    FrontOppositeDirection = RealLaneN(e.FrontOppositeDirection),
                    BackOppositeDirection = RealLaneN(e.BackOppositeDirection)
                };
            }
            return new LaneSection
            {
                Id = RealLane(d.Id),
                Points = d.Points,
                ContinuesFrom = RealLaneN(d.ContinuesFrom),
                ContinuesTo = RealLaneN(d.ContinuesTo),
                LeftGluedLaneSectionId = RealLaneN(d.LeftGluedLaneSectionId),
                RightGluedLaneSectionId = RealLaneN(d.RightGluedLaneSectionId),
                OppositeDirectionGluedLaneSectionId = RealLaneN(d.OppositeDirectionGluedLaneSectionId),
                OppositeDirectionStartGluedLaneSectionId = RealLaneN(d.OppositeDirectionStartGluedLaneSectionId),
                OppositeDirectionEndGluedLaneSectionId = RealLaneN(d.OppositeDirectionEndGluedLaneSectionId),
                EndOnlyGluedLaneSectionIds = eo,
                JunctionIdAtStart = RealJunctionN(d.JunctionIdAtStart),
                JunctionIdAtEnd = RealJunctionN(d.JunctionIdAtEnd),
                IntersectionIdAtStart = d.IntersectionIdAtStart,
                IntersectionIdAtEnd = d.IntersectionIdAtEnd,
                JunctionIdsOnLeft = [.. d.JunctionIdsOnLeft.Select(RealJunction)],
                JunctionIdsOnRight = [.. d.JunctionIdsOnRight.Select(RealJunction)],
                IsSmallRoundabout = d.IsSmallRoundabout,
                StraightLineAngle = d.StraightLineAngle
            };
        }

        foreach (ConstructionStep step in action.Steps)
        {
            switch (step.Type)
            {
                case ConstructionStepType.CreateLaneSection:
                {
                    LaneSection created = Remap(step.LaneSection);
                    created.PaidCost = RoadValidation.GetLanePaidCost(created);
                    Put(created);
                    res.Created.Add(created.Id);
                    break;
                }
                case ConstructionStepType.SplitLaneSection:
                {
                    int oldId = step.LaneSectionToSplitId;
                    if (!world.LaneSections.TryGetValue(oldId, out LaneSection old)) break;
                    List<LaneSection> pieces = [.. step.NewLaneSections.Select(Remap)];
                    if (pieces.Count == 0) break;
                    double oldSegments = Math.Max(1, old.Points.Count - 1);
                    foreach (LaneSection piece in pieces) piece.PaidCost = old.PaidCost * (piece.Points.Count - 1) / oldSegments;

                    List<int> starts = [];
                    int cursor = 0;
                    foreach (LaneSection piece in pieces)
                    {
                        starts.Add(cursor);
                        cursor += piece.Points.Count - 1;
                    }
                    if (!delta.LaneBefore.ContainsKey(oldId)) delta.LaneBefore[oldId] = CloneLane(old);
                    world.LaneSections.Remove(oldId);
                    owned.Remove(oldId);
                    foreach (LaneSection piece in pieces) Put(piece);

                    int NearestPieceId(LanePoint anchor, LanePoint probe)
                    {
                        int bestId = pieces[0].Id;
                        double bestScore = double.PositiveInfinity;
                        foreach (LaneSection piece in pieces)
                        {
                            double minAnchorSq = double.PositiveInfinity;
                            double minProbeSq = double.PositiveInfinity;
                            foreach (LanePoint pt in piece.Points)
                            {
                                double adx = pt.X - anchor.X, ady = pt.Y - anchor.Y;
                                double asq = adx * adx + ady * ady;
                                if (asq < minAnchorSq) minAnchorSq = asq;

                                double pdx = pt.X - probe.X, pdy = pt.Y - probe.Y;
                                double psq = pdx * pdx + pdy * pdy;
                                if (psq < minProbeSq) minProbeSq = psq;
                            }
                            double score = minAnchorSq + minProbeSq;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestId = piece.Id;
                            }
                        }
                        return bestId;
                    }

                    foreach (LaneSection other in world.LaneSections.Values.ToList())
                    {
                        bool mod = other.ContinuesTo == oldId || other.ContinuesFrom == oldId || other.OppositeDirectionStartGluedLaneSectionId == oldId || other.OppositeDirectionEndGluedLaneSectionId == oldId;
                        if (other.EndOnlyGluedLaneSectionIds.HasValue)
                        {
                            var eo = other.EndOnlyGluedLaneSectionIds.Value;
                            mod |= eo.BackLeft == oldId || eo.BackRight == oldId || eo.BackOppositeDirection == oldId || eo.FrontLeft == oldId || eo.FrontRight == oldId || eo.FrontOppositeDirection == oldId;
                        }
                        if (!mod) continue;

                        LaneSection edited = Edit(other.Id);
                        if (edited.ContinuesTo == oldId) edited.ContinuesTo = pieces[0].Id;
                        if (edited.ContinuesFrom == oldId) edited.ContinuesFrom = pieces[^1].Id;
                        if (edited.Points.Count > 0)
                        {
                            LanePoint startPt = edited.Points[0];
                            LanePoint startProbe = edited.Points[Math.Min(2, edited.Points.Count - 1)];
                            LanePoint endPt = edited.Points[^1];
                            LanePoint endProbe = edited.Points[Math.Max(0, edited.Points.Count - 3)];

                            if (edited.OppositeDirectionStartGluedLaneSectionId == oldId) edited.OppositeDirectionStartGluedLaneSectionId = NearestPieceId(startPt, startProbe);
                            if (edited.OppositeDirectionEndGluedLaneSectionId == oldId) edited.OppositeDirectionEndGluedLaneSectionId = NearestPieceId(endPt, endProbe);
                            if (edited.EndOnlyGluedLaneSectionIds.HasValue)
                            {
                                var eo = edited.EndOnlyGluedLaneSectionIds.Value;
                                if (eo.BackLeft == oldId) eo.BackLeft = NearestPieceId(startPt, startProbe);
                                if (eo.BackRight == oldId) eo.BackRight = NearestPieceId(startPt, startProbe);
                                if (eo.BackOppositeDirection == oldId) eo.BackOppositeDirection = NearestPieceId(startPt, startProbe);
                                if (eo.FrontLeft == oldId) eo.FrontLeft = NearestPieceId(endPt, endProbe);
                                if (eo.FrontRight == oldId) eo.FrontRight = NearestPieceId(endPt, endProbe);
                                if (eo.FrontOppositeDirection == oldId) eo.FrontOppositeDirection = NearestPieceId(endPt, endProbe);
                                edited.EndOnlyGluedLaneSectionIds = eo;
                            }
                        }
                    }

                    LanePointLocator Map(LanePointLocator l)
                    {
                        if (l.LaneSectionId != oldId) return l;
                        for (int k = 0; k < pieces.Count; k++) if (l.PointIndex >= starts[k] && l.PointIndex <= starts[k] + pieces[k].Points.Count - 1) return new LanePointLocator { LaneSectionId = pieces[k].Id, PointIndex = l.PointIndex - starts[k] };
                        return l;
                    }

                    foreach (Junction j in world.Junctions.Values.ToList())
                    {
                        bool uses = j.LeftTargetLanePoint.LaneSectionId == oldId || j.RightTargetLanePoint.LaneSectionId == oldId || j.LaneEnds.Any(l => l.LaneSectionId == oldId);
                        if (!uses) continue;
                        Junction edited = EditJunction(j.Id);
                        edited.LeftTargetLanePoint = Map(edited.LeftTargetLanePoint);
                        edited.RightTargetLanePoint = Map(edited.RightTargetLanePoint);
                        edited.LaneEnds = [.. edited.LaneEnds.Select(Map)];
                    }
                    break;
                }
                case ConstructionStepType.DeleteLaneSection:
                {
                    int id = step.LaneSectionId;
                    if (!world.LaneSections.TryGetValue(id, out LaneSection doomed)) break;
                    if (!delta.LaneBefore.ContainsKey(id)) delta.LaneBefore[id] = CloneLane(doomed);
                    world.LaneSections.Remove(id);
                    owned.Remove(id);
                    res.Deleted.Add(id);
                    break;
                }
                case ConstructionStepType.CreateJunction:
                {
                    Junction src = step.Junction;
                    Junction made = new()
                    {
                        Id = RealJunction(src.Id),
                        Direction = src.Direction,
                        LeftTargetLanePoint = RemapLocator(src.LeftTargetLanePoint),
                        RightTargetLanePoint = RemapLocator(src.RightTargetLanePoint),
                        LaneEnds = [.. src.LaneEnds.Select(RemapLocator)],
                        JunctionGroupLeaderId = src.JunctionGroupLeaderId
                    };
                    if (!delta.JunctionBefore.ContainsKey(made.Id)) delta.JunctionBefore[made.Id] = null;
                    world.Junctions[made.Id] = made;
                    ownedJunctions.Add(made.Id);
                    res.NewJunctions.Add(made);
                    foreach (LanePointLocator end in made.LaneEnds)
                    {
                        LaneSection s = Edit(end.LaneSectionId);
                        if (s == null) continue;
                        if (end.PointIndex == 0) s.JunctionIdAtStart = made.Id;
                        else s.JunctionIdAtEnd = made.Id;
                    }
                    break;
                }
                default:
                    throw new NotSupportedException($"Unsupported step {step.Type}");
            }
        }

        if (res.Deleted.Count > 0)
        {
            foreach (LaneSection s in world.LaneSections.Values.ToList())
            {
                if (!ReferencesAny(s, res.Deleted)) continue;
                LaneSection e = Edit(s.Id);
                e.ContinuesFrom = Drop(e.ContinuesFrom, res.Deleted);
                e.ContinuesTo = Drop(e.ContinuesTo, res.Deleted);
                e.LeftGluedLaneSectionId = Drop(e.LeftGluedLaneSectionId, res.Deleted);
                e.RightGluedLaneSectionId = Drop(e.RightGluedLaneSectionId, res.Deleted);
                e.OppositeDirectionGluedLaneSectionId = Drop(e.OppositeDirectionGluedLaneSectionId, res.Deleted);
            }
            foreach (Junction j in world.Junctions.Values.ToList())
            {
                bool broken = HostGap(world, j) || j.LaneEnds.Any(l => !world.LaneSections.ContainsKey(l.LaneSectionId)) || !world.LaneSections.ContainsKey(j.LeftTargetLanePoint.LaneSectionId) || !world.LaneSections.ContainsKey(j.RightTargetLanePoint.LaneSectionId);
                if (!broken) continue;
                RemoveJunction(j.Id);
                foreach (LaneSection s in world.LaneSections.Values.ToList())
                {
                    if (s.JunctionIdAtStart != j.Id && s.JunctionIdAtEnd != j.Id) continue;
                    LaneSection e = Edit(s.Id);
                    if (e.JunctionIdAtStart == j.Id) e.JunctionIdAtStart = null;
                    if (e.JunctionIdAtEnd == j.Id) e.JunctionIdAtEnd = null;
                }
            }
        }

        Queue<int> queue = new(owned);
        while (queue.Count > 0)
        {
            int id = queue.Dequeue();
            if (!world.LaneSections.TryGetValue(id, out LaneSection s)) continue;
            s = Edit(id);

            if (s.ContinuesTo.HasValue)
            {
                if (!world.LaneSections.TryGetValue(s.ContinuesTo.Value, out LaneSection nextSec)) s.ContinuesTo = null;
                else if (nextSec.ContinuesFrom != s.Id)
                {
                    if (nextSec.ContinuesFrom.HasValue) throw new InvalidOperationException("Lane already has a predecessor");
                    Edit(nextSec.Id).ContinuesFrom = s.Id;
                    queue.Enqueue(nextSec.Id);
                }
            }
            if (s.ContinuesFrom.HasValue)
            {
                if (!world.LaneSections.TryGetValue(s.ContinuesFrom.Value, out LaneSection prevSec)) s.ContinuesFrom = null;
                else if (prevSec.ContinuesTo != s.Id)
                {
                    if (prevSec.ContinuesTo.HasValue) throw new InvalidOperationException("Lane already has a successor");
                    Edit(prevSec.Id).ContinuesTo = s.Id;
                    queue.Enqueue(prevSec.Id);
                }
            }
            if (s.LeftGluedLaneSectionId.HasValue)
            {
                if (!world.LaneSections.ContainsKey(s.LeftGluedLaneSectionId.Value)) s.LeftGluedLaneSectionId = null;
                else if (world.LaneSections[s.LeftGluedLaneSectionId.Value].RightGluedLaneSectionId != s.Id) { Edit(s.LeftGluedLaneSectionId.Value).RightGluedLaneSectionId = s.Id; queue.Enqueue(s.LeftGluedLaneSectionId.Value); }
            }
            if (s.RightGluedLaneSectionId.HasValue)
            {
                if (!world.LaneSections.ContainsKey(s.RightGluedLaneSectionId.Value)) s.RightGluedLaneSectionId = null;
                else if (world.LaneSections[s.RightGluedLaneSectionId.Value].LeftGluedLaneSectionId != s.Id) { Edit(s.RightGluedLaneSectionId.Value).LeftGluedLaneSectionId = s.Id; queue.Enqueue(s.RightGluedLaneSectionId.Value); }
            }
            if (s.OppositeDirectionGluedLaneSectionId.HasValue)
            {
                if (!world.LaneSections.ContainsKey(s.OppositeDirectionGluedLaneSectionId.Value)) s.OppositeDirectionGluedLaneSectionId = null;
                else if (world.LaneSections[s.OppositeDirectionGluedLaneSectionId.Value].OppositeDirectionGluedLaneSectionId != s.Id) { Edit(s.OppositeDirectionGluedLaneSectionId.Value).OppositeDirectionGluedLaneSectionId = s.Id; queue.Enqueue(s.OppositeDirectionGluedLaneSectionId.Value); }
            }
        }

        foreach (LaneSection s in world.LaneSections.Values.ToList())
        {
            if (!HasMissingExtraReference(world, s)) continue;
            LaneSection e = Edit(s.Id);
            e.OppositeDirectionStartGluedLaneSectionId = DropMissing(world, e.OppositeDirectionStartGluedLaneSectionId);
            e.OppositeDirectionEndGluedLaneSectionId = DropMissing(world, e.OppositeDirectionEndGluedLaneSectionId);
            e.EndOnlyGluedLaneSectionIds = DropMissingEndOnly(world, e.EndOnlyGluedLaneSectionIds);
        }

        Dictionary<int, HashSet<int>> forks = [], merges = [];
        foreach (LaneSection s in world.LaneSections.Values)
        {
            if (!s.EndOnlyGluedLaneSectionIds.HasValue) continue;
            var eo = s.EndOnlyGluedLaneSectionIds.Value;

            void AddFork(int? hostId)
            {
                if (!hostId.HasValue || !world.LaneSections.ContainsKey(hostId.Value)) return;
                if (!forks.TryGetValue(hostId.Value, out var set)) forks[hostId.Value] = set = [];
                set.Add(s.Id);
            }
            void AddMerge(int? hostId)
            {
                if (!hostId.HasValue || !world.LaneSections.ContainsKey(hostId.Value)) return;
                if (!merges.TryGetValue(hostId.Value, out var set)) merges[hostId.Value] = set = [];
                set.Add(s.Id);
            }

            AddFork(eo.BackLeft);
            AddFork(eo.BackRight);
            AddFork(eo.BackOppositeDirection);
            AddMerge(eo.FrontLeft);
            AddMerge(eo.FrontRight);
            AddMerge(eo.FrontOppositeDirection);
        }

        foreach (LaneSection s in world.LaneSections.Values.ToList())
        {
            forks.TryGetValue(s.Id, out HashSet<int> wantForks);
            merges.TryGetValue(s.Id, out HashSet<int> wantMerges);
            if (SameSet(s.ForkLaneSectionIds, wantForks) && SameSet(s.MergeLaneSectionIds, wantMerges)) continue;
            LaneSection e = Edit(s.Id);
            e.ForkLaneSectionIds = wantForks?.OrderBy(x => x).ToList() ?? [];
            e.MergeLaneSectionIds = wantMerges?.OrderBy(x => x).ToList() ?? [];
        }

        foreach (int id in delta.LaneBefore.Keys) delta.LaneAfter[id] = world.LaneSections.TryGetValue(id, out LaneSection after) ? CloneLane(after) : null;
        foreach (int id in delta.JunctionBefore.Keys) delta.JunctionAfter[id] = world.Junctions.TryGetValue(id, out Junction afterJ) ? CloneJunction(afterJ) : null;
        delta.NextLaneAfter = ids.Lane;
        delta.NextJunctionAfter = ids.Junction;
        return res;
    }

    public static IEnumerable<int> GetOutgoingLaneConnections(Dictionary<int, LaneSection> sections, int laneSectionId)
    {
        if (!sections.TryGetValue(laneSectionId, out LaneSection s)) yield break;
        if (s.ContinuesTo.HasValue) yield return s.ContinuesTo.Value;
        if (s.LeftGluedLaneSectionId.HasValue) yield return s.LeftGluedLaneSectionId.Value;
        if (s.RightGluedLaneSectionId.HasValue) yield return s.RightGluedLaneSectionId.Value;
        foreach (int forkId in s.ForkLaneSectionIds) yield return forkId;
        if (s.EndOnlyGluedLaneSectionIds.HasValue)
        {
            var eo = s.EndOnlyGluedLaneSectionIds.Value;
            if (eo.FrontLeft.HasValue) yield return eo.FrontLeft.Value;
            if (eo.FrontRight.HasValue) yield return eo.FrontRight.Value;
            if (eo.FrontOppositeDirection.HasValue) yield return eo.FrontOppositeDirection.Value;
        }
    }

        private static bool HostGap(WorldState world, Junction j)
    {
        LanePointLocator a = j.LeftTargetLanePoint;
        LanePointLocator b = j.RightTargetLanePoint;
        if (a.LaneSectionId == b.LaneSectionId) return false;
        if (!world.LaneSections.ContainsKey(a.LaneSectionId) || !world.LaneSections.ContainsKey(b.LaneSectionId)) return false;
        return FindContinuousLanePath(world.LaneSections, a.LaneSectionId, a.PointIndex, b.LaneSectionId, b.PointIndex) == null;
    }
    
    private static bool ReferencesAny(LaneSection s, HashSet<int> ids)
    {
        return (s.ContinuesFrom.HasValue && ids.Contains(s.ContinuesFrom.Value)) || (s.ContinuesTo.HasValue && ids.Contains(s.ContinuesTo.Value)) || (s.LeftGluedLaneSectionId.HasValue && ids.Contains(s.LeftGluedLaneSectionId.Value)) || (s.RightGluedLaneSectionId.HasValue && ids.Contains(s.RightGluedLaneSectionId.Value)) || (s.OppositeDirectionGluedLaneSectionId.HasValue && ids.Contains(s.OppositeDirectionGluedLaneSectionId.Value));
    }

    private static bool IsMissing(WorldState world, int? id)
    {
        return id.HasValue && !world.LaneSections.ContainsKey(id.Value);
    }

    private static int? DropMissing(WorldState world, int? id)
    {
        return IsMissing(world, id) ? null : id;
    }

    private static bool HasMissingExtraReference(WorldState world, LaneSection s)
    {
        if (IsMissing(world, s.OppositeDirectionStartGluedLaneSectionId) || IsMissing(world, s.OppositeDirectionEndGluedLaneSectionId)) return true;
        if (!s.EndOnlyGluedLaneSectionIds.HasValue) return false;
        EndOnlyGluedLaneSectionIds e = s.EndOnlyGluedLaneSectionIds.Value;
        return IsMissing(world, e.FrontLeft) || IsMissing(world, e.FrontRight) || IsMissing(world, e.BackLeft) || IsMissing(world, e.BackRight) || IsMissing(world, e.FrontOppositeDirection) || IsMissing(world, e.BackOppositeDirection);
    }

    private static EndOnlyGluedLaneSectionIds? DropMissingEndOnly(WorldState world, EndOnlyGluedLaneSectionIds? value)
    {
        if (!value.HasValue) return null;
        EndOnlyGluedLaneSectionIds e = value.Value;
        e.FrontLeft = DropMissing(world, e.FrontLeft);
        e.FrontRight = DropMissing(world, e.FrontRight);
        e.BackLeft = DropMissing(world, e.BackLeft);
        e.BackRight = DropMissing(world, e.BackRight);
        e.FrontOppositeDirection = DropMissing(world, e.FrontOppositeDirection);
        e.BackOppositeDirection = DropMissing(world, e.BackOppositeDirection);
        bool any = e.FrontLeft.HasValue || e.FrontRight.HasValue || e.BackLeft.HasValue || e.BackRight.HasValue || e.FrontOppositeDirection.HasValue || e.BackOppositeDirection.HasValue;
        return any ? e : null;
    }

    private static int? Drop(int? id, HashSet<int> ids)
    {
        return id.HasValue && ids.Contains(id.Value) ? null : id;
    }

    private static bool SameSet(List<int> list, HashSet<int> set)
    {
        if (set == null) return list.Count == 0;
        return list.Count == set.Count && list.All(set.Contains);
    }

    public static void Revert(WorldState world, Ids ids, RoadDelta delta)
    {
        foreach (KeyValuePair<int, LaneSection> pair in delta.LaneBefore)
        {
            if (pair.Value == null) world.LaneSections.Remove(pair.Key);
            else world.LaneSections[pair.Key] = CloneLane(pair.Value);
        }
        foreach (KeyValuePair<int, Junction> pair in delta.JunctionBefore)
        {
            if (pair.Value == null) world.Junctions.Remove(pair.Key);
            else world.Junctions[pair.Key] = CloneJunction(pair.Value);
        }
        ids.Lane = delta.NextLaneBefore;
        ids.Junction = delta.NextJunctionBefore;
    }

    public static void Reapply(WorldState world, Ids ids, RoadDelta delta)
    {
        foreach (KeyValuePair<int, LaneSection> pair in delta.LaneAfter)
        {
            if (pair.Value == null) world.LaneSections.Remove(pair.Key);
            else world.LaneSections[pair.Key] = CloneLane(pair.Value);
        }
        foreach (KeyValuePair<int, Junction> pair in delta.JunctionAfter)
        {
            if (pair.Value == null) world.Junctions.Remove(pair.Key);
            else world.Junctions[pair.Key] = CloneJunction(pair.Value);
        }
        ids.Lane = delta.NextLaneAfter;
        ids.Junction = delta.NextJunctionAfter;
    }

    public static double NormalizeAngle(double angle)
    {
        while (angle > Math.PI) angle -= 2.0 * Math.PI;
        while (angle <= -Math.PI) angle += 2.0 * Math.PI;
        return angle;
    }

    public static LanePoint GetLanePointFromLocator(Dictionary<int, LaneSection> laneSections, LanePointLocator locator)
    {
        if (!laneSections.TryGetValue(locator.LaneSectionId, out var section)) throw new KeyNotFoundException($"LaneSection {locator.LaneSectionId} not found");
        if (locator.PointIndex < 0 || locator.PointIndex >= section.Points.Count) throw new IndexOutOfRangeException($"Point index {locator.PointIndex} out of range for lane {locator.LaneSectionId}");
        return section.Points[locator.PointIndex];
    }

    public static Vec2 GetPositionFromLaneCreationPoint(Dictionary<int, LaneSection> laneSections, LaneCreationPoint point)
    {
        if (point.Type == LaneCreationPointType.Absolute || point.Type == LaneCreationPointType.SnappedIntersectionCenter) return new Vec2(point.X, point.Y);

        if (point.Type == LaneCreationPointType.Midpoint)
        {
            var p0 = GetLanePointFromLocator(laneSections, point.SpanEndLocators[0]);
            var p1 = GetLanePointFromLocator(laneSections, point.SpanEndLocators[1]);
            return new Vec2((p0.X + p1.X) / 2.0, (p0.Y + p1.Y) / 2.0);
        }

        var lp = GetLanePointFromLocator(laneSections, point.Locator);
        return new Vec2(lp.X, lp.Y);
    }

    public static LanePointLocator GetMidpointLocatorCloserTo(Dictionary<int, LaneSection> laneSections, LaneCreationPoint midpoint, double x, double y)
    {
        var p0 = GetLanePointFromLocator(laneSections, midpoint.SpanEndLocators[0]);
        var p1 = GetLanePointFromLocator(laneSections, midpoint.SpanEndLocators[1]);
        double d0 = (x - p0.X) * (x - p0.X) + (y - p0.Y) * (y - p0.Y);
        double d1 = (x - p1.X) * (x - p1.X) + (y - p1.Y) * (y - p1.Y);
        return d0 <= d1 ? midpoint.SpanEndLocators[0] : midpoint.SpanEndLocators[1];
    }

    public static double GetElevationFromLaneCreationPoint(WorldState world, LaneCreationPoint point)
    {
        if (point.Type == LaneCreationPointType.Absolute) return point.Elevation;
        if (point.Type == LaneCreationPointType.SnappedRoadEndIn || point.Type == LaneCreationPointType.SnappedRoadEndOut || point.Type == LaneCreationPointType.GluedPoint)
        {
            return Math.Round(GetLanePointFromLocator(world.LaneSections, point.Locator).Elevation);
        }
        if (point.Type == LaneCreationPointType.Midpoint)
        {
            return Math.Round(GetLanePointFromLocator(world.LaneSections, point.SpanEndLocators[0]).Elevation);
        }
        if (point.Type == LaneCreationPointType.SnappedIntersectionCenter && world.Intersections.TryGetValue(point.IntersectionId, out var inter) && inter.RoadEnds.Count > 0 && inter.RoadEnds[0].LaneEnds.Count > 0)
        {
            return Math.Round(GetLanePointFromLocator(world.LaneSections, inter.RoadEnds[0].LaneEnds[0].LanePointLocator).Elevation);
        }
        return world.RoadPlacementElevation;
    }

    public static LanePointLocator? GetNextPoint(Dictionary<int, LaneSection> laneSections, LanePointLocator loc)
    {
        if (!laneSections.TryGetValue(loc.LaneSectionId, out var sec)) return null;
        if (loc.PointIndex + 1 < sec.Points.Count) return new LanePointLocator { LaneSectionId = sec.Id, PointIndex = loc.PointIndex + 1 };
        if (sec.ContinuesTo.HasValue) return new LanePointLocator { LaneSectionId = sec.ContinuesTo.Value, PointIndex = 0 };
        return null;
    }

    public static LanePointLocator? GetPreviousPoint(Dictionary<int, LaneSection> laneSections, LanePointLocator loc)
    {
        if (!laneSections.TryGetValue(loc.LaneSectionId, out var sec)) return null;
        if (loc.PointIndex > 0) return new LanePointLocator { LaneSectionId = sec.Id, PointIndex = loc.PointIndex - 1 };
        if (sec.ContinuesFrom.HasValue && laneSections.TryGetValue(sec.ContinuesFrom.Value, out var prev)) return new LanePointLocator { LaneSectionId = prev.Id, PointIndex = prev.Points.Count - 1 };
        return null;
    }

    public static LanePointLocator? GetLeftGluedLanePoint(Dictionary<int, LaneSection> laneSections, LanePointLocator loc)
    {
        if (laneSections.TryGetValue(loc.LaneSectionId, out var sec) && sec.LeftGluedLaneSectionId.HasValue) return new LanePointLocator { LaneSectionId = sec.LeftGluedLaneSectionId.Value, PointIndex = loc.PointIndex };
        return null;
    }

    public static LanePointLocator? GetRightGluedLanePoint(Dictionary<int, LaneSection> laneSections, LanePointLocator loc)
    {
        if (laneSections.TryGetValue(loc.LaneSectionId, out var sec) && sec.RightGluedLaneSectionId.HasValue) return new LanePointLocator { LaneSectionId = sec.RightGluedLaneSectionId.Value, PointIndex = loc.PointIndex };
        return null;
    }

    public static LanePointLocator? GetOppositeDirectionGluedLanePoint(Dictionary<int, LaneSection> laneSections, LanePointLocator loc)
    {
        if (!laneSections.TryGetValue(loc.LaneSectionId, out var sec) || !sec.OppositeDirectionGluedLaneSectionId.HasValue) return null;
        if (!laneSections.TryGetValue(sec.OppositeDirectionGluedLaneSectionId.Value, out var opp)) return null;
        return new LanePointLocator
        {
            LaneSectionId = opp.Id,
            PointIndex = opp.Points.Count - 1 - loc.PointIndex
        };
    }

    public static LanePointLocator? GetLeftOppositeDirectionGluedLanePoint(Dictionary<int, LaneSection> laneSections, DrivingSide drivingSide, LanePointLocator loc) => drivingSide == DrivingSide.Right ? GetOppositeDirectionGluedLanePoint(laneSections, loc) : null;

    public static LanePointLocator? GetRightOppositeDirectionGluedLanePoint(Dictionary<int, LaneSection> laneSections, DrivingSide drivingSide, LanePointLocator loc) => drivingSide == DrivingSide.Left ? GetOppositeDirectionGluedLanePoint(laneSections, loc) : null;

    public static string GetSideGluedToLocatorOn(WorldState world, LaneCreationPoint point)
    {
        if (point.GluedToLocatorOn == GluedSide.Left) return "left";
        if (point.GluedToLocatorOn == GluedSide.Right) return "right";
        return world.DrivingSide == DrivingSide.Right ? "left" : "right";
    }

    public static List<GluedSpanEntry> GetGluedLaneSpan(Dictionary<int, LaneSection> laneSections, DrivingSide drivingSide, LanePointLocator start, string mode, int? anchorSectionId)
    {
        var visited = new HashSet<int>();
        var result = new List<GluedSpanEntry>();
        var queue = new Queue<GluedSpanEntry>();
        queue.Enqueue(new GluedSpanEntry { Locator = start, Offset = 0, DirectionOfTravel = 1 });

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!visited.Add(cur.Locator.LaneSectionId)) continue;
            if (!laneSections.TryGetValue(cur.Locator.LaneSectionId, out var sec)) continue;
            if (cur.Locator.PointIndex < 0 || cur.Locator.PointIndex >= sec.Points.Count) continue;

            bool atStart = cur.Locator.PointIndex == 0;
            bool atEnd = cur.Locator.PointIndex == sec.Points.Count - 1;
            bool isOpen = (atStart && (!sec.ContinuesFrom.HasValue || sec.ContinuesFrom == 0)) || (atEnd && (!sec.ContinuesTo.HasValue || sec.ContinuesTo == 0));

            bool include = (mode != "open ends only" && mode != "open ends or width-change ends") || isOpen || (mode == "open ends or width-change ends" && IsWidthChangeBoundaryEndpoint(laneSections, drivingSide, sec, cur.Locator));

            if (include) result.Add(cur);

            var left = GetLeftGluedLanePoint(laneSections, cur.Locator);
            var right = GetRightGluedLanePoint(laneSections, cur.Locator);
            var oppLeft = mode == "same direction glued lane points only" ? null : GetLeftOppositeDirectionGluedLanePoint(laneSections, drivingSide, cur.Locator);
            var oppRight = mode == "same direction glued lane points only" ? null : GetRightOppositeDirectionGluedLanePoint(laneSections, drivingSide, cur.Locator);

            if (left.HasValue) queue.Enqueue(new GluedSpanEntry { Locator = left.Value, Offset = cur.Offset - cur.DirectionOfTravel, DirectionOfTravel = cur.DirectionOfTravel });
            if (oppLeft.HasValue) queue.Enqueue(new GluedSpanEntry { Locator = oppLeft.Value, Offset = cur.Offset - cur.DirectionOfTravel, DirectionOfTravel = -cur.DirectionOfTravel });
            if (right.HasValue) queue.Enqueue(new GluedSpanEntry { Locator = right.Value, Offset = cur.Offset + cur.DirectionOfTravel, DirectionOfTravel = cur.DirectionOfTravel });
            if (oppRight.HasValue) queue.Enqueue(new GluedSpanEntry { Locator = oppRight.Value, Offset = cur.Offset + cur.DirectionOfTravel, DirectionOfTravel = -cur.DirectionOfTravel });
        }

        result.Sort((a, b) => a.Offset.CompareTo(b.Offset));

        if (anchorSectionId.HasValue && result.Count > 1)
        {
            int idx = result.FindIndex(e => e.Locator.LaneSectionId == anchorSectionId.Value);
            if (idx != -1)
            {
                bool validOrder = true;
                if (idx < result.Count - 1)
                {
                    var nextLoc = result[idx + 1].Locator;
                    var r = GetRightGluedLanePoint(laneSections, result[idx].Locator);
                    var ro = GetRightOppositeDirectionGluedLanePoint(laneSections, drivingSide, result[idx].Locator);
                    if (!((r.HasValue && r.Value.LaneSectionId == nextLoc.LaneSectionId) || (ro.HasValue && ro.Value.LaneSectionId == nextLoc.LaneSectionId))) validOrder = false;
                }
                else if (idx > 0)
                {
                    var prevLoc = result[idx - 1].Locator;
                    var l = GetLeftGluedLanePoint(laneSections, result[idx].Locator);
                    var lo = GetLeftOppositeDirectionGluedLanePoint(laneSections, drivingSide, result[idx].Locator);
                    if (!((l.HasValue && l.Value.LaneSectionId == prevLoc.LaneSectionId) || (lo.HasValue && lo.Value.LaneSectionId == prevLoc.LaneSectionId))) validOrder = false;
                }
                if (!validOrder) result.Reverse();
            }
        }

        return result;
    }

    public static bool IsWidthChangeBoundaryEndpoint(Dictionary<int, LaneSection> laneSections, DrivingSide drivingSide, LaneSection sec, LanePointLocator loc)
    {
        if (loc.PointIndex == 0 && sec.ContinuesFrom.HasValue && sec.ContinuesFrom.Value != 0 &&
            laneSections.TryGetValue(sec.ContinuesFrom.Value, out var prev) && prev.Points.Count > 0)
        {
            int curWidth = GetGluedLaneSpan(laneSections, drivingSide, loc, "all glued lane points", null).Count;
            int prevWidth = GetGluedLaneSpan(laneSections, drivingSide, new LanePointLocator { LaneSectionId = prev.Id, PointIndex = prev.Points.Count - 1 }, "all glued lane points", null).Count;
            return curWidth != prevWidth;
        }
        if (loc.PointIndex == sec.Points.Count - 1 && sec.ContinuesTo.HasValue && sec.ContinuesTo.Value != 0 &&
            laneSections.TryGetValue(sec.ContinuesTo.Value, out var next) && next.Points.Count > 0)
        {
            int curWidth = GetGluedLaneSpan(laneSections, drivingSide, loc, "all glued lane points", null).Count;
            int nextWidth = GetGluedLaneSpan(laneSections, drivingSide, new LanePointLocator { LaneSectionId = next.Id, PointIndex = 0 }, "all glued lane points", null).Count;
            return curWidth != nextWidth;
        }
        return false;
    }

    public static double RoundElevation(double value) => Math.Round(value, MidpointRounding.AwayFromZero);
}
