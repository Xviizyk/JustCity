using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using JustCity.Script.Level.Building.Road.Logic;
using JustCity.Script.Level.Building.Road.Tool;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;
using static JustCity.Script.Level.Building.Road.View.RoadRenderer;

namespace JustCity.Script.Level.Building.Road.View;

public partial class RoadOverlay : Node2D
{
    private static readonly Color Existing = new(1f, 0.851f, 0.439f, 0.85f);
    private static readonly Color DraftBad = new(0.49f, 0f, 0f, 1f);
    private static readonly Color Disallowed = new(0.518f, 0.047f, 0.051f, 0.85f);
    private static readonly Color Allowed = new(0.62f, 0.78f, 1f, 0.78f);
    private static readonly Color Walk = new(0.56f, 0.56f, 0.56f, 0.6f);

    [ExportGroup("Style")]
    [Export] public Color Accent = new(0.20f, 0.45f, 0.95f);
    [Export] public Color Ink = new(0.17f, 0.18f, 0.20f);
    [Export] public Color Bad = new(0.90f, 0.35f, 0.30f);

    [ExportGroup("Nodes")]
    [Export] public RoadBuilder Builder;
    [Export] public Label InfoLabel;
    [Export] public Label ErrorLabel;
    [Export] public Label LevelLabel;
    [Export] public Label HintLabel;

    private float px = 1f;

    public override void _Process(double delta)
    {
        HideLabels();
    }

    public override void _Draw()
    {
        HideLabels();
        if (Builder == null || !Builder.Active || Builder.Network == null || Builder.Definition == null) return;
        px = 1f / Builder.Zoom;
        if (Builder.Mode == BuildMode.Clear) DrawClear();
        else DrawBuild();
    }

    private static Color Alpha(Color c, float a)
    {
        return new Color(c.R, c.G, c.B, a);
    }

    private bool TryPosition(LaneCreationPoint p, out Vector2 position)
    {
        position = Vector2.Zero;
        try
        {
            Vec2 v = GetPositionFromLaneCreationPoint(Builder.World.LaneSections, p);
            position = new Vector2((float)v.X, (float)v.Y);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void Polygon(List<Vec2> vertices, Color color)
    {
        if (vertices.Count < 3) return;
        Vector2[] points = [.. vertices.Select(v => new Vector2((float)v.X, (float)v.Y))];
        if (Geometry2D.TriangulatePolygon(points).Length == 0) return;
        DrawColoredPolygon(points, color);
    }

    private void Output(RoadRenderOutput output, Color tarmac)
    {
        foreach (RenderPolygon p in output.Polygons)
        {
            if (p.Layer == RoadRenderLayerKind.Sidewalk) Polygon(p.Vertices, Walk);
            else if (p.Layer == RoadRenderLayerKind.Tarmac) Polygon(p.Vertices, tarmac);
            else if (p.Layer == RoadRenderLayerKind.Markings) Polygon(p.Vertices, Alpha(Ink, 0.55f));
        }
    }

    private void DrawBuild()
    {
        if (Builder.Placing)
        {
            Guides();
            DrawDraft();
            DrawGrid();
        }
        if (Builder.Placing && Builder.Start != null) Marker(Builder.Start);
        if (Builder.Hover != null) Marker(Builder.Hover);

        RoadDefinition activeDef = Builder.ActiveDefinition ?? Builder.Definition;
        int forward = activeDef.Lanes.Count(l => !l.OppositeDirection);
        int backward = activeDef.Lanes.Count(l => l.OppositeDirection);
        if (forward != 1 || backward != 1) LaneGlyph(forward, backward);
        LevelGlyph();
    }

    private void DrawGrid()
    {
        if (!Builder.GridActive || Builder.GridSize <= 0.01f) return;
        float step = Builder.GridSize;
        const int radius = 6;
        Vector2 center = Builder.Mouse;
        Color color = Alpha(Ink, 0.14f);
        float halfSpan = radius * step;

        for (int i = -radius; i <= radius; i++)
        {
            float x = center.X + i * step;
            float y = center.Y + i * step;
            DrawLine(new Vector2(x, center.Y - halfSpan), new Vector2(x, center.Y + halfSpan), color, px);
            DrawLine(new Vector2(center.X - halfSpan, y), new Vector2(center.X + halfSpan, y), color, px);
        }
    }

    private void DrawDraft()
    {
        bool ok = Builder.Result != null && Builder.Result.Ok;
        Color tarmac = ok ? Allowed : Disallowed;
        bool drawn = false;

        var outputs = new List<RoadRenderOutput>();
        if (Builder.Draft != null && Builder.Draft.Exists && Builder.Applied != null && Builder.Scratch != null)
        {
            foreach (int id in Builder.Applied.Created)
            {
                try
                {
                    outputs.Add(BuildLaneSectionRenderData(Builder.Scratch, id, false, false, true));
                    drawn = true;
                }
                catch (Exception) { }
            }
            foreach (Junction j in Builder.Applied.NewJunctions)
            {
                try
                {
                    outputs.Add(BuildJunctionRenderData(Builder.Scratch, j));
                }
                catch (Exception) { }
            }
        }

        if (outputs.Count > 0) DrawOutputs(outputs, tarmac);
        if (!drawn && Builder.Start != null && Builder.Hover != null && TryPosition(Builder.Start, out Vector2 a) && TryPosition(Builder.Hover, out Vector2 b)) DrawDashedLine(a, b, Alpha(Bad, 0.7f), px, 6f * px);
        if (Builder.Result == null) return;
        foreach (Conflict c in Builder.Result.Conflicts)
        {
            if (c.ExistingSection >= 0 && Builder.World.LaneSections.ContainsKey(c.ExistingSection))
            {
                try
                {
                    foreach (RenderPolygon p in BuildLaneSectionRenderData(Builder.World, c.ExistingSection).Polygons)
                        if (p.Layer == RoadRenderLayerKind.Tarmac) Polygon(p.Vertices, Existing);
                }
                catch (Exception) { }
            }
            if (Builder.Applied != null && Builder.Scratch != null && Builder.Applied.Lanes.TryGetValue(c.DraftSection, out int real) && Builder.Scratch.LaneSections.TryGetValue(real, out LaneSection section))
            {
                int low = Math.Max(0, c.DraftIndex - 12), high = Math.Min(section.Points.Count - 1, c.DraftIndex + 12);
                if (high - low >= 1) Polygon(GenerateLanePathPolygon(section.Points.GetRange(low, high - low + 1), LaneWidth - AsphaltAndSidewalkDrawInsetPixels), DraftBad);
            }
        }
    }

    private void DrawOutputs(IEnumerable<RoadRenderOutput> outputs, Color tarmac)
    {
        var list = outputs.ToList();
        foreach (var o in list) foreach (var p in o.Polygons) if (p.Layer == RoadRenderLayerKind.Sidewalk) Polygon(p.Vertices, Walk);
        foreach (var o in list) foreach (var p in o.Polygons) if (p.Layer == RoadRenderLayerKind.Tarmac) Polygon(p.Vertices, tarmac);
        foreach (var o in list) foreach (var p in o.Polygons) if (p.Layer == RoadRenderLayerKind.Markings) Polygon(p.Vertices, Alpha(Ink, 0.55f));
    }

    private bool Heading(LaneCreationPoint p, out double angle)
    {
        angle = 0;
        try
        {
            if (p.Type == LaneCreationPointType.Absolute) return false;
            if (p.Type == LaneCreationPointType.Midpoint)
            {
                angle = GetLanePointFromLocator(Builder.World.LaneSections, p.SpanEndLocators[0]).Angle;
                return true;
            }
            LanePoint lp = GetLanePointFromLocator(Builder.World.LaneSections, p.Locator);
            angle = lp.Angle + (p.Type == LaneCreationPointType.SnappedRoadEndOut && p.Locator.PointIndex == 0 ? Math.PI : 0.0);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void Guides()
    {
        if (Builder.Start == null || !TryPosition(Builder.Start, out Vector2 origin) || !Heading(Builder.Start, out double angle)) return;
        float length = 4000f * px;
        Color color = Alpha(Ink, 0.22f);
        for (int i = 0; i < 4; i++)
        {
            Vector2 dir = Vector2.FromAngle((float)(angle + i * Math.PI / 2.0));
            DrawDashedLine(origin, origin + dir * length, color, px, 8f * px);
        }
    }

    private void Marker(LaneCreationPoint p)
    {
        Color color = p.AllowedStatus == LaneCreationPointAllowedStatus.Allowed ? Accent : Bad;
        try
        {
            LaneSectionMap map = new(Builder.World);
            switch (p.Type)
            {
                case LaneCreationPointType.Absolute:
                    if (TryPosition(p, out Vector2 at)) DrawCircle(at, 3f * px, Alpha(color, 0.8f));
                    break;
                case LaneCreationPointType.SnappedRoadEndOut:
                case LaneCreationPointType.SnappedRoadEndIn:
                {
                    List<Vector2> ends = [.. p.RoadEndLocators.Select(l => map.Point(l))];
                    Vector2 center = ends.Aggregate(Vector2.Zero, (s, v) => s + v) / Math.Max(1, ends.Count);
                    DrawArc(center, (float)(LaneWidth * (0.3 + ends.Count * 0.3)), 0f, Mathf.Tau, 28, color, 1.5f * px, true);
                    foreach (Vector2 e in ends) DrawCircle(e, 2.5f * px, color);
                    break;
                }
                case LaneCreationPointType.GluedPoint:
                {
                    LanePoint lp = GetLanePointFromLocator(Builder.World.LaneSections, p.Locator);
                    Vector2 c = new((float)lp.X, (float)lp.Y);
                    Vector2 n = new((float)-Math.Sin(lp.Angle), (float)Math.Cos(lp.Angle));
                    float side = p.GluedToLocatorOn == GluedSide.Left ? -1f : 1f;
                    DrawLine(c + n * side * (float)(LaneWidth * 0.5), c + n * side * (float)(LaneWidth * (0.5 + p.LanesWide)), color, 2f * px, true);
                    DrawCircle(c + n * side * (float)(LaneWidth * 0.5), 3f * px, color);
                    break;
                }
                case LaneCreationPointType.Midpoint:
                {
                    Vector2 a = map.Point(p.SpanEndLocators[0]), b = map.Point(p.SpanEndLocators[^1]);
                    DrawArc((a + b) * 0.5f, (float)(LaneWidth * 0.5), 0f, Mathf.Tau, 20, color, 1.5f * px, true);
                    DrawCircle(a, 2.5f * px, color);
                    DrawCircle(b, 2.5f * px, color);
                    break;
                }
            }
        }
        catch (Exception) { }
    }

    private readonly struct LaneSectionMap(WorldState world)
    {
        public Vector2 Point(LanePointLocator l)
        {
            LanePoint p = GetLanePointFromLocator(world.LaneSections, l);
            return new Vector2((float)p.X, (float)p.Y);
        }
    }

    private void DrawClear()
    {
        if (Builder.Clearing)
        {
            Vector2 a = Builder.ClearStart.Min(Builder.Mouse), b = Builder.ClearStart.Max(Builder.Mouse);
            Rect2 rect = new(a, b - a);
            DrawRect(rect, Alpha(Bad, 0.07f), true);
            DrawRect(rect, Alpha(Bad, 0.7f), false, 1.5f * px);
        }

        int shown = 0;
        foreach (int id in Builder.ClearIds)
        {
            if (shown++ > 200) break;
            try
            {
                foreach (RenderPolygon p in BuildLaneSectionRenderData(Builder.World, id).Polygons)
                    if (p.Layer == RoadRenderLayerKind.Tarmac) Polygon(p.Vertices, Alpha(Bad, 0.6f));
            }
            catch (Exception) { }
        }

        Vector2 m = Builder.Mouse;
        DrawLine(m + new Vector2(-6f, 0f) * px, m + new Vector2(6f, 0f) * px, Bad, 1.5f * px, true);
        DrawLine(m + new Vector2(0f, -6f) * px, m + new Vector2(0f, 6f) * px, Bad, 1.5f * px, true);
    }

    private void LaneGlyph(int forward, int backward)
    {
        Vector2 origin = GetLocalMousePosition() + new Vector2(18f, 20f) * px;
        Color color = Alpha(Ink, 0.75f);
        for (int i = 0; i < forward + backward; i++)
        {
            bool up = i >= backward;
            Vector2 top = origin + new Vector2(i * 6f, 0f) * px, bottom = origin + new Vector2(i * 6f, 12f) * px;
            DrawLine(top, bottom, color, 2f * px, true);
            Vector2 tip = up ? top : bottom;
            float sign = up ? 1f : -1f;
            DrawLine(tip, tip + new Vector2(-2.5f, 3f * sign) * px, color, 1.5f * px, true);
            DrawLine(tip, tip + new Vector2(2.5f, 3f * sign) * px, color, 1.5f * px, true);
        }
    }

    

    private void LevelGlyph()
    {
        if (Builder.Level <= 0) return;
        Vector2 origin = GetLocalMousePosition() + new Vector2(-26f, -26f) * px;
        for (int i = 0; i < Builder.Level; i++) DrawRect(new Rect2(origin + new Vector2(i * 3f, -i * 3f) * px, new Vector2(10f, 7f) * px), Alpha(Ink, 0.3f + 0.2f * i), i == Builder.Level - 1);
    }

    private void HideLabels()
    {
        InfoLabel?.Visible = false;
        ErrorLabel?.Visible = false;
        LevelLabel?.Visible = false;
        HintLabel?.Visible = false;
    }
}
