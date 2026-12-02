using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using JustCity.Script.Level.Building.Road.Graph;
using JustCity.Script.Level.Building.Road.Logic;
using static JustCity.Script.Level.Building.Road.Logic.RoadConstruction;
using static JustCity.Script.Level.Building.Road.Logic.RoadCurves;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.View;

public enum RoadRenderLayerKind
{
    Sidewalk,
    Tarmac,
    Markings,
    GiveWayLines,
    KeepClear,
    TrafficLights,
    Shadow,
    HighLevelSidewalk,
    HighLevelTarmac,
    ElevationOverlay,
    ElevationMarker
}

public struct ThemePalette
{
    public uint AsphaltColor;
    public uint SidewalkColor;
    public uint ElevatedSidewalkColor;
    public uint WhiteLineColor;
    public uint YellowLineColor;
    public uint TrafficLightGreen;
    public uint TrafficLightAmber;
    public uint TrafficLightRed;

    public static ThemePalette Get(bool darkMode)
    {
        if (darkMode)
        {
            return new ThemePalette
            {
                AsphaltColor = 0x555555,
                SidewalkColor = 0xC0C0C0,
                ElevatedSidewalkColor = 0xFFFFFF,
                WhiteLineColor = 0xC0C0C0,
                YellowLineColor = 0xB8A227,
                TrafficLightGreen = 0x6AC932,
                TrafficLightAmber = 0xEBC834,
                TrafficLightRed = 0xD93D00
            };
        }
        return new ThemePalette
        {
            AsphaltColor = 0xFFFFFF,
            SidewalkColor = 0x909090,
            ElevatedSidewalkColor = 0x000000,
            WhiteLineColor = 0x909090,
            YellowLineColor = 0xEBCF34,
            TrafficLightGreen = 0x6AC932,
            TrafficLightAmber = 0xEBCF34,
            TrafficLightRed = 0xD93D00
        };
    }
}

public class RenderPolygon
{
    public RoadRenderLayerKind Layer;
    public int ElevationLevel;
    public List<Vec2> Vertices = [];
    public uint Color;
    public double Alpha = 1.0;
    public double ShadowOffset;
    public bool IsArrow;
}

public class RenderCircle
{
    public RoadRenderLayerKind Layer;
    public int ElevationLevel;
    public Vec2 Center;
    public double Radius;
    public uint Color;
    public double Alpha = 1.0;
}

public class RoadRenderOutput
{
    public List<RenderPolygon> Polygons = [];
    public List<RenderCircle> Circles = [];
}

public partial class RoadRenderer : Node2D
{
    [Export] public bool ShowDebug { get; set; } = false;
    [Export] public bool DarkMode { get; set; } = false;
    public RoadGraph Network { get; set; }
    [Export] public bool ShowDirectionArrows { get; set; } = true;
    [Export] public bool SmoothAttachments { get; set; } = true;

    public static bool LogDropped;

    private bool builtArrows = true;
    private bool builtSmooth = true;

    private class Compiled
    {
        public RoadRenderLayerKind Layer;
        public int Level;
        public Vector2[] Points;
        public Color Color;
    }

    private class CompiledCircle
    {
        public int Level;
        public Vector2 Center;
        public float Radius;
        public Color Color;
    }

    private class Cached
    {
        public List<Compiled> Arrows = [];
        public object Source;
        public object[] Deps = [];
        public List<Compiled> Polygons = [];
        public List<CompiledCircle> Circles = [];
    }

    private static readonly RoadRenderLayerKind[] DrawOrder =
    [
        RoadRenderLayerKind.Shadow,
        RoadRenderLayerKind.Sidewalk,
        RoadRenderLayerKind.Tarmac,
        RoadRenderLayerKind.Markings,
        RoadRenderLayerKind.GiveWayLines
    ];

    private readonly Dictionary<int, Cached> lanes = [];
    private readonly List<Cached> others = [];
    private readonly Dictionary<int, List<Compiled>> groups = [];
    private readonly Dictionary<int, List<CompiledCircle>> circles = [];
    private RoadGraph built;
    private int builtVersion = -1;
    private bool builtDark;

    public override void _Process(double delta)
    {
        if (Network != null && (Network != built || Network.Version != builtVersion || builtDark != DarkMode || builtArrows != ShowDirectionArrows || builtSmooth != SmoothAttachments)) QueueRedraw();
    }
    private static Color ToColor(uint rgb, double alpha)
    {
        return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, (float)alpha);
    }

    private static int GroupKey(int level, RoadRenderLayerKind layer)
    {
        return level * 32 + (int)layer;
    }

    private static IEnumerable<int> NeighborIds(LaneSection sec)
    {
        int?[] ids = [sec.LeftGluedLaneSectionId, sec.RightGluedLaneSectionId, sec.OppositeDirectionGluedLaneSectionId, sec.ContinuesFrom, sec.ContinuesTo];
        foreach (int? id in ids)
            if (id.HasValue) yield return id.Value;
        if (sec.EndOnlyGluedLaneSectionIds is { } eo)
        {
            int?[] extra = [eo.BackLeft, eo.BackRight, eo.FrontLeft, eo.FrontRight, eo.BackOppositeDirection, eo.FrontOppositeDirection];
            foreach (int? id in extra)
                if (id.HasValue) yield return id.Value;
        }
    }

    private static object[] CollectDeps(WorldState world, LaneSection sec)
    {
        List<object> deps = [];
        foreach (int id in NeighborIds(sec))
        {
            if (!world.LaneSections.TryGetValue(id, out LaneSection n)) { deps.Add(null); continue; }
            deps.Add(n);
            foreach (int id2 in NeighborIds(n)) deps.Add(world.LaneSections.TryGetValue(id2, out LaneSection n2) ? n2 : null);
        }
        if (sec.EndOnlyGluedLaneSectionIds is { } eo)
        {
            int?[] hosts = [eo.BackLeft, eo.BackRight, eo.BackOppositeDirection, eo.FrontLeft, eo.FrontRight, eo.FrontOppositeDirection];
            HashSet<int> seen = [];
            foreach (int? hid in hosts)
            {
                if (!hid.HasValue || !world.LaneSections.TryGetValue(hid.Value, out LaneSection h)) continue;
                foreach (LaneSection hs in CollectHostChain(world, h))
                {
                    if (!seen.Add(hs.Id)) continue;
                    deps.Add(hs);
                    foreach (int fid in hs.ForkLaneSectionIds) deps.Add(world.LaneSections.TryGetValue(fid, out LaneSection fs) ? fs : null);
                    foreach (int mid in hs.MergeLaneSectionIds) deps.Add(world.LaneSections.TryGetValue(mid, out LaneSection ms) ? ms : null);
                }
            }
        }
        return [.. deps];
    }

    private static bool DepsMatch(WorldState world, LaneSection sec, object[] deps)
    {
        object[] now = CollectDeps(world, sec);
        if (now.Length != deps.Length) return false;
        for (int i = 0; i < now.Length; i++)
            if (!ReferenceEquals(now[i], deps[i])) return false;
        return true;
    }

    private static Cached Compile(RoadRenderOutput output, object source)
    {
        Cached cached = new() { Source = source };
        foreach (RenderPolygon p in output.Polygons)
        {
            if (!DrawOrder.Contains(p.Layer) || p.Vertices.Count < 3) continue;
            Vector2[] points = [.. p.Vertices.Select(v => new Vector2((float)v.X, (float)v.Y))];
            if (Geometry2D.TriangulatePolygon(points).Length == 0)
            {
                if (LogDropped) GD.Print($"Road polygon dropped: {p.Layer}, {p.Vertices.Count} vertices");
                continue;
            }
            Compiled compiled = new() { Layer = p.Layer, Level = p.ElevationLevel, Points = points, Color = ToColor(p.Color, p.Alpha) };
            if (p.IsArrow) cached.Arrows.Add(compiled);
            else cached.Polygons.Add(compiled);
        }
        foreach (RenderCircle c in output.Circles)
            cached.Circles.Add(new CompiledCircle { Level = c.ElevationLevel, Center = new Vector2((float)c.Center.X, (float)c.Center.Y), Radius = (float)c.Radius, Color = ToColor(c.Color, c.Alpha) });
        return cached;
    }

    public static RoadRenderOutput BuildLaneSectionRenderData(WorldState world, int laneSectionId, bool darkMode = false, bool showDirectionArrows = true, bool smoothAttachments = true)
    {
        var output = new RoadRenderOutput();
        if (!world.LaneSections.TryGetValue(laneSectionId, out var sec) || sec.Points.Count < 2) return output;

        var palette = ThemePalette.Get(darkMode);
        double tarmacW = LaneWidth - AsphaltAndSidewalkDrawInsetPixels;
        double sidewalkW = LaneWidth + 2.0 * SidewalkWidth - AsphaltAndSidewalkDrawInsetPixels;

        bool taperStartLeft = false, taperStartRight = false, taperEndLeft = false, taperEndRight = false;
        bool startOpposite = false, endOpposite = false;
        if (smoothAttachments) GetEndTaperSides(world, sec, out taperStartLeft, out taperStartRight, out taperEndLeft, out taperEndRight, out startOpposite, out endOpposite);

        bool hasTaperStart = taperStartLeft || taperStartRight;
        bool hasTaperEnd = taperEndLeft || taperEndRight;
        bool bridgedStart = false;
        bool bridgedEnd = false;

        var pathPts = new List<LanePoint>(sec.Points);
        int laneCount = pathPts.Count;
        var renderPts = new List<LanePoint>(pathPts);
        int leadStartCount = 0, leadEndCount = 0;
        LaneSection startHost = null, endHost = null;
        var hostChains = new List<(List<LaneSection> secs, string side, bool opposite)>();
        if (sec.EndOnlyGluedLaneSectionIds.HasValue)
        {
            var eoIds = sec.EndOnlyGluedLaneSectionIds.Value;
            int? startHostId = eoIds.BackLeft ?? eoIds.BackRight ?? eoIds.BackOppositeDirection;
            int? endHostId = eoIds.FrontLeft ?? eoIds.FrontRight ?? eoIds.FrontOppositeDirection;
            if (startHostId.HasValue) world.LaneSections.TryGetValue(startHostId.Value, out startHost);
            if (endHostId.HasValue) world.LaneSections.TryGetValue(endHostId.Value, out endHost);

            void Collect(int? hostId, bool atStart, bool opposite)
            {
                if (!hostId.HasValue || !world.LaneSections.TryGetValue(hostId.Value, out LaneSection h)) return;
                var (_, _, sd) = FindAdjacentStretch(sec, h, atStart);
                hostChains.Add((CollectHostChain(world, h), sd, opposite));
            }
            Collect(eoIds.BackLeft, true, false);
            Collect(eoIds.BackRight, true, false);
            Collect(eoIds.BackOppositeDirection, true, true);
            Collect(eoIds.FrontLeft, false, false);
            Collect(eoIds.FrontRight, false, false);
            Collect(eoIds.FrontOppositeDirection, false, true);
        }

        if (hasTaperStart)
        {
            List<LanePoint> lead = [];
            if (startHost != null)
            {
                if (TryFindNearbyRampOnHost(world, sec, startHost, true, startOpposite, 2.0 * RoundingLeadLength, out double nearbyDist, out bool isWeave))
                {
                    if (isWeave)
                    {
                        bridgedStart = true;
                        taperStartLeft = false;
                        taperStartRight = false;
                        hasTaperStart = false;
                        if (nearbyDist > 1.0)
                            lead = BuildHostLead(world, sec, startHost, true, nearbyDist * 0.5 + 0.5, RoundingLeadStep, allowShorter: true);
                    }
                    else if (nearbyDist < RoundingLeadLength)
                    {
                        taperStartLeft = false;
                        taperStartRight = false;
                        hasTaperStart = false;
                    }
                    else
                    {
                        lead = BuildHostLead(world, sec, startHost, true, RoundingLeadLength, RoundingLeadStep);
                    }
                }
                else
                {
                    lead = BuildHostLead(world, sec, startHost, true, RoundingLeadLength, RoundingLeadStep);
                }
            }

            if (lead.Count > 0)
            {
                renderPts.InsertRange(0, lead);
                leadStartCount = lead.Count;
            }
            else if (hasTaperStart)
            {
                taperStartLeft = false;
                taperStartRight = false;
                hasTaperStart = false;
            }
        }
        if (hasTaperEnd)
        {
            List<LanePoint> lead = [];
            if (endHost != null)
            {
                if (TryFindNearbyRampOnHost(world, sec, endHost, false, endOpposite, 2.0 * RoundingLeadLength, out double nearbyDist, out bool isWeave))
                {
                    if (isWeave)
                    {
                        bridgedEnd = true;
                        taperEndLeft = false;
                        taperEndRight = false;
                        hasTaperEnd = false;
                        if (nearbyDist > 1.0)
                            lead = BuildHostLead(world, sec, endHost, false, nearbyDist * 0.5 + 0.5, RoundingLeadStep, allowShorter: true);
                    }
                    else if (nearbyDist < RoundingLeadLength)
                    {
                        taperEndLeft = false;
                        taperEndRight = false;
                        hasTaperEnd = false;
                    }
                    else
                    {
                        lead = BuildHostLead(world, sec, endHost, false, RoundingLeadLength, RoundingLeadStep);
                    }
                }
                else
                {
                    lead = BuildHostLead(world, sec, endHost, false, RoundingLeadLength, RoundingLeadStep);
                }
            }

            if (lead.Count > 0)
            {
                renderPts.AddRange(lead);
                leadEndCount = lead.Count;
            }
            else if (hasTaperEnd)
            {
                taperEndLeft = false;
                taperEndRight = false;
                hasTaperEnd = false;
            }
        }

        bool extendStart = !hasTaperStart && !bridgedStart && !sec.ContinuesFrom.HasValue && !sec.JunctionIdAtStart.HasValue && !sec.IntersectionIdAtStart.HasValue;
        bool extendEnd = !hasTaperEnd && !bridgedEnd && !sec.ContinuesTo.HasValue && !sec.JunctionIdAtEnd.HasValue && !sec.IntersectionIdAtEnd.HasValue;

        var swPts = renderPts;
        if (extendStart) swPts = ExtendSidewalkPoints(swPts, true);
        if (extendEnd) swPts = ExtendSidewalkPoints(swPts, false);

        var cumDist = new double[renderPts.Count];
        for (int i = 1; i < renderPts.Count; i++)
        {
            double dx = renderPts[i].X - renderPts[i - 1].X, dy = renderPts[i].Y - renderPts[i - 1].Y;
            cumDist[i] = cumDist[i - 1] + Math.Sqrt(dx * dx + dy * dy);
        }
        double totalLen = cumDist[^1];
        double startTaperLen = hasTaperStart && leadStartCount > 0 ? cumDist[leadStartCount] : 0.0;
        double endTaperLen = hasTaperEnd && leadEndCount > 0 ? totalLen - cumDist[leadStartCount + laneCount - 1] : 0.0;

        double tmHalf = tarmacW / 2.0;
        double swHalf = sidewalkW / 2.0;
        double tipBridge = LaneWidth - tmHalf + 0.8;
        double tmFlushOuter = -(LaneWidth - tmHalf);
        double swFlushOuter = -(LaneWidth - swHalf);

        var (tmRight, tmLeft) = BuildTaperedHalfWidths(renderPts, tmHalf, tmFlushOuter, taperStartLeft, taperStartRight, taperEndLeft, taperEndRight, RoundingLeadLength, startTaperLen, endTaperLen);
        var (swRight, swLeft) = BuildTaperedHalfWidths(swPts, swHalf, swFlushOuter, taperStartLeft, taperStartRight, taperEndLeft, taperEndRight, RoundingLeadLength, startTaperLen, endTaperLen);

        double gluedReach = LaneWidth * 0.5 + (smoothAttachments ? 0.25 : 0.0);
        bool gluedOnLeft = sec.LeftGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Right && sec.OppositeDirectionGluedLaneSectionId.HasValue);
        bool gluedOnRight = sec.RightGluedLaneSectionId.HasValue || (world.DrivingSide == DrivingSide.Left && sec.OppositeDirectionGluedLaneSectionId.HasValue);

        if (!smoothAttachments)
        {
            if (gluedOnLeft) for (int i = 0; i < tmLeft.Length; i++) tmLeft[i] = Math.Max(tmLeft[i], gluedReach);
            if (gluedOnRight) for (int i = 0; i < tmRight.Length; i++) tmRight[i] = Math.Max(tmRight[i], gluedReach);
        }
        else
        {
            for (int i = 0; i < renderPts.Count; i++)
            {
                bool inLane = i >= leadStartCount && i < leadStartCount + laneCount;
                double dStart = cumDist[i];
                double dEnd = totalLen - cumDist[i];

                if (inLane)
                {
                    if (gluedOnLeft) tmLeft[i] = Math.Max(tmLeft[i], gluedReach);
                    if (gluedOnRight) tmRight[i] = Math.Max(tmRight[i], gluedReach);
                }

                if (taperStartRight && startTaperLen > 1e-3 && dStart < startTaperLen)
                {
                    double t = dStart / startTaperLen;
                    double endW = gluedOnLeft ? gluedReach : tmHalf;
                    tmLeft[i] = Math.Max(tmLeft[i], tipBridge + (endW - tipBridge) * (t * t * (3.0 - 2.0 * t)));
                }
                if (taperEndRight && endTaperLen > 1e-3 && dEnd < endTaperLen)
                {
                    double t = dEnd / endTaperLen;
                    double endW = gluedOnLeft ? gluedReach : tmHalf;
                    tmLeft[i] = Math.Max(tmLeft[i], tipBridge + (endW - tipBridge) * (t * t * (3.0 - 2.0 * t)));
                }
                if (taperStartLeft && startTaperLen > 1e-3 && dStart < startTaperLen)
                {
                    double t = dStart / startTaperLen;
                    double endW = gluedOnRight ? gluedReach : tmHalf;
                    tmRight[i] = Math.Max(tmRight[i], tipBridge + (endW - tipBridge) * (t * t * (3.0 - 2.0 * t)));
                }
                if (taperEndLeft && endTaperLen > 1e-3 && dEnd < endTaperLen)
                {
                    double t = dEnd / endTaperLen;
                    double endW = gluedOnRight ? gluedReach : tmHalf;
                    tmRight[i] = Math.Max(tmRight[i], tipBridge + (endW - tipBridge) * (t * t * (3.0 - 2.0 * t)));
                }
            }
        }

        var adjMasks = new Dictionary<(string side, bool opposite), bool[]>();
        foreach (var chain in hostChains)
        {
            var key = (chain.side, chain.opposite);
            if (!adjMasks.TryGetValue(key, out bool[] mask))
                adjMasks[key] = mask = new bool[renderPts.Count];

            for (int i = 0; i < renderPts.Count; i++)
            {
                if (!TryNearestHostPointInChain(chain.secs, renderPts[i], chain.side, out double best, out bool pastOpenEnd)) continue;
                if (pastOpenEnd || Math.Abs(best - LaneWidth) > 3.0) continue;

                if (best <= LaneWidth + 2.0) mask[i] = true;

                double bridgeTarget = LaneWidth - tmHalf + 0.3;
                double bridgeW;
                if (best <= LaneWidth + 0.3)
                {
                    bridgeW = bridgeTarget;
                }
                else
                {
                    double u = Math.Clamp((LaneWidth + 2.6 - best) / 2.3, 0.0, 1.0);
                    double s = u * u * (3.0 - 2.0 * u);
                    bridgeW = tmHalf + (bridgeTarget - tmHalf) * s;
                }

                if (chain.side == "left") tmLeft[i] = Math.Max(tmLeft[i], bridgeW);
                else tmRight[i] = Math.Max(tmRight[i], bridgeW);
            }
        }

        for (int i = 0; i < renderPts.Count; i++)
        {
            if (tmLeft[i] + tmRight[i] < 0.5)
            {
                if (tmRight[i] < tmLeft[i]) tmRight[i] = 0.5 - tmLeft[i];
                else tmLeft[i] = 0.5 - tmRight[i];
            }
        }
        for (int i = 0; i < swPts.Count; i++)
        {
            if (swLeft[i] + swRight[i] < 0.5)
            {
                if (swRight[i] < swLeft[i]) swRight[i] = 0.5 - swLeft[i];
                else swLeft[i] = 0.5 - swRight[i];
            }
        }

        double ribbonTol = (hasTaperStart || hasTaperEnd || sec.EndOnlyGluedLaneSectionIds.HasValue) ? 0.08 : DefaultDouglasPeuckerTolerance;

        foreach (var (pts, lvl, startIdx) in SplitLanePointsByElevationWithOffsets(renderPts))
        {
            output.Polygons.Add(new RenderPolygon
            {
                Layer = RoadRenderLayerKind.Tarmac,
                ElevationLevel = lvl,
                Vertices = GenerateVariableRibbonPolygon(pts, tmRight, tmLeft, startIdx, ribbonTol),
                Color = palette.AsphaltColor
            });
        }

        foreach (var (pts, lvl, startIdx) in SplitLanePointsByElevationWithOffsets(swPts))
        {
            bool elevated = lvl > 0;
            output.Polygons.Add(new RenderPolygon
            {
                Layer = RoadRenderLayerKind.Sidewalk,
                ElevationLevel = lvl,
                Vertices = GenerateVariableRibbonPolygon(pts, swRight, swLeft, startIdx, ribbonTol),
                Color = elevated ? palette.ElevatedSidewalkColor : palette.SidewalkColor
            });
            if (elevated)
            {
                double maxElev = pts.Take(Math.Max(1, pts.Count - 1)).Max(p => p.Elevation);
                if (maxElev > 0)
                {
                    output.Polygons.Add(new RenderPolygon
                    {
                        Layer = RoadRenderLayerKind.Shadow,
                        ElevationLevel = lvl,
                        Vertices = GenerateElevatedLaneShadowPolygon(pts, sidewalkW),
                        Color = 0x000000,
                        Alpha = 0.15
                    });
                }
            }
        }

        void AddDashes(List<LanePoint> line, string side)
        {
            foreach (var dash in GenerateDashedLinePoints(line, 0, line.Count - 1, side, 6.0, 12.0))
            {
                if (dash.Count < 2) continue;
                LanePoint d0 = dash[0], d1 = dash[^1];
                double ddx = d1.X - d0.X, ddy = d1.Y - d0.Y;
                double dl = Math.Sqrt(ddx * ddx + ddy * ddy);
                if (dl < 0.5 || dl > 20.0) continue;
                double nx = -ddy / dl * LaneDividerLineWidth * 0.5, ny = ddx / dl * LaneDividerLineWidth * 0.5;
                output.Polygons.Add(new RenderPolygon
                {
                    Layer = RoadRenderLayerKind.Markings,
                    ElevationLevel = GetLaneLevelIndexFromElevation(Math.Max(d0.Elevation, d1.Elevation)),
                    Vertices = [new Vec2(d0.X + nx, d0.Y + ny), new Vec2(d1.X + nx, d1.Y + ny), new Vec2(d1.X - nx, d1.Y - ny), new Vec2(d0.X - nx, d0.Y - ny)],
                    Color = palette.WhiteLineColor
                });
            }
        }

        void AddSolid(List<LanePoint> line, string side)
        {
            foreach (var (seg, lvl, _) in SplitLanePointsByElevationWithOffsets(line))
            {
                output.Polygons.Add(new RenderPolygon
                {
                    Layer = RoadRenderLayerKind.Markings,
                    ElevationLevel = lvl,
                    Vertices = GenerateSolidDividerPolygon(seg, 0, seg.Count - 1, side, LaneDividerLineWidth),
                    Color = palette.YellowLineColor
                });
            }
        }

        if (sec.LeftGluedLaneSectionId.HasValue) AddDashes(sec.Points, "left");
        foreach (var ((side, opposite), mask) in adjMasks)
        {
            bool already = opposite
                ? sec.OppositeDirectionGluedLaneSectionId.HasValue
                : (side == "left" ? sec.LeftGluedLaneSectionId.HasValue : sec.RightGluedLaneSectionId.HasValue);
            if (already) continue;

            int runStart = -1;
            for (int i = 0; i <= renderPts.Count; i++)
            {
                bool on = i < renderPts.Count && mask[i] && (tmLeft[i] + tmRight[i] >= 8.0);
                if (on && runStart < 0) runStart = i;
                else if (!on && runStart >= 0)
                {
                    if (i - runStart >= 3)
                    {
                        var line = renderPts.GetRange(runStart, i - runStart);
                        if (opposite) AddSolid(line, side);
                        else AddDashes(line, side);
                    }
                    runStart = -1;
                }
            }
        }

        if (sec.OppositeDirectionGluedLaneSectionId.HasValue && sec.Id < sec.OppositeDirectionGluedLaneSectionId.Value) AddSolid(sec.Points, world.DrivingSide == DrivingSide.Right ? "left" : "right");

        if (showDirectionArrows)
        {
            double startMargin = 18.0;
            double endMargin = 18.0;
            AddLaneDirectionArrows(output, sec, palette.WhiteLineColor, 55.0, startMargin, endMargin);
        }

        return output;
    }

    private void Rebuild()
    {
        built = Network;
        builtVersion = Network.Version;
        LogDropped = ShowDebug;
        if (builtDark != DarkMode || builtSmooth != SmoothAttachments)
        {
            lanes.Clear();
            builtDark = DarkMode;
            builtSmooth = SmoothAttachments;
        }
        builtArrows = ShowDirectionArrows;
        WorldState world = Network.World;

        foreach (int stale in lanes.Keys.Where(id => !world.LaneSections.ContainsKey(id)).ToList()) lanes.Remove(stale);
        foreach (KeyValuePair<int, LaneSection> pair in world.LaneSections)
        {
            if (lanes.TryGetValue(pair.Key, out Cached current) && ReferenceEquals(current.Source, pair.Value) && DepsMatch(world, pair.Value, current.Deps)) continue;
            RoadRenderOutput output;
            try
            {
                output = BuildLaneSectionRenderData(world, pair.Key, DarkMode, true, SmoothAttachments);
            }
            catch (Exception)
            {
                output = new RoadRenderOutput();
            }
            Cached compiled = Compile(output, pair.Value);
            compiled.Deps = CollectDeps(world, pair.Value);
            lanes[pair.Key] = compiled;
        }

        others.Clear();
        foreach (Junction j in world.Junctions.Values)
        {
            try
            {
                others.Add(Compile(BuildJunctionRenderData(world, j, DarkMode), j));
            }
            catch (Exception) { }
        }
        foreach (Intersection i in world.Intersections.Values)
        {
            try
            {
                others.Add(Compile(BuildIntersectionRenderData(world, i, DarkMode), i));
            }
            catch (Exception) { }
        }

        groups.Clear();
        circles.Clear();
        foreach (Cached c in lanes.Values.Concat(others))
        {
            foreach (Compiled p in ShowDirectionArrows ? c.Polygons.Concat(c.Arrows) : c.Polygons)
            {
                int key = GroupKey(Math.Clamp(p.Level, 0, LaneLevelCount - 1), p.Layer);
                if (!groups.TryGetValue(key, out List<Compiled> list))
                {
                    list = [];
                    groups[key] = list;
                }
                list.Add(p);
            }
            foreach (CompiledCircle k in c.Circles)
            {
                int level = Math.Clamp(k.Level, 0, LaneLevelCount - 1);
                if (!circles.TryGetValue(level, out List<CompiledCircle> list))
                {
                    list = [];
                    circles[level] = list;
                }
                list.Add(k);
            }
        }
    }

    public override void _Draw()
    {
        if (Network == null) return;
        if (Network != built || Network.Version != builtVersion || builtDark != DarkMode || builtArrows != ShowDirectionArrows || builtSmooth != SmoothAttachments) Rebuild();

        for (int level = 0; level < LaneLevelCount; level++)
        {
            foreach (RoadRenderLayerKind layer in DrawOrder)
            {
                if (!groups.TryGetValue(GroupKey(level, layer), out List<Compiled> list)) continue;
                foreach (Compiled p in list) DrawColoredPolygon(p.Points, p.Color);
            }
            if (circles.TryGetValue(level, out List<CompiledCircle> dots))
                foreach (CompiledCircle c in dots) DrawCircle(c.Center, c.Radius, c.Color);
        }

        if (!ShowDebug) return;
        foreach (LaneSection s in Network.World.LaneSections.Values)
            for (int i = 0; i < s.Points.Count; i += 4) DrawCircle(new Vector2((float)s.Points[i].X, (float)s.Points[i].Y), 1.5f, Colors.Black);
    }

    public const double TrafficLightCircleOffset = 8.0;
    public const double HighLevelMapLaneWidth = 40.0;
    public const double HighLevelMapSidewalkWidth = 6.0;
    public const double LaneDividerLineWidth = 2.0;
    public const double AsphaltAndSidewalkDrawInsetPixels = 2.0;
    public const double RoundingLeadLength = 56.0;
    public const double RoundingLeadStep = 4.0;
    public const double GiveWayLinePathWidth = 2.0;
    public const double HighLevelMapZoomThreshold = 0.15;

    private static double PointToSegmentDistSq(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double lenSq = dx * dx + dy * dy;
        double t = lenSq > 0 ? Math.Max(0.0, Math.Min(1.0, ((px - x1) * dx + (py - y1) * dy) / lenSq)) : 0.0;
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return (px - cx) * (px - cx) + (py - cy) * (py - cy);
    }

    private static List<int> SimplifyRibbonIndices(double[] edges, int count, double tolerance)
    {
        var keep = new bool[count];
        keep[0] = true;
        keep[count - 1] = true;
        double tolSq = tolerance * tolerance;
        var stack = new Stack<(int start, int end)>();
        stack.Push((0, count - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end - start < 2) continue;
            int s4 = start * 4, e4 = end * 4;
            double maxD = -1;
            int maxIdx = -1;
            for (int i = start + 1; i < end; i++)
            {
                int i4 = i * 4;
                double dL = PointToSegmentDistSq(edges[i4], edges[i4 + 1], edges[s4], edges[s4 + 1], edges[e4], edges[e4 + 1]);
                double dR = PointToSegmentDistSq(edges[i4 + 2], edges[i4 + 3], edges[s4 + 2], edges[s4 + 3], edges[e4 + 2], edges[e4 + 3]);
                double d = Math.Max(dL, dR);
                if (d > maxD) { maxD = d; maxIdx = i; }
            }
            if (maxD > tolSq && maxIdx >= 0)
            {
                keep[maxIdx] = true;
                stack.Push((start, maxIdx));
                stack.Push((maxIdx, end));
            }
        }

        var indices = new List<int>();
        for (int i = 0; i < count; i++) if (keep[i]) indices.Add(i);
        return indices;
    }

    public static List<Vec2> GenerateAsymmetricLaneRibbonPolygon(List<LanePoint> points, double leftHalfWidth, double rightHalfWidth, double simplifyTolerance = DefaultDouglasPeuckerTolerance)
    {
        if (points.Count < 2) return [];

        var edges = new double[points.Count * 4];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            double rx = Math.Sin(p.Angle) * rightHalfWidth, ry = -Math.Cos(p.Angle) * rightHalfWidth;
            double lx = Math.Sin(p.Angle) * leftHalfWidth, ly = -Math.Cos(p.Angle) * leftHalfWidth;
            int i4 = i * 4;
            edges[i4] = p.X - rx;
            edges[i4 + 1] = p.Y - ry;
            edges[i4 + 2] = p.X + lx;
            edges[i4 + 3] = p.Y + ly;
        }

        var kept = SimplifyRibbonIndices(edges, points.Count, simplifyTolerance);
        var poly = new List<Vec2>(kept.Count * 2);

        void PushUnique(double x, double y)
        {
            if (poly.Count > 0 && poly[^1].X == x && poly[^1].Y == y) return;
            poly.Add(new Vec2(x, y));
        }

        for (int i = 0; i < kept.Count; i++)
        {
            int k4 = kept[i] * 4;
            PushUnique(edges[k4], edges[k4 + 1]);
        }
        for (int i = kept.Count - 1; i >= 0; i--)
        {
            int k4 = kept[i] * 4;
            PushUnique(edges[k4 + 2], edges[k4 + 3]);
        }
        return poly;
    }

    public static List<Vec2> GenerateLanePathPolygon(List<LanePoint> points, double fullWidth = LaneWidth, double simplifyTolerance = DefaultDouglasPeuckerTolerance)
    {
        double half = fullWidth / 2.0;
        return GenerateAsymmetricLaneRibbonPolygon(points, half, half, simplifyTolerance);
    }

    public static int GetLaneLevelIndexFromElevation(double elevation)
    {
        if (elevation == 0.0) return 0;
        if (elevation <= 0.5) return 1;
        if (elevation <= 1.0) return 2;
        if (elevation <= 1.5) return 3;
        if (elevation <= 2.0) return 4;
        if (elevation <= 2.5) return 5;
        return 6;
    }

    public static List<(List<LanePoint> points, int level)> SplitLanePointsByElevation(List<LanePoint> points) => [.. SplitLanePointsByElevationWithOffsets(points).Select(x => (x.points, x.level))];

    public static List<Vec2> GenerateElevatedLaneShadowPolygon(List<LanePoint> points, double width)
    {
        if (points.Count < 2) return [];
        double half = width / 2.0;
        var left = new List<Vec2>(points.Count);
        var right = new List<Vec2>(points.Count);

        foreach (var p in points)
        {
            double shadowOff = ElevationShadowDistance * p.Elevation;
            double sx = Math.Sin(p.Angle) * half;
            double cy = -Math.Cos(p.Angle) * half;
            left.Add(new Vec2(p.X - sx + shadowOff, p.Y - cy + shadowOff));
            right.Add(new Vec2(p.X + sx + shadowOff, p.Y + cy + shadowOff));
        }

        var poly = new List<Vec2>(points.Count * 2);
        poly.AddRange(left);
        for (int i = right.Count - 1; i >= 0; i--) poly.Add(right[i]);
        return poly;
    }

    private static List<LanePoint> ExtendSidewalkPoints(List<LanePoint> points, bool atStart)
    {
        if (points.Count == 0) return points;
        var list = new List<LanePoint>(points);
        if (atStart)
        {
            var p = points[0];
            list.Insert(0, new LanePoint
            {
                X = p.X - Math.Cos(p.Angle) * SidewalkWidth,
                Y = p.Y - Math.Sin(p.Angle) * SidewalkWidth,
                Angle = p.Angle,
                Elevation = p.Elevation,
                Curvature = p.Curvature
            });
        }
        else
        {
            var p = points[^1];
            list.Add(new LanePoint
            {
                X = p.X + Math.Cos(p.Angle) * SidewalkWidth,
                Y = p.Y + Math.Sin(p.Angle) * SidewalkWidth,
                Angle = p.Angle,
                Elevation = p.Elevation,
                Curvature = p.Curvature
            });
        }
        return list;
    }

    private static double NearestHostDistance(LaneSection host, LanePoint q, out LanePoint nearest, out int index)
    {
        nearest = host.Points[0];
        index = 0;
        double bestSq = double.PositiveInfinity;
        for (int i = 0; i < host.Points.Count; i++)
        {
            LanePoint hp = host.Points[i];
            double dx = hp.X - q.X, dy = hp.Y - q.Y;
            double sq = dx * dx + dy * dy;
            if (sq < bestSq) { bestSq = sq; nearest = hp; index = i; }
        }
        return Math.Sqrt(bestSq);
    }

    private static List<LaneSection> CollectHostChain(WorldState world, LaneSection host)
    {
        var list = new List<LaneSection> { host };
        var seen = new HashSet<int> { host.Id };
        foreach (bool forward in new[] { true, false })
        {
            LaneSection cur = host;
            for (int i = 0; i < 64; i++)
            {
                int? next = forward ? cur.ContinuesTo : cur.ContinuesFrom;
                if (!next.HasValue || !seen.Add(next.Value) || !world.LaneSections.TryGetValue(next.Value, out LaneSection n)) break;
                list.Add(n);
                cur = n;
            }
        }
        return list;
    }

    private static (int start, int count, string side) FindAdjacentStretch(LaneSection sec, LaneSection host, bool atStart)
    {
        var pts = sec.Points;
        if (pts.Count < 2 || host.Points.Count < 2) return (0, 0, "left");
        int i0 = atStart ? 0 : pts.Count - 1;
        int stepDir = atStart ? 1 : -1;
        NearestHostDistance(host, pts[i0], out LanePoint best, out _);
        double rightOff = (best.X - pts[i0].X) * -Math.Sin(pts[i0].Angle) + (best.Y - pts[i0].Y) * Math.Cos(pts[i0].Angle);
        string side = rightOff < 0 ? "left" : "right";
        if (pts.Count < 4) return (0, 0, side);
        int count = 0;
        for (int idx = i0; idx >= 0 && idx < pts.Count; idx += stepDir)
        {
            if (Math.Abs(NearestHostDistance(host, pts[idx], out _, out _) - LaneWidth) > 3.0) break;
            count++;
        }
        return (atStart ? 0 : pts.Count - count, count, side);
    }

    private static bool TryNearestHostPointInChain(List<LaneSection> chain, LanePoint q, string expectedSide, out double dist, out bool pastOpenEnd)
    {
        dist = double.PositiveInfinity;
        pastOpenEnd = false;
        LaneSection bestSec = null;
        LanePoint bestPt = default;
        int bestIdx = -1;
        double bestSq = double.PositiveInfinity;

        foreach (LaneSection hs in chain)
        {
            if (hs.Points.Count < 2) continue;
            for (int i = 0; i < hs.Points.Count; i++)
            {
                LanePoint hp = hs.Points[i];
                double dx = hp.X - q.X, dy = hp.Y - q.Y;
                double sq = dx * dx + dy * dy;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    bestSec = hs;
                    bestPt = hp;
                    bestIdx = i;
                }
            }
        }

        if (bestSec == null) return false;
        dist = Math.Sqrt(bestSq);
        if (Math.Abs(Math.Cos(q.Angle - bestPt.Angle)) < 0.5) return false;

        double rightOff = (bestPt.X - q.X) * -Math.Sin(q.Angle) + (bestPt.Y - q.Y) * Math.Cos(q.Angle);
        if ((expectedSide == "left" && rightOff > 1.0) || (expectedSide == "right" && rightOff < -1.0)) return false;

        double along = (q.X - bestPt.X) * Math.Cos(bestPt.Angle) + (q.Y - bestPt.Y) * Math.Sin(bestPt.Angle);
        bool openStart = bestIdx == 0 && !bestSec.ContinuesFrom.HasValue;
        bool openEnd = bestIdx == bestSec.Points.Count - 1 && !bestSec.ContinuesTo.HasValue;
        pastOpenEnd = (openStart && along < -0.5) || (openEnd && along > 0.5);
        return true;
    }

    private static bool TryFindNearbyRampOnHost(WorldState world, LaneSection sec, LaneSection host, bool atStart, bool secOpposite, double maxDist, out double bestDist, out bool isWeavePair)
    {
        double foundDist = double.PositiveInfinity;
        bool foundWeavePair = false;
        if (host == null || host.Points.Count < 2 || sec.Points.Count < 2)
        {
            bestDist = foundDist;
            isWeavePair = foundWeavePair;
            return false;
        }

        LanePoint p = atStart ? sec.Points[0] : sec.Points[^1];
        double outH = atStart ? p.Angle + Math.PI : p.Angle;

        LaneSection curSec = host;
        LanePoint hm = default;
        int m = -1;
        double minD = double.PositiveInfinity;

        void ConsiderSection(LaneSection cand)
        {
            if (cand == null || cand.Points.Count < 2) return;
            double d = NearestHostDistance(cand, p, out LanePoint pt, out int idx);
            if (d < minD)
            {
                minD = d;
                curSec = cand;
                hm = pt;
                m = idx;
            }
        }

        ConsiderSection(host);
        if (host.ContinuesFrom.HasValue && world.LaneSections.TryGetValue(host.ContinuesFrom.Value, out var prevHost)) ConsiderSection(prevHost);
        if (host.ContinuesTo.HasValue && world.LaneSections.TryGetValue(host.ContinuesTo.Value, out var nextHost)) ConsiderSection(nextHost);
        if (m < 0)
        {
            bestDist = 0;
            isWeavePair = false;
            return false;
        }

        int dirH = Math.Cos(hm.Angle - outH) >= 0.0 ? 1 : -1;
        double off = (p.X - hm.X) * -Math.Sin(hm.Angle) + (p.Y - hm.Y) * Math.Cos(hm.Angle);
        int secDirRelToHost = Math.Cos(p.Angle - hm.Angle) >= 0.0 ? 1 : -1;

        var walkPts = new List<(LanePoint q, double dist)>();
        var walkedSecs = new List<LaneSection>();
        var visited = new HashSet<int>();
        double walkDist = 0.0;
        int k = m;

        while (walkDist < maxDist + 20.0)
        {
            if (k < 0)
            {
                if (!curSec.ContinuesFrom.HasValue ||
                    !world.LaneSections.TryGetValue(curSec.ContinuesFrom.Value, out var prev) ||
                    prev.Points.Count < 2 ||
                    visited.Contains(prev.Id))
                    break;
                curSec = prev;
                k = curSec.Points.Count - 1;
            }
            else if (k >= curSec.Points.Count)
            {
                if (!curSec.ContinuesTo.HasValue ||
                    !world.LaneSections.TryGetValue(curSec.ContinuesTo.Value, out var next) ||
                    next.Points.Count < 2 ||
                    visited.Contains(next.Id))
                    break;
                curSec = next;
                k = 0;
            }

            if (visited.Add(curSec.Id)) walkedSecs.Add(curSec);
            LanePoint q = curSec.Points[k];
            k += dirH;

            if (walkPts.Count > 0)
            {
                LanePoint prevQ = walkPts[^1].q;
                walkDist += Math.Sqrt((q.X - prevQ.X) * (q.X - prevQ.X) + (q.Y - prevQ.Y) * (q.Y - prevQ.Y));
            }
            walkPts.Add((q, walkDist));
        }

        if (walkPts.Count == 0)
        {
            bestDist = 0;
            isWeavePair = false;
            return false;
        }

        var seenOthers = new HashSet<int> { sec.Id };
        foreach (LaneSection hs in walkedSecs)
        {
            foreach (int otherId in hs.ForkLaneSectionIds.Concat(hs.MergeLaneSectionIds))
            {
                if (!seenOthers.Add(otherId) || !world.LaneSections.TryGetValue(otherId, out LaneSection other) || other.Points.Count < 2)
                    continue;
                if (!other.EndOnlyGluedLaneSectionIds.HasValue) continue;
                var eo = other.EndOnlyGluedLaneSectionIds.Value;

                void CheckEnd(bool otherAtStart, bool otherOpp)
                {
                    LanePoint otherPt = otherAtStart ? other.Points[0] : other.Points[^1];
                    int nearestIdx = 0;
                    double nearestSq = double.PositiveInfinity;
                    for (int j = 0; j < walkPts.Count; j++)
                    {
                        LanePoint wq = walkPts[j].q;
                        double dx = otherPt.X - wq.X, dy = otherPt.Y - wq.Y;
                        double sq = dx * dx + dy * dy;
                        if (sq < nearestSq) { nearestSq = sq; nearestIdx = j; }
                    }

                    LanePoint hostQ = walkPts[nearestIdx].q;
                    double otherOff = (otherPt.X - hostQ.X) * -Math.Sin(hostQ.Angle) + (otherPt.Y - hostQ.Y) * Math.Cos(hostQ.Angle);
                    if (otherOff * off <= 0.0) return;

                    double alongAtJ = (otherPt.X - hostQ.X) * Math.Cos(hostQ.Angle) + (otherPt.Y - hostQ.Y) * Math.Sin(hostQ.Angle);
                    double dAlong = walkPts[nearestIdx].dist + dirH * alongAtJ;
                    if (dAlong < -0.5 || dAlong >= maxDist) return;

                    int otherDirRelToHost = Math.Cos(otherPt.Angle - hostQ.Angle) >= 0.0 ? 1 : -1;
                    bool sameDirection = secDirRelToHost == otherDirRelToHost;
                    bool weave = (otherAtStart != atStart) && sameDirection && (otherOpp == secOpposite);

                    if (dAlong < foundDist)
                    {
                        foundDist = Math.Max(0.0, dAlong);
                        foundWeavePair = weave;
                    }
                }

                if (eo.BackLeft == hs.Id || eo.BackRight == hs.Id || eo.BackOppositeDirection == hs.Id)
                    CheckEnd(otherAtStart: true, otherOpp: eo.BackOppositeDirection == hs.Id);
                if (eo.FrontLeft == hs.Id || eo.FrontRight == hs.Id || eo.FrontOppositeDirection == hs.Id)
                    CheckEnd(otherAtStart: false, otherOpp: eo.FrontOppositeDirection == hs.Id);
            }
        }

        bestDist = foundDist;
        isWeavePair = foundWeavePair;
        return foundDist < maxDist;
    }

    private static List<LanePoint> BuildHostLead(WorldState world, LaneSection sec, LaneSection host, bool atStart, double length, double step, bool allowShorter = false)
    {
        if (host == null || host.Points.Count < 2 || sec.Points.Count < 2) return [];

        LanePoint p = atStart ? sec.Points[0] : sec.Points[^1];
        double outH = atStart ? p.Angle + Math.PI : p.Angle;

        LaneSection curSec = host;
        LanePoint hm = default;
        int m = -1;
        double bestDist = double.PositiveInfinity;

        void ConsiderSection(LaneSection cand)
        {
            if (cand == null || cand.Points.Count < 2) return;
            double d = NearestHostDistance(cand, p, out LanePoint pt, out int idx);
            if (d < bestDist)
            {
                bestDist = d;
                curSec = cand;
                hm = pt;
                m = idx;
            }
        }

        ConsiderSection(host);
        if (host.ContinuesFrom.HasValue && world.LaneSections.TryGetValue(host.ContinuesFrom.Value, out var prevHost))
            ConsiderSection(prevHost);
        if (host.ContinuesTo.HasValue && world.LaneSections.TryGetValue(host.ContinuesTo.Value, out var nextHost))
            ConsiderSection(nextHost);

        if (m < 0) return [];

        int dirH = Math.Cos(hm.Angle - outH) >= 0.0 ? 1 : -1;
        double off = (p.X - hm.X) * -Math.Sin(hm.Angle) + (p.Y - hm.Y) * Math.Cos(hm.Angle);
        double targetOff = Math.Abs(off) > LaneWidth * 0.5 ? Math.Sign(off) * LaneWidth : off;

        var raw = new List<(double x, double y, double h, double elev, double nx, double ny)>
        {
            (p.X, p.Y, outH, p.Elevation, -Math.Sin(hm.Angle), Math.Cos(hm.Angle))
        };
        double rawLen = 0.0;
        var visited = new HashSet<int> { curSec.Id };
        int k = m;

        while (rawLen < length + step)
        {
            if (k < 0)
            {
                if (!curSec.ContinuesFrom.HasValue ||
                    !world.LaneSections.TryGetValue(curSec.ContinuesFrom.Value, out var prev) ||
                    prev.Points.Count < 2 ||
                    !visited.Add(prev.Id))
                    break;
                curSec = prev;
                k = curSec.Points.Count - 1;
            }
            else if (k >= curSec.Points.Count)
            {
                if (!curSec.ContinuesTo.HasValue ||
                    !world.LaneSections.TryGetValue(curSec.ContinuesTo.Value, out var next) ||
                    next.Points.Count < 2 ||
                    !visited.Add(next.Id))
                    break;
                curSec = next;
                k = 0;
            }

            LanePoint q = curSec.Points[k];
            k += dirH;

            double nx = -Math.Sin(q.Angle), ny = Math.Cos(q.Angle);
            double x = q.X + nx * off;
            double y = q.Y + ny * off;
            if (raw.Count == 1)
            {
                double along = (x - p.X) * Math.Cos(outH) + (y - p.Y) * Math.Sin(outH);
                if (along <= 0.5) continue;
            }

            double h = q.Angle + (dirH > 0 ? 0.0 : Math.PI);
            var last = raw[^1];
            double segLen = Math.Sqrt((x - last.x) * (x - last.x) + (y - last.y) * (y - last.y));
            if (segLen < 1e-4) continue;
            rawLen += segLen;
            raw.Add((x, y, h, q.Elevation, nx, ny));
        }

        if (allowShorter)
        {
            if (raw.Count < 2 || rawLen < 0.5) return [];
        }
        else
        {
            if (raw.Count < 2 || rawLen + 1e-4 < length) return [];
        }

        double actualLength = allowShorter ? Math.Min(length, rawLen) : length;
        int n = Math.Max(1, (int)Math.Ceiling(actualLength / step));
        var list = new List<LanePoint>(n);
        int seg = 0;
        double segStart = 0.0;

        for (int i = 1; i <= n; i++)
        {
            double target = actualLength * i / n;
            while (seg + 1 < raw.Count)
            {
                double dx = raw[seg + 1].x - raw[seg].x, dy = raw[seg + 1].y - raw[seg].y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (segStart + len >= target) break;
                segStart += len;
                seg++;
            }

            double x, y, h, elev, nx, ny;
            if (seg + 1 < raw.Count)
            {
                double dx = raw[seg + 1].x - raw[seg].x, dy = raw[seg + 1].y - raw[seg].y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                double t = len > 1e-9 ? Math.Clamp((target - segStart) / len, 0.0, 1.0) : 0.0;
                x = raw[seg].x + dx * t;
                y = raw[seg].y + dy * t;
                h = raw[seg].h + NormalizeAngle(raw[seg + 1].h - raw[seg].h) * t;
                elev = raw[seg].elev + (raw[seg + 1].elev - raw[seg].elev) * t;
                nx = raw[seg].nx + (raw[seg + 1].nx - raw[seg].nx) * t;
                ny = raw[seg].ny + (raw[seg + 1].ny - raw[seg].ny) * t;
                double nLen = Math.Sqrt(nx * nx + ny * ny);
                if (nLen > 1e-9) { nx /= nLen; ny /= nLen; }
            }
            else
            {
                var tail = raw[^1];
                x = tail.x;
                y = tail.y;
                h = tail.h;
                elev = tail.elev;
                nx = tail.nx;
                ny = tail.ny;
            }

            if (Math.Abs(targetOff - off) > 1e-4)
            {
                double u = Math.Clamp(target / actualLength, 0.0, 1.0);
                double shift = (targetOff - off) * (u * u * (3.0 - 2.0 * u));
                x += nx * shift;
                y += ny * shift;
            }

            list.Add(new LanePoint { X = x, Y = y, Angle = atStart ? h + Math.PI : h, Elevation = elev, Curvature = 0 });
        }

        if (atStart) list.Reverse();
        return list;
    }

    private static List<List<LanePoint>> GenerateDashedLinePoints(List<LanePoint> pts, int startIdx, int endIdx, string side, double dashLength, double gapLength)
    {
        int hi = Math.Min(endIdx, pts.Count - 1);
        int lo = Math.Min(Math.Max(0, startIdx), hi);
        var result = new List<List<LanePoint>>();
        if (hi < lo || pts.Count < 2) return result;

        double totalLen = 0;
        for (int i = lo + 1; i <= hi; i++) totalLen += Math.Sqrt((pts[i].X - pts[i - 1].X) * (pts[i].X - pts[i - 1].X) + (pts[i].Y - pts[i - 1].Y) * (pts[i].Y - pts[i - 1].Y));
        if (totalLen < 1e-6) return result;

        double cycle = dashLength + gapLength;
        int numCycles = Math.Max(1, (int)Math.Round(totalLen / cycle));
        double scale = totalLen / numCycles;
        double scaledDash = dashLength / cycle * scale;
        double scaledGap = gapLength / cycle * scale;

        bool drawing = false;
        double accum = scaledGap / 2.0;
        double halfLane = LaneWidth / 2.0;
        double sideSign = side == "left" ? 1.0 : -1.0;
        var currentDash = new List<LanePoint>();

        for (int i = lo + 1; i <= hi; i++)
        {
            var p0 = pts[i - 1];
            var p1 = pts[i];
            double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
            double segLen = Math.Sqrt(dx * dx + dy * dy);
            if (segLen < 1e-9) continue;
            double need = drawing ? scaledDash : scaledGap;

            if (accum + segLen > need)
            {
                double rem = need - accum;
                double t = rem / segLen;
                double x = p0.X + dx * t, y = p0.Y + dy * t;
                double a = p0.Angle + NormalizeAngle(p1.Angle - p0.Angle) * t;
                currentDash.Add(new LanePoint { X = x + sideSign * Math.Sin(a) * halfLane, Y = y - sideSign * Math.Cos(a) * halfLane, Angle = a, Elevation = p0.Elevation + (p1.Elevation - p0.Elevation) * t });
                if (drawing) { result.Add(currentDash); currentDash = []; }
                drawing = !drawing;

                accum = segLen - rem;
                while (accum > (drawing ? scaledDash : scaledGap))
                {
                    accum -= (drawing ? scaledDash : scaledGap);
                    drawing = !drawing;
                    double t2 = (segLen - accum) / segLen;
                    double x2 = p0.X + dx * t2, y2 = p0.Y + dy * t2;
                    double a2 = p0.Angle + NormalizeAngle(p1.Angle - p0.Angle) * t2;
                    var boundaryPt = new LanePoint { X = x2 + sideSign * Math.Sin(a2) * halfLane, Y = y2 - sideSign * Math.Cos(a2) * halfLane, Angle = a2, Elevation = p0.Elevation + (p1.Elevation - p0.Elevation) * t2 };
                    if (drawing)
                    {
                        currentDash.Add(boundaryPt);
                    }
                    else
                    {
                        currentDash.Add(boundaryPt);
                        if (currentDash.Count > 0) { result.Add(currentDash); currentDash = []; }
                    }
                }
            }
            else
            {
                accum += segLen;
            }

            if (drawing)
            {
                currentDash.Add(new LanePoint
                {
                    X = p1.X + sideSign * Math.Sin(p1.Angle) * halfLane,
                    Y = p1.Y - sideSign * Math.Cos(p1.Angle) * halfLane,
                    Angle = p1.Angle,
                    Elevation = p1.Elevation
                });
            }
        }

        if (drawing && currentDash.Count > 0) result.Add(currentDash);
        return result;
    }

    private static List<Vec2> GenerateSolidDividerPolygon(List<LanePoint> pts, int startIdx, int endIdx, string side, double width)
    {
        int hi = Math.Min(endIdx, pts.Count - 1);
        int lo = Math.Min(Math.Max(0, startIdx), hi);
        if (hi < lo || pts.Count < 2) return [];

        double halfLane = LaneWidth / 2.0, halfLine = width / 2.0;
        double sideSign = side == "left" ? 1.0 : -1.0;
        var leftSide = new List<Vec2>(hi - lo + 1);
        var rightSide = new List<Vec2>(hi - lo + 1);

        for (int i = lo; i <= hi; i++)
        {
            var p = pts[i];
            double cx = p.X + sideSign * Math.Sin(p.Angle) * halfLane;
            double cy = p.Y - sideSign * Math.Cos(p.Angle) * halfLane;
            double lx = Math.Sin(p.Angle) * halfLine, ly = -Math.Cos(p.Angle) * halfLine;
            leftSide.Add(new Vec2(cx - lx, cy - ly));
            rightSide.Add(new Vec2(cx + lx, cy + ly));
        }

        var poly = new List<Vec2>(leftSide.Count * 2);
        poly.AddRange(leftSide);
        for (int i = rightSide.Count - 1; i >= 0; i--) poly.Add(rightSide[i]);
        return poly;
    }

    private static (double[] rightHalves, double[] leftHalves) BuildTaperedHalfWidths(List<LanePoint> points, double halfWidth, double collapsedOuterOffset, bool taperStartLeft, bool taperStartRight, bool taperEndLeft, bool taperEndRight, double maxTaperLength = 42.0, double startTaperLength = -1.0, double endTaperLength = -1.0)
    {
        int n = points.Count;
        var rightHalves = new double[n];
        var leftHalves = new double[n];
        Array.Fill(rightHalves, halfWidth);
        Array.Fill(leftHalves, halfWidth);

        if (n < 2 || (!taperStartLeft && !taperStartRight && !taperEndLeft && !taperEndRight))
            return (rightHalves, leftHalves);

        var cumDist = new double[n];
        for (int i = 1; i < n; i++)
        {
            double dx = points[i].X - points[i - 1].X, dy = points[i].Y - points[i - 1].Y;
            cumDist[i] = cumDist[i - 1] + Math.Sqrt(dx * dx + dy * dy);
        }

        double totalLen = cumDist[^1];
        if (totalLen < 1e-6) return (rightHalves, leftHalves);

        bool bothEnds = (taperStartLeft || taperStartRight) && (taperEndLeft || taperEndRight);
        double defaultLen = Math.Min(maxTaperLength, totalLen * (bothEnds ? 0.45 : 0.8));
        double startLen = startTaperLength > 0.0 ? startTaperLength : defaultLen;
        double endLen = endTaperLength > 0.0 ? endTaperLength : defaultLen;

        static double Smoothstep(double t) => t * t * (3.0 - 2.0 * t);

        for (int i = 0; i < n; i++)
        {
            double dStart = cumDist[i];
            double dEnd = totalLen - cumDist[i];

            if ((taperStartRight || taperStartLeft) && startLen > 1e-3 && dStart < startLen)
            {
                double s = Smoothstep(Math.Clamp(dStart / startLen, 0.0, 1.0));
                double w = collapsedOuterOffset + (halfWidth - collapsedOuterOffset) * s;
                if (taperStartRight) rightHalves[i] = Math.Min(rightHalves[i], w);
                if (taperStartLeft) leftHalves[i] = Math.Min(leftHalves[i], w);
            }

            if ((taperEndRight || taperEndLeft) && endLen > 1e-3 && dEnd < endLen)
            {
                double s = Smoothstep(Math.Clamp(dEnd / endLen, 0.0, 1.0));
                double w = collapsedOuterOffset + (halfWidth - collapsedOuterOffset) * s;
                if (taperEndRight) rightHalves[i] = Math.Min(rightHalves[i], w);
                if (taperEndLeft) leftHalves[i] = Math.Min(leftHalves[i], w);
            }
        }

        return (rightHalves, leftHalves);
    }

    public static RoadRenderOutput BuildJunctionRenderData(WorldState world, Junction junction, bool darkMode = false)
    {
        var output = new RoadRenderOutput();
        if (junction.LaneEnds.Count == 0) return output;

        var palette = ThemePalette.Get(darkMode);
        var firstLoc = junction.LaneEnds[0];
        var lastLoc = junction.LaneEnds[^1];
        var pFirst = GetLanePointFromLocator(world.LaneSections, firstLoc);
        var pLast = GetLanePointFromLocator(world.LaneSections, lastLoc);
        var pLeftTarget = GetLanePointFromLocator(world.LaneSections, junction.LeftTargetLanePoint);
        var pRightTarget = GetLanePointFromLocator(world.LaneSections, junction.RightTargetLanePoint);

        var c1 = ConnectDirectedPoints(pFirst.X, pFirst.Y, pFirst.Angle + (firstLoc.PointIndex == 0 ? Math.PI : 0.0), pLeftTarget.X, pLeftTarget.Y, pLeftTarget.Angle + (junction.Direction == JunctionDirection.Right ? Math.PI : 0.0), 0.0);
        var c2 = ConnectDirectedPoints(pRightTarget.X, pRightTarget.Y, pRightTarget.Angle + (junction.Direction == JunctionDirection.Right ? Math.PI : 0.0), pLast.X, pLast.Y, pLast.Angle + Math.PI + (lastLoc.PointIndex == 0 ? Math.PI : 0.0), 0.0);

        var c1Comps = c1.Success ? c1.PathComponents : [new PathComponent { IsArc = false, StartX = pFirst.X, StartY = pFirst.Y, EndX = pLeftTarget.X, EndY = pLeftTarget.Y }];
        var c2Comps = c2.Success ? c2.PathComponents : [new PathComponent { IsArc = false, StartX = pRightTarget.X, StartY = pRightTarget.Y, EndX = pLast.X, EndY = pLast.Y }];

        var pts1 = GeneratePointsAlongPath(c1Comps, 0, false, 0, 0);
        var pts2 = GeneratePointsAlongPath(c2Comps, 0, false, 0, 0);

        var xLoc = junction.Direction == JunctionDirection.Right ? junction.LeftTargetLanePoint : junction.RightTargetLanePoint;
        var yLoc = junction.Direction == JunctionDirection.Right ? junction.RightTargetLanePoint : junction.LeftTargetLanePoint;

        var hostPts = new List<LanePoint>();
        var contPath = FindContinuousLanePath(world.LaneSections, xLoc.LaneSectionId, xLoc.PointIndex, yLoc.LaneSectionId, yLoc.PointIndex);
        if (contPath != null)
        {
            for (int i = 0; i < contPath.LaneSectionIds.Count; i++)
            {
                var sec = world.LaneSections[contPath.LaneSectionIds[i]];
                int lo = i == 0 ? contPath.StartPointIndexInFirstLaneSection : 0;
                int hi = i == contPath.LaneSectionIds.Count - 1 ? contPath.EndPointIndexInLastLaneSection : sec.Points.Count - 1;
                hostPts.AddRange(sec.Points.GetRange(lo, hi - lo + 1));
            }
        }
        if (junction.Direction == JunctionDirection.Left) hostPts.Reverse();

        var bodyPoly = new List<Vec2>();
        foreach (var p in pts1) bodyPoly.Add(new Vec2(p.X, p.Y));
        foreach (var p in hostPts) bodyPoly.Add(new Vec2(p.X, p.Y));
        foreach (var p in pts2) bodyPoly.Add(new Vec2(p.X, p.Y));

        double elev = pLeftTarget.Elevation;
        int lvl = GetLaneLevelIndexFromElevation(elev);
        uint swColor = elev > 0 ? palette.ElevatedSidewalkColor : palette.SidewalkColor;
        double swWidth = LaneWidth + 2.0 * SidewalkWidth - AsphaltAndSidewalkDrawInsetPixels;
        double tmWidth = LaneWidth - AsphaltAndSidewalkDrawInsetPixels;

        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Sidewalk, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts1, swWidth), Color = swColor });
        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Sidewalk, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts2, swWidth), Color = swColor });
        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Sidewalk, ElevationLevel = lvl, Vertices = [.. bodyPoly], Color = swColor });

        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Tarmac, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts1, tmWidth), Color = palette.AsphaltColor });
        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Tarmac, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts2, tmWidth), Color = palette.AsphaltColor });
        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Tarmac, ElevationLevel = lvl, Vertices = bodyPoly, Color = palette.AsphaltColor });

        if (elev > 0)
        {
            double shOff = ElevationShadowDistance * elev;
            var shadowVerts = bodyPoly.Select(v => new Vec2(v.X + shOff, v.Y + shOff)).ToList();
            output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Shadow, ElevationLevel = lvl, Vertices = shadowVerts, Color = 0x000000, Alpha = 0.15 });
        }

        if (junction.LaneEnds.Any(le => le.PointIndex > 0))
        {
            if (junction.CrossablePathSet.TryGetValue(xLoc.LaneSectionId, out var dict) &&
                dict.Values.FirstOrDefault(cp => cp.PathType == "passing") is { Points.Count: >= 2 } passing)
            {
                double setback = LaneWidth / 2.0 + GiveWaySetback;
                double dirSign = junction.Direction == JunctionDirection.Left ? 1.0 : -1.0;
                var offsetPts = passing.Points.Select(pt => new LanePoint
                {
                    X = pt.X + Math.Sin(pt.Angle) * setback * dirSign,
                    Y = pt.Y - Math.Cos(pt.Angle) * setback * dirSign,
                    Angle = pt.Angle
                }).ToList();

                double acc = 0;
                for (int i = 1; i < offsetPts.Count; i++)
                {
                    double dx = offsetPts[i].X - offsetPts[i - 1].X, dy = offsetPts[i].Y - offsetPts[i - 1].Y;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (((int)(acc / 6.0)) % 2 == 0 && d > 0.1)
                    {
                        output.Polygons.Add(new RenderPolygon
                        {
                            Layer = RoadRenderLayerKind.GiveWayLines,
                            ElevationLevel = lvl,
                            Vertices = GenerateLanePathPolygon([offsetPts[i - 1], offsetPts[i]], GiveWayLinePathWidth),
                            Color = palette.SidewalkColor
                        });
                    }
                    acc += d;
                }
            }
            else
            {
                double half = tmWidth * 0.5;
                foreach (LanePointLocator le in junction.LaneEnds)
                {
                    if (le.PointIndex <= 0) continue;
                    var pt = GetLanePointFromLocator(world.LaneSections, le);
                    double cos = Math.Cos(pt.Angle), sin = Math.Sin(pt.Angle);
                    double nx = -sin, ny = cos;
                    double cx = pt.X - cos * GiveWaySetback, cy = pt.Y - sin * GiveWaySetback;
                    double dashAngle = pt.Angle + Math.PI / 2.0;
                    const int dashes = 3;
                    double step = tmWidth / (dashes * 2 - 1);
                    for (int d = 0; d < dashes; d++)
                    {
                        double t0 = -half + (d * 2) * step;
                        double t1 = t0 + step;
                        var a = new LanePoint { X = cx + nx * t0, Y = cy + ny * t0, Angle = dashAngle };
                        var b = new LanePoint { X = cx + nx * t1, Y = cy + ny * t1, Angle = dashAngle };
                        output.Polygons.Add(new RenderPolygon
                        {
                            Layer = RoadRenderLayerKind.GiveWayLines,
                            ElevationLevel = lvl,
                            Vertices = GenerateLanePathPolygon([a, b], GiveWayLinePathWidth),
                            Color = palette.SidewalkColor
                        });
                    }
                }
            }
        }

        return output;
    }

    public static RoadRenderOutput BuildIntersectionRenderData(WorldState world, Intersection intersection, bool darkMode = false)
    {
        var output = new RoadRenderOutput();
        if (intersection.RoadEnds.Count < 2) return output;

        var palette = ThemePalette.Get(darkMode);
        var endTips = intersection.RoadEnds.Select(re =>
            re.LaneEnds.Select(le => (loc: le.LanePointLocator, pt: GetLanePointFromLocator(world.LaneSections, le.LanePointLocator))).ToList()).ToList();

        double minElev = endTips.SelectMany(re => re).Min(x => x.pt.Elevation);
        int lvl = GetLaneLevelIndexFromElevation(minElev);
        uint swColor = minElev > 0 ? palette.ElevatedSidewalkColor : palette.SidewalkColor;
        double swEdgeW = LaneWidth + 2.0 * SidewalkWidth - AsphaltAndSidewalkDrawInsetPixels;
        double tmEdgeW = LaneWidth - AsphaltAndSidewalkDrawInsetPixels;

        var centerPoly = new List<Vec2>();
        for (int i = 0; i < endTips.Count; i++)
        {
            var cur = endTips[i];
            var next = endTips[(i + 1) % endTips.Count];
            var (loc, pt) = cur[^1];
            var b = next[0];

            var conn = ConnectDirectedPoints(
                pt.X, pt.Y, pt.Angle + (loc.PointIndex == 0 ? Math.PI : 0.0),
                b.pt.X, b.pt.Y, b.pt.Angle + (b.loc.PointIndex == 0 ? 0.0 : Math.PI), 0.0);
            if (conn.Success)
            {
                var pts = GeneratePointsAlongPath(conn.PathComponents, 0, false, 0, 0);
                foreach (var p in pts) centerPoly.Add(new Vec2(p.X, p.Y));

                output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Sidewalk, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts, swEdgeW), Color = swColor });
                output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Tarmac, ElevationLevel = lvl, Vertices = GenerateLanePathPolygon(pts, tmEdgeW), Color = palette.AsphaltColor });
            }
            else
            {
                centerPoly.Add(new Vec2(pt.X, pt.Y));
                centerPoly.Add(new Vec2(b.pt.X, b.pt.Y));
            }
        }

        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Sidewalk, ElevationLevel = lvl, Vertices = [.. centerPoly], Color = swColor });
        output.Polygons.Add(new RenderPolygon { Layer = RoadRenderLayerKind.Tarmac, ElevationLevel = lvl, Vertices = centerPoly, Color = palette.AsphaltColor });

        if (minElev > 0)
        {
            double shOff = ElevationShadowDistance * minElev;
            output.Polygons.Add(new RenderPolygon
            {
                Layer = RoadRenderLayerKind.Shadow,
                ElevationLevel = lvl,
                Vertices = [.. centerPoly.Select(v => new Vec2(v.X + shOff, v.Y + shOff))],
                Color = 0x000000,
                Alpha = 0.15
            });
        }

        intersection.Phases.TryGetValue(intersection.CurrentPhaseId, out var activePhase);
        foreach (var re in endTips)
        {
            var incoming = re.Where(x => x.loc.PointIndex > 0).ToList();
            int outgoingCount = re.Count(x => x.loc.PointIndex == 0);
            if (incoming.Count > 0)
            {
                var p0 = incoming[0].pt;
                var p1 = incoming[^1].pt;
                double cos = Math.Cos(p0.Angle), sin = Math.Sin(p0.Angle);
                double nx = -sin, ny = cos;
                double w0 = LaneWidth / 2.0 + (world.DrivingSide == DrivingSide.Right && outgoingCount > 0 ? LaneDividerLineWidth / 2.0 : 0.0);
                double w1 = LaneWidth / 2.0 + (world.DrivingSide == DrivingSide.Left && outgoingCount > 0 ? LaneDividerLineWidth / 2.0 : 0.0);

                output.Polygons.Add(new RenderPolygon
                {
                    Layer = RoadRenderLayerKind.GiveWayLines,
                    ElevationLevel = lvl,
                    Color = palette.WhiteLineColor,
                    Vertices =
                    [
                        new(p0.X - nx * w0 - cos, p0.Y - ny * w0 - sin),
                        new(p0.X - nx * w0 + cos, p0.Y - ny * w0 + sin),
                        new(p1.X + nx * w1 + cos, p1.Y + ny * w1 + sin),
                        new(p1.X + nx * w1 - cos, p1.Y + ny * w1 - sin)
                    ]
                });
            }

            foreach (var (loc, pt) in incoming)
            {
                double cx = pt.X + Math.Cos(pt.Angle) * TrafficLightCircleOffset;
                double cy = pt.Y + Math.Sin(pt.Angle) * TrafficLightCircleOffset;
                bool isGreen = activePhase != null && activePhase.LaneEndsWithGreenLight.Contains(loc.LaneSectionId);
                uint lightColor = intersection.AreAmberLightsShowing ? palette.TrafficLightAmber : (isGreen ? palette.TrafficLightGreen : palette.TrafficLightRed);
                double r = LaneWidth / 6.0 + 0.5;

                output.Circles.Add(new RenderCircle { Layer = RoadRenderLayerKind.TrafficLights, ElevationLevel = lvl, Center = new Vec2(cx, cy), Radius = r + 2.0, Color = palette.AsphaltColor });
                output.Circles.Add(new RenderCircle { Layer = RoadRenderLayerKind.TrafficLights, ElevationLevel = lvl, Center = new Vec2(cx, cy), Radius = r, Color = lightColor });
            }
        }

        return output;
    }

    private static List<Vec2> CreateDirectionArrowPolygon(LanePoint p, double length = 9.0, double halfWidth = 4.2, double notch = 4.0)
    {
        double fx = Math.Cos(p.Angle), fy = Math.Sin(p.Angle);
        double rx = -Math.Sin(p.Angle), ry = Math.Cos(p.Angle);
        double halfLen = length * 0.5;

        Vec2 Local(double forward, double right) => new(p.X + fx * forward + rx * right, p.Y + fy * forward + ry * right);

        return
        [
            Local(halfLen, 0.0),
            Local(-halfLen + notch * 0.5, halfWidth),
            Local(-halfLen, halfWidth),
            Local(halfLen - notch, 0.0),
            Local(-halfLen, -halfWidth),
            Local(-halfLen + notch * 0.5, -halfWidth)
        ];
    }

    private static void AddLaneDirectionArrows(RoadRenderOutput output, LaneSection sec, uint color, double spacing = 55.0, double startMargin = 18.0, double endMargin = 18.0)
    {
        var pts = sec.Points;
        if (pts.Count < 2) return;

        double totalLen = 0.0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
            totalLen += Math.Sqrt(dx * dx + dy * dy);
        }
        if (totalLen < 16.0) return;

        if (totalLen < spacing || totalLen <= startMargin + endMargin)
        {
            LanePoint mid = pts[pts.Count / 2];
            output.Polygons.Add(new RenderPolygon
            {
                IsArrow = true,
                Layer = RoadRenderLayerKind.Markings,
                ElevationLevel = GetLaneLevelIndexFromElevation(mid.Elevation),
                Vertices = CreateDirectionArrowPolygon(mid),
                Color = color,
                Alpha = 0.75
            });
            return;
        }

        double nextAt = startMargin;
        double covered = 0.0;

        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
            double seg = Math.Sqrt(dx * dx + dy * dy);
            if (covered + seg >= nextAt && covered + seg <= totalLen - endMargin)
            {
                LanePoint p = pts[i];
                output.Polygons.Add(new RenderPolygon
                {
                    IsArrow = true,
                    Layer = RoadRenderLayerKind.Markings,
                    ElevationLevel = GetLaneLevelIndexFromElevation(p.Elevation),
                    Vertices = CreateDirectionArrowPolygon(p),
                    Color = color,
                    Alpha = 0.75
                });
                nextAt += spacing;
            }
            covered += seg;
        }
    }

    public static List<Vec2> GenerateVariableRibbonPolygon( List<LanePoint> points, double[] rightHalfWidths, double[] leftHalfWidths, int offsetStart, double simplifyTolerance = DefaultDouglasPeuckerTolerance)
    {
        if (points.Count < 2) return [];

        var edges = new double[points.Count * 4];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            int idx = offsetStart + i;
            double rw = rightHalfWidths[idx];
            double lw = leftHalfWidths[idx];
            double rx = Math.Sin(p.Angle) * rw, ry = -Math.Cos(p.Angle) * rw;
            double lx = Math.Sin(p.Angle) * lw, ly = -Math.Cos(p.Angle) * lw;
            int i4 = i * 4;
            edges[i4] = p.X - rx;
            edges[i4 + 1] = p.Y - ry;
            edges[i4 + 2] = p.X + lx;
            edges[i4 + 3] = p.Y + ly;
        }

        var kept = SimplifyRibbonIndices(edges, points.Count, simplifyTolerance);
        var poly = new List<Vec2>(kept.Count * 2);

        void PushUnique(double x, double y)
        {
            if (poly.Count > 0 && poly[^1].X == x && poly[^1].Y == y) return;
            poly.Add(new Vec2(x, y));
        }

        for (int i = 0; i < kept.Count; i++)
        {
            int k4 = kept[i] * 4;
            PushUnique(edges[k4], edges[k4 + 1]);
        }
        for (int i = kept.Count - 1; i >= 0; i--)
        {
            int k4 = kept[i] * 4;
            PushUnique(edges[k4 + 2], edges[k4 + 3]);
        }
        return poly;
    }

    private static void GetEndTaperSides(WorldState world, LaneSection sec, out bool startLeft, out bool startRight, out bool endLeft, out bool endRight, out bool startOpposite, out bool endOpposite)
    {
        startLeft = startRight = endLeft = endRight = false;
        bool oppStart = false, oppEnd = false;

        void ApplyOppositeTaper(int? hostId, bool atStart, ref bool left, ref bool right)
        {
            if (!hostId.HasValue) return;
            if (atStart) oppStart = true; else oppEnd = true;
            if (world.LaneSections.TryGetValue(hostId.Value, out var host) && host.Points.Count > 0 && sec.Points.Count > 0)
            {
                LanePoint p = atStart ? sec.Points[0] : sec.Points[^1];
                LanePoint best = host.Points[0];
                double bestSq = double.PositiveInfinity;
                foreach (var hp in host.Points)
                {
                    double dx = hp.X - p.X, dy = hp.Y - p.Y;
                    double sq = dx * dx + dy * dy;
                    if (sq < bestSq) { bestSq = sq; best = hp; }
                }
                double rightOff = (best.X - p.X) * -Math.Sin(p.Angle) + (best.Y - p.Y) * Math.Cos(p.Angle);
                if (rightOff < 0) right = true;
                else left = true;
                return;
            }
            if (world.DrivingSide == DrivingSide.Right) right = true;
            else left = true;
        }

        if (sec.EndOnlyGluedLaneSectionIds.HasValue)
        {
            var eo = sec.EndOnlyGluedLaneSectionIds.Value;
            if (eo.BackLeft.HasValue) startRight = true;
            if (eo.BackRight.HasValue) startLeft = true;
            ApplyOppositeTaper(eo.BackOppositeDirection, atStart: true, ref startLeft, ref startRight);
            if (eo.FrontLeft.HasValue) endRight = true;
            if (eo.FrontRight.HasValue) endLeft = true;
            ApplyOppositeTaper(eo.FrontOppositeDirection, atStart: false, ref endLeft, ref endRight);
        }

        startOpposite = oppStart;
        endOpposite = oppEnd;
    }

    private static List<(List<LanePoint> points, int level, int startIndex)> SplitLanePointsByElevationWithOffsets(List<LanePoint> points)
    {
        var result = new List<(List<LanePoint>, int, int)>();
        if (points.Count < 2) return result;

        int start = 0;
        for (int i = 0; i < points.Count - 1; i++)
        {
            if (GetLaneLevelIndexFromElevation(points[i].Elevation) != GetLaneLevelIndexFromElevation(points[i + 1].Elevation))
            {
                var seg = points.GetRange(start, (i + 2) - start);
                if (seg.Count >= 2) result.Add((seg, GetLaneLevelIndexFromElevation(points[i].Elevation), start));
                start = i + 1;
            }
        }

        var tail = points.GetRange(start, points.Count - start);
        if (tail.Count >= 2) result.Add((tail, GetLaneLevelIndexFromElevation(tail[^1].Elevation), start));
        return result;
    }
}
