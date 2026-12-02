using System;
using System.Collections.Generic;
using System.Linq;
using static JustCity.Script.Level.Building.Road.Logic.RoadConstruction;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.Logic;

public class Conflict
{
    public int ExistingSection;
    public int DraftSection;
    public int DraftIndex;
}

public class PlacementResult
{
    public bool Ok;
    public string Reason;
    public double Cost;
    public List<Conflict> Conflicts = [];
}

public static class RoadValidation
{
    public static PlacementResult Evaluate(WorldState world, RoadIndex index, ConstructionAction action, double balance, Func<double, double, double, bool> terrainBlocked)
    {
        PlacementResult result = new();
        if (action == null || !action.Exists)
        {
            result.Reason = action?.Why ?? "none";
            return result;
        }

        result.Cost = GetConstructionActionCost(action, world.LaneSections);
        if (action.Steps.Any(s => s.IsProhibited))
        {
            result.Reason = "ramp";
            return result;
        }

        List<LaneSection> created = [.. action.Steps.Where(s => s.Type == ConstructionStepType.CreateLaneSection).Select(s => s.LaneSection)];
        if (created.Count > 0)
        {
            HashSet<int> skip = ReferencedExisting(world, action.Steps, created);

            foreach (LaneSection c in created)
            {
                if (SelfIntersects(c.Points))
                {
                    result.Reason = "self";
                    result.Conflicts.Add(new Conflict { ExistingSection = -1, DraftSection = c.Id, DraftIndex = c.Points.Count / 2 });
                    return result;
                }
            }

            Dictionary<int, LaneSection> createdById = created.ToDictionary(s => s.Id);
            HashSet<int> GetDraftGluedGroup(int startId)
            {
                HashSet<int> group = [];
                Queue<int> q = new([startId]);
                while (q.Count > 0)
                {
                    int curId = q.Dequeue();
                    if (!group.Add(curId) || !createdById.TryGetValue(curId, out LaneSection s)) continue;
                    if (s.LeftGluedLaneSectionId.HasValue && createdById.ContainsKey(s.LeftGluedLaneSectionId.Value)) q.Enqueue(s.LeftGluedLaneSectionId.Value);
                    if (s.RightGluedLaneSectionId.HasValue && createdById.ContainsKey(s.RightGluedLaneSectionId.Value)) q.Enqueue(s.RightGluedLaneSectionId.Value);
                    if (s.OppositeDirectionGluedLaneSectionId.HasValue && createdById.ContainsKey(s.OppositeDirectionGluedLaneSectionId.Value)) q.Enqueue(s.OppositeDirectionGluedLaneSectionId.Value);
                }
                return group;
            }

            double overlapSq = OverlapDistanceThreshold * OverlapDistanceThreshold;
            double jointSq = (1.5 * LaneWidth) * (1.5 * LaneWidth);
            for (int aIdx = 0; aIdx < created.Count; aIdx++)
            {
                LaneSection a = created[aIdx];
                HashSet<int> sameSpan = GetDraftGluedGroup(a.Id);

                HashSet<int> fromSpan = a.ContinuesFrom.HasValue && createdById.ContainsKey(a.ContinuesFrom.Value) ? GetDraftGluedGroup(a.ContinuesFrom.Value) : [];
                HashSet<int> toSpan = a.ContinuesTo.HasValue && createdById.ContainsKey(a.ContinuesTo.Value) ? GetDraftGluedGroup(a.ContinuesTo.Value) : [];

                for (int bIdx = aIdx + 1; bIdx < created.Count; bIdx++)
                {
                    LaneSection b = created[bIdx];
                    if (sameSpan.Contains(b.Id)) continue;
                    bool joinsAtAStart = fromSpan.Contains(b.Id);
                    bool joinsAtAEnd = toSpan.Contains(b.Id);

                    for (int i = 0; i < a.Points.Count; i++)
                    {
                        LanePoint p = a.Points[i];
                        bool nearAStart = joinsAtAStart && ((p.X - a.Points[0].X) * (p.X - a.Points[0].X) + (p.Y - a.Points[0].Y) * (p.Y - a.Points[0].Y) < jointSq);
                        bool nearAEnd = joinsAtAEnd && ((p.X - a.Points[^1].X) * (p.X - a.Points[^1].X) + (p.Y - a.Points[^1].Y) * (p.Y - a.Points[^1].Y) < jointSq);
                        for (int j = 0; j < b.Points.Count; j++)
                        {
                            LanePoint q = b.Points[j];
                            if (nearAStart && ((q.X - a.Points[0].X) * (q.X - a.Points[0].X) + (q.Y - a.Points[0].Y) * (q.Y - a.Points[0].Y) < jointSq)) continue;
                            if (nearAEnd && ((q.X - a.Points[^1].X) * (q.X - a.Points[^1].X) + (q.Y - a.Points[^1].Y) * (q.Y - a.Points[^1].Y) < jointSq)) continue;
                            if (Math.Abs(q.Elevation - p.Elevation) >= OverlapElevationThreshold) continue;
                            double dx = q.X - p.X, dy = q.Y - p.Y;
                            if (dx * dx + dy * dy < overlapSq)
                            {
                                result.Reason = "overlap";
                                result.Conflicts.Add(new Conflict { ExistingSection = -1, DraftSection = a.Id, DraftIndex = i });
                                return result;
                            }
                        }
                    }
                }
            }

            List<RoadIndex.Entry> near = [];
            foreach (LaneSection c in created)
            {
                HashSet<int> startConnected = [];
                HashSet<int> endConnected = [];

                if (c.ContinuesFrom.HasValue) startConnected.Add(c.ContinuesFrom.Value);
                if (c.ContinuesTo.HasValue) endConnected.Add(c.ContinuesTo.Value);

                if (c.EndOnlyGluedLaneSectionIds.HasValue)
                {
                    var eo = c.EndOnlyGluedLaneSectionIds.Value;
                    if (eo.BackLeft.HasValue && eo.BackLeft.Value >= 0) startConnected.Add(eo.BackLeft.Value);
                    if (eo.BackRight.HasValue && eo.BackRight.Value >= 0) startConnected.Add(eo.BackRight.Value);
                    if (eo.BackOppositeDirection.HasValue && eo.BackOppositeDirection.Value >= 0) startConnected.Add(eo.BackOppositeDirection.Value);
                    if (eo.FrontLeft.HasValue && eo.FrontLeft.Value >= 0) endConnected.Add(eo.FrontLeft.Value);
                    if (eo.FrontRight.HasValue && eo.FrontRight.Value >= 0) endConnected.Add(eo.FrontRight.Value);
                    if (eo.FrontOppositeDirection.HasValue && eo.FrontOppositeDirection.Value >= 0) endConnected.Add(eo.FrontOppositeDirection.Value);
                }

                LanePoint pStart = c.Points[0];
                LanePoint pEnd = c.Points[^1];
                double jointRadius = 1.5 * LaneWidth;
                double jointRadiusSq = jointRadius * jointRadius;
                double chainReach = jointRadius + OverlapDistanceThreshold;

                if (action.IsGluedAlong)
                {
                    void AddNeighborByProximity(int? neighborId)
                    {
                        if (!neighborId.HasValue || !world.LaneSections.TryGetValue(neighborId.Value, out LaneSection nb) || nb.Points.Count == 0) return;
                        double ds = Math.Min(
                            (nb.Points[0].X - pStart.X) * (nb.Points[0].X - pStart.X) + (nb.Points[0].Y - pStart.Y) * (nb.Points[0].Y - pStart.Y),
                            (nb.Points[^1].X - pStart.X) * (nb.Points[^1].X - pStart.X) + (nb.Points[^1].Y - pStart.Y) * (nb.Points[^1].Y - pStart.Y));
                        double de = Math.Min(
                            (nb.Points[0].X - pEnd.X) * (nb.Points[0].X - pEnd.X) + (nb.Points[0].Y - pEnd.Y) * (nb.Points[0].Y - pEnd.Y),
                            (nb.Points[^1].X - pEnd.X) * (nb.Points[^1].X - pEnd.X) + (nb.Points[^1].Y - pEnd.Y) * (nb.Points[^1].Y - pEnd.Y));
                        if (ds <= chainReach * chainReach) startConnected.Add(nb.Id);
                        if (de <= chainReach * chainReach) endConnected.Add(nb.Id);
                    }

                    foreach (ConstructionStep step in action.Steps)
                    {
                        if (step.Type == ConstructionStepType.SplitLaneSection &&
                            world.LaneSections.TryGetValue(step.LaneSectionToSplitId, out LaneSection host))
                        {
                            AddNeighborByProximity(host.ContinuesFrom);
                            AddNeighborByProximity(host.ContinuesTo);
                        }
                    }

                    foreach (int? hid in new[] { c.LeftGluedLaneSectionId, c.RightGluedLaneSectionId, c.OppositeDirectionGluedLaneSectionId })
                    {
                        if (hid.HasValue && hid.Value >= 0 && world.LaneSections.TryGetValue(hid.Value, out LaneSection host))
                        {
                            AddNeighborByProximity(host.ContinuesFrom);
                            AddNeighborByProximity(host.ContinuesTo);
                        }
                    }
                }

                if (startConnected.Count > 0)
                {
                    startConnected = RoadWorld.WithGluedSpans(world, startConnected);
                    ExpandConnectedChain(world, startConnected, pStart, chainReach);
                    startConnected = RoadWorld.WithGluedSpans(world, startConnected);
                }
                if (endConnected.Count > 0)
                {
                    endConnected = RoadWorld.WithGluedSpans(world, endConnected);
                    ExpandConnectedChain(world, endConnected, pEnd, chainReach);
                    endConnected = RoadWorld.WithGluedSpans(world, endConnected);
                }

                for (int i = 0; i < c.Points.Count; i++)
                {
                    LanePoint p = c.Points[i];
                    near.Clear();
                    index.Query(p.X, p.Y, OverlapDistanceThreshold, near);
                    foreach (RoadIndex.Entry e in near)
                    {
                        if (skip.Contains(e.Section) || !world.LaneSections.TryGetValue(e.Section, out LaneSection other) || e.Index >= other.Points.Count) continue;

                        bool nearStart = startConnected.Contains(e.Section) && ((p.X - pStart.X) * (p.X - pStart.X) + (p.Y - pStart.Y) * (p.Y - pStart.Y) < jointRadiusSq);
                        bool nearEnd = endConnected.Contains(e.Section) && ((p.X - pEnd.X) * (p.X - pEnd.X) + (p.Y - pEnd.Y) * (p.Y - pEnd.Y) < jointRadiusSq);
                        if (nearStart || nearEnd) continue;

                        LanePoint q = other.Points[e.Index];
                        if (Math.Abs(q.Elevation - p.Elevation) >= OverlapElevationThreshold) continue;
                        double dx = q.X - p.X, dy = q.Y - p.Y;
                        if (dx * dx + dy * dy >= OverlapDistanceThreshold * OverlapDistanceThreshold) continue;
                        result.Conflicts.Add(new Conflict { ExistingSection = e.Section, DraftSection = c.Id, DraftIndex = i });
                        break;
                    }
                    if (result.Conflicts.Count > 0 && result.Conflicts[^1].DraftSection == c.Id) break;
                }
            }
            if (result.Conflicts.Count > 0)
            {
                result.Reason = "overlap";
                return result;
            }

            if (terrainBlocked != null)
            {
                double half = LaneWidth * 0.5;
                foreach (LaneSection c in created)
                {
                    for (int i = 0; i < c.Points.Count; i++)
                    {
                        LanePoint p = c.Points[i];
                        double nx = -Math.Sin(p.Angle) * half, ny = Math.Cos(p.Angle) * half;
                        if (terrainBlocked(p.X, p.Y, p.Elevation) || terrainBlocked(p.X + nx, p.Y + ny, p.Elevation) || terrainBlocked(p.X - nx, p.Y - ny, p.Elevation))
                        {
                            result.Reason = "terrain";
                            result.Conflicts.Add(new Conflict { ExistingSection = -1, DraftSection = c.Id, DraftIndex = i });
                            return result;
                        }
                    }
                }
            }
        }

        if (result.Cost > balance)
        {
            result.Reason = "money";
            return result;
        }

        result.Ok = true;
        return result;
    }

    private static void ExpandConnectedChain(WorldState world, HashSet<int> set, LanePoint anchor, double maxDist)
    {
        double maxDistSq = maxDist * maxDist;
        Queue<int> queue = new(set);

        while (queue.Count > 0)
        {
            int id = queue.Dequeue();
            if (!world.LaneSections.TryGetValue(id, out LaneSection s) || s.Points.Count == 0) continue;

            void TryEnqueue(int? nextId)
            {
                if (!nextId.HasValue || set.Contains(nextId.Value)) return;
                if (!world.LaneSections.TryGetValue(nextId.Value, out LaneSection next) || next.Points.Count == 0) return;

                LanePoint a = next.Points[0];
                LanePoint b = next.Points[^1];
                double da = (a.X - anchor.X) * (a.X - anchor.X) + (a.Y - anchor.Y) * (a.Y - anchor.Y);
                double db = (b.X - anchor.X) * (b.X - anchor.X) + (b.Y - anchor.Y) * (b.Y - anchor.Y);
                if (Math.Min(da, db) <= maxDistSq)
                {
                    set.Add(nextId.Value);
                    queue.Enqueue(nextId.Value);
                }
            }

            TryEnqueue(s.ContinuesFrom);
            TryEnqueue(s.ContinuesTo);
        }
    }

    private static HashSet<int> ReferencedExisting(WorldState world, List<ConstructionStep> steps, List<LaneSection> created)
    {
        HashSet<int> skip = [];
        void Add(int? id) { if (id.HasValue && id.Value >= 0) skip.Add(id.Value); }

        foreach (ConstructionStep step in steps) if (step.Type == ConstructionStepType.SplitLaneSection) skip.Add(step.LaneSectionToSplitId);

        foreach (LaneSection c in created)
        {
            Add(c.LeftGluedLaneSectionId);
            Add(c.RightGluedLaneSectionId);
            Add(c.OppositeDirectionGluedLaneSectionId);
        }
        return WithGluedSpans(world, skip);
    }

    private static bool SelfIntersects(List<LanePoint> points)
    {
        int gap = (int)Math.Ceiling(2.0 * LaneWidth / LanePointSpacing);
        int stride = points.Count > 500 ? 3 : 1;
        double limit = LaneWidth * LaneWidth;
        for (int i = 0; i < points.Count; i += stride)
        {
            for (int j = i + gap; j < points.Count; j += stride)
            {
                if (Math.Abs(points[i].Elevation - points[j].Elevation) >= OverlapElevationThreshold) continue;
                double dx = points[i].X - points[j].X, dy = points[i].Y - points[j].Y;
                if (dx * dx + dy * dy < limit) return true;
            }
        }
        return false;
    }

    public static double GetLanePaidCost(LaneSection sec)
    {
        double rate = GetBasePointCost(sec);
        double total = 0;
        foreach (LanePoint p in sec.Points) total += rate + p.Elevation;
        return total;
    }

    private static double GetBasePointCost(LaneSection sec)
    {
        bool glued = sec.OppositeDirectionGluedLaneSectionId.HasValue || sec.OppositeDirectionStartGluedLaneSectionId.HasValue || sec.OppositeDirectionEndGluedLaneSectionId.HasValue || sec.LeftGluedLaneSectionId.HasValue || sec.RightGluedLaneSectionId.HasValue;
        return glued ? 1.25 : 2.0;
    }

    public static double GetConstructionActionCost(ConstructionAction action, Dictionary<int, LaneSection> existingLanes)
    {
        if (!action.Exists) return 0;

        double cost = 0;
        foreach (var step in action.Steps)
        {
            if (step.Type == ConstructionStepType.CreateLaneSection)
            {
                double baseRate = GetBasePointCost(step.LaneSection);
                foreach (var p in step.LaneSection.Points) cost += baseRate + p.Elevation;
            }
            else if (step.Type == ConstructionStepType.DeleteLaneSection && existingLanes.TryGetValue(step.LaneSectionId, out var del))
            {
                if (del.PaidCost > 0) cost -= del.PaidCost;
                else
                {
                    double baseRate = GetBasePointCost(del);
                    foreach (var p in del.Points) cost -= baseRate + p.Elevation;
                }
            }
            else if (step.Type == ConstructionStepType.CreateJunction) cost += JunctionPlacementCost;
            else if (step.Type == ConstructionStepType.CreateIntersection) cost += IntersectionPlacementCost;
        }
        return cost;
    }
}
