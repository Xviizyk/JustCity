// test class / not in use

using System.Collections.Generic;
using Godot;

namespace JustCity.Script.Level.Landscape;

public partial class TerrainObject : Node2D
{
    [Export] public TerrainType Type { get; set; }
    [Export] public Variant Value { get; set; }

    public Vector2[] OuterPolygon { get; private set; } = [];
    public float BoundingRadius { get; private set; }

    public TerrainObject() { }

    public void Setup(TerrainType type, Vector2[] outerPolygon, IReadOnlyList<(Vector2[][] Polygons, Color Color)> layers, Variant value = default)
    {
        Type = type;
        Value = value;
        OuterPolygon = outerPolygon;
        ZIndex = GetBaseZIndex(type);
        float maxSq = 0f;
        foreach (Vector2 p in outerPolygon)
        {
            float sq = p.LengthSquared();
            if (sq > maxSq) maxSq = sq;
        }
        BoundingRadius = Mathf.Sqrt(maxSq);
        for (int i = 0; i < layers.Count; i++)
        {
            var (polygons, color) = layers[i];
            foreach (Vector2[] polyPoints in polygons)
            {
                if (polyPoints.Length < 3) continue;
                AddChild(new Polygon2D
                {
                    Polygon = polyPoints,
                    Color = color,
                    Antialiased = true,
                    ZIndex = i
                });
            }
        }
    }

    public bool ContainsGlobalPoint(Vector2 globalPos)
    {
        Vector2 local = ToLocal(globalPos);
        if (local.LengthSquared() > BoundingRadius * BoundingRadius) return false;
        return Geometry2D.IsPointInPolygon(local, OuterPolygon);
    }

    private static int GetBaseZIndex(TerrainType type) => type switch
    {
        TerrainType.Forest => 0,
        TerrainType.Ravine => 5,
        TerrainType.Lake => 10,
        TerrainType.River => 10,
        TerrainType.Mountain => 20,
        _ => 0
    };
}