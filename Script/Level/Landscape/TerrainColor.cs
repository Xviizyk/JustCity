// test class / not in use

using Godot;

namespace JustCity.Script.Level.Landscape;

[GlobalClass]
public partial class TerrainColor : Resource
{
    [ExportGroup("Forest palette", "Forest")]
    [Export] public Color ForestShallowestColor { get; set; } = new(0.45f, 0.72f, 0.34f);
    [Export] public Color ForestShallowColor { get; set; } = new(0.28f, 0.56f, 0.25f);
    [Export] public Color ForestDepthColor { get; set; } = new(0.17f, 0.40f, 0.19f);
    [Export] public Color ForestDeepColor { get; set; } = new(0.10f, 0.26f, 0.14f);

    [ExportGroup("Lake palette", "Lake")]
    [Export] public Color LakeShallowestColor { get; set; } = new(0.42f, 0.85f, 0.84f);
    [Export] public Color LakeShallowColor { get; set; } = new(0.20f, 0.67f, 0.78f);
    [Export] public Color LakeDepthColor { get; set; } = new(0.12f, 0.43f, 0.66f);
    [Export] public Color LakeDeepColor { get; set; } = new(0.07f, 0.24f, 0.45f);

    [ExportGroup("River palette", "River")]
    [Export] public Color RiverShallowestColor { get; set; } = new(0.48f, 0.88f, 0.92f);
    [Export] public Color RiverShallowColor { get; set; } = new(0.24f, 0.73f, 0.86f);
    [Export] public Color RiverDepthColor { get; set; } = new(0.14f, 0.50f, 0.75f);
    [Export] public Color RiverDeepColor { get; set; } = new(0.09f, 0.32f, 0.56f);

    [ExportGroup("Mountain palette", "Mountain")]
    [Export] public Color MountainShallowestColor { get; set; } = new(0.55f, 0.53f, 0.49f);
    [Export] public Color MountainShallowColor { get; set; } = new(0.43f, 0.41f, 0.38f);
    [Export] public Color MountainDepthColor { get; set; } = new(0.31f, 0.29f, 0.28f);
    [Export] public Color MountainDeepColor { get; set; } = new(0.21f, 0.20f, 0.19f);

    [ExportGroup("Ravine palette", "Ravine")]
    [Export] public Color RavineShallowestColor { get; set; } = new(0.36f, 0.30f, 0.26f);
    [Export] public Color RavineShallowColor { get; set; } = new(0.27f, 0.22f, 0.20f);
    [Export] public Color RavineDepthColor { get; set; } = new(0.18f, 0.15f, 0.14f);
    [Export] public Color RavineDeepColor { get; set; } = new(0.10f, 0.08f, 0.08f);

    public Color[] GetPalette(TerrainType type) => type switch
    {
        TerrainType.Forest => [ForestShallowestColor, ForestShallowColor, ForestDepthColor, ForestDeepColor],
        TerrainType.Lake => [LakeShallowestColor, LakeShallowColor, LakeDepthColor, LakeDeepColor],
        TerrainType.River => [RiverShallowestColor, RiverShallowColor, RiverDepthColor, RiverDeepColor],
        TerrainType.Mountain => [MountainShallowestColor, MountainShallowColor, MountainDepthColor, MountainDeepColor],
        TerrainType.Ravine => [RavineShallowestColor, RavineShallowColor, RavineDepthColor, RavineDeepColor],
        _ => [Colors.Magenta]
    };
}