// test class / not in use

using System.Collections.Generic;
using Godot;
using JustCity.Script.Core;
using JustCity.Script.Core.Save;

namespace JustCity.Script.Level.Landscape;

public partial class MapGenerator : Node
{
	[ExportGroup("Generator settings")]
	[Export] public bool Infinity = false;
	[Export] public int MinPointsPerObject = 5;
	[Export] public int MaxPointsPerObject = 15;
	[Export] public float MinPointDistance = 150f;
	[Export] public float MaxPointDistance = 650f;
	[Export(PropertyHint.Range, "0.05,0.65,0.01")] public float Irregularity = 0.35f;
	[Export] public float NoiseScale = 1.6f;
	[Export] public float LayerSize = 50f;
	[Export] public TerrainColor Palette;

	[ExportGroup("World & Chunk settings")]
	[Export] public float ChunkSize = 2500f;
	[Export] public int MinObjectsPerChunk = 2;
	[Export] public int MaxObjectsPerChunk = 5;
	[Export] public int FiniteChunkRadius = 2;
	[Export] public int PreloadChunkMargin = 1;
	[Export] public float MinObjectSpacing = 200f;

	[ExportGroup("Biome weights & Rivers")]
	[Export] public float ForestWeight = 40f;
	[Export] public float LakeWeight = 25f;
	[Export] public float MountainWeight = 20f;
	[Export] public float RavineWeight = 15f;
	[Export(PropertyHint.Range, "0.0,1.0,0.01")] public float RiverChance = 0.15f;
	[Export] public float MinRiverDistance = 700f;
	[Export] public float MaxRiverDistance = 4200f;

	[ExportGroup("Nodes")]
	[Export] public Node MapNode;

	private Seed Seed;
	private RandomNumberGenerator _rng = new();
	private RandomNumberGenerator _chunkRng = new();
	private FastNoiseLite _noise = new();
	private TerrainColor _fallbackPalette;

	private readonly HashSet<Vector2I> _generatedChunks = [];
	private readonly Dictionary<Vector2I, List<TerrainObject>> _chunkObjects = [];
	private readonly HashSet<(ulong, ulong)> _riverPairs = [];

	private bool _initialized;
	private bool _hasLastRange;
	private Vector2I _lastMinChunk;
	private Vector2I _lastMaxChunk;

	public override void _Ready()
	{
		InitSeed();

		if (Infinity)
			UpdateVisibleChunks();
		else
			GenerateFiniteMap();
	}

	public override void _Process(double delta)
	{
		if (!Infinity) return;
		if (!_initialized || Seed == null) InitSeed();
		UpdateVisibleChunks();
	}

	private void InitSeed()
	{
		Seed = this.CurrentSaveData()?.Seed;

		ulong seedValue = Seed?.Value ?? GD.Randi();
		_rng.Seed = seedValue;

		_noise.NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth;
		_noise.FractalOctaves = 3;
		_noise.Seed = unchecked((int)(seedValue % 999_999_999UL));

		_hasLastRange = false;
		_initialized = true;
	}

	private void GenerateFiniteMap()
	{
		int r = Mathf.Max(0, FiniteChunkRadius);
		for (int cx = -r; cx <= r; cx++)
		{
			for (int cy = -r; cy <= r; cy++) GenerateChunk(new Vector2I(cx, cy));
		}
	}

	private void UpdateVisibleChunks()
	{
		Rect2 rect = GetActiveWorldRect();
		float safeChunk = Mathf.Max(200f, ChunkSize);

		int minCx = Mathf.FloorToInt(rect.Position.X / safeChunk) - PreloadChunkMargin;
		int maxCx = Mathf.FloorToInt(rect.End.X / safeChunk) + PreloadChunkMargin;
		int minCy = Mathf.FloorToInt(rect.Position.Y / safeChunk) - PreloadChunkMargin;
		int maxCy = Mathf.FloorToInt(rect.End.Y / safeChunk) + PreloadChunkMargin;

		const int maxHalfSpan = 16;
		int centerCx = (minCx + maxCx) / 2;
		int centerCy = (minCy + maxCy) / 2;
		minCx = Mathf.Max(minCx, centerCx - maxHalfSpan);
		maxCx = Mathf.Min(maxCx, centerCx + maxHalfSpan);
		minCy = Mathf.Max(minCy, centerCy - maxHalfSpan);
		maxCy = Mathf.Min(maxCy, centerCy + maxHalfSpan);

		Vector2I minChunk = new(minCx, minCy);
		Vector2I maxChunk = new(maxCx, maxCy);

		if (_hasLastRange && minChunk == _lastMinChunk && maxChunk == _lastMaxChunk)
			return;

		_lastMinChunk = minChunk;
		_lastMaxChunk = maxChunk;
		_hasLastRange = true;

		for (int cx = minCx; cx <= maxCx; cx++)
		{
			for (int cy = minCy; cy <= maxCy; cy++)
			{
				Vector2I coord = new(cx, cy);
				if (!_generatedChunks.Contains(coord)) GenerateChunk(coord);
			}
		}
	}

	private Rect2 GetActiveWorldRect()
	{
		Viewport viewport = GetViewport();
		Vector2 viewSize = viewport != null ? viewport.GetVisibleRect().Size : new Vector2(1920f, 1080f);
		Camera2D cam = viewport?.GetCamera2D();

		if (cam == null) return new Rect2(-viewSize * 0.5f, viewSize);

		Vector2 zoom = cam.Zoom;
		Vector2 worldSize = new(zoom.X > 0.001f ? viewSize.X / zoom.X : viewSize.X, zoom.Y > 0.001f ? viewSize.Y / zoom.Y : viewSize.Y);
		Vector2 center = cam.GetScreenCenterPosition();
		return new Rect2(center - worldSize * 0.5f, worldSize);
	}

	private void GenerateChunk(Vector2I chunkCoord)
	{
		_generatedChunks.Add(chunkCoord);

		ulong worldSeed = Seed?.Value ?? 0UL;
		_chunkRng.Seed = CombineChunkSeed(worldSeed, chunkCoord);

		int minCount = Mathf.Max(0, MinObjectsPerChunk);
		int maxCount = Mathf.Max(minCount, MaxObjectsPerChunk);
		int objectCount = _chunkRng.RandiRange(minCount, maxCount);

		List<TerrainObject> chunkList = new(objectCount);
		_chunkObjects[chunkCoord] = chunkList;

		for (int i = 0; i < objectCount; i++)
		{
			TerrainType type = PickWeightedBiome(_chunkRng);

			float minDist = Mathf.Max(1f, MinPointDistance);
			float maxDist = Mathf.Max(minDist, MaxPointDistance);
			float baseRadius = _chunkRng.RandfRange(minDist, maxDist);

			Vector2 pos = Vector2.Zero;
			bool foundSpot = false;
			for (int attempt = 0; attempt < 4; attempt++)
			{
				pos = new Vector2((chunkCoord.X + _chunkRng.Randf()) * ChunkSize, (chunkCoord.Y + _chunkRng.Randf()) * ChunkSize);

				if (!IsTooCloseToExisting(chunkCoord, pos, baseRadius))
				{
					foundSpot = true;
					break;
				}
			}

			if (!foundSpot) continue;

			TerrainObject obj = CreateAreaObject(_chunkRng, pos, type, baseRadius);
			chunkList.Add(obj);

			if (type == TerrainType.Lake && _chunkRng.Randf() < RiverChance) TrySpawnRiverFromLake(_chunkRng, chunkCoord, obj);
		}
	}

	public TerrainObject GenerateOnce(Vector2 pos, TerrainType type = TerrainType.Lake)
	{
		if (!_initialized || Seed == null) InitSeed();

		float minDist = Mathf.Max(1f, MinPointDistance);
		float maxDist = Mathf.Max(minDist, MaxPointDistance);
		float baseRadius = _rng.RandfRange(minDist, maxDist);

		if (type == TerrainType.River)
		{
			Vector2 offset = Vector2.Right.Rotated(_rng.RandfRange(0f, Mathf.Tau)) * (baseRadius * 1.25f);
			return CreateRiverObject(_rng, pos - offset, pos + offset, baseRadius * 0.25f);
		}

		TerrainObject obj = CreateAreaObject(_rng, pos, type, baseRadius);
		Vector2I chunkCoord = WorldToChunk(pos);
		if (!_chunkObjects.TryGetValue(chunkCoord, out var list))
		{
			list = [];
			_chunkObjects[chunkCoord] = list;
		}
		list.Add(obj);

		return obj;
	}

	private TerrainObject CreateAreaObject(RandomNumberGenerator rng, Vector2 pos, TerrainType type, float baseRadius)
	{
		float rotation = rng.RandfRange(0f, Mathf.Tau);
		Vector2 noiseOffset = new(rng.RandfRange(-10_000f, 10_000f), rng.RandfRange(-10_000f, 10_000f));

		TerrainColor palette = Palette ?? (_fallbackPalette ??= new TerrainColor());
		Color[] colors = palette.GetPalette(type);

		var (outerPoints, layers) = GenerateAreaLayers(rng, type, baseRadius, rotation, noiseOffset, colors);

		TerrainObject terrainObj = new() { Position = pos };
		terrainObj.Setup(type, outerPoints, layers);

		(MapNode ?? this).AddChild(terrainObj);
		return terrainObj;
	}

	private void TrySpawnRiverFromLake(RandomNumberGenerator rng, Vector2I chunkCoord, TerrainObject lakeA)
	{
		int searchChunks = Mathf.Max(1, Mathf.CeilToInt(MaxRiverDistance / Mathf.Max(200f, ChunkSize)));
		TerrainObject bestTarget = null;
		float bestDistSq = float.MaxValue;

		for (int dx = -searchChunks; dx <= searchChunks; dx++)
		{
			for (int dy = -searchChunks; dy <= searchChunks; dy++)
			{
				if (!_chunkObjects.TryGetValue(new Vector2I(chunkCoord.X + dx, chunkCoord.Y + dy), out var list))
					continue;

				foreach (TerrainObject other in list)
				{
					if (other == lakeA || other.Type != TerrainType.Lake) continue;

					float distSq = lakeA.Position.DistanceSquaredTo(other.Position);
					float minAllowed = Mathf.Max(MinRiverDistance, lakeA.BoundingRadius + other.BoundingRadius + 120f);
					if (distSq < minAllowed * minAllowed || distSq > MaxRiverDistance * MaxRiverDistance) continue;

					var pair = MakePairKey(lakeA.GetInstanceId(), other.GetInstanceId());
					if (_riverPairs.Contains(pair)) continue;

					if (distSq < bestDistSq)
					{
						bestDistSq = distSq;
						bestTarget = other;
					}
				}
			}
		}

		if (bestTarget == null) return;

		_riverPairs.Add(MakePairKey(lakeA.GetInstanceId(), bestTarget.GetInstanceId()));

		float maxSafeWidth = Mathf.Min(lakeA.BoundingRadius, bestTarget.BoundingRadius) * 0.35f;
		float desiredHalfWidth = rng.RandfRange(LayerSize * 1.4f, LayerSize * 2.6f);
		float halfWidth = Mathf.Clamp(desiredHalfWidth, 18f, Mathf.Max(18f, maxSafeWidth));

		CreateRiverObject(rng, lakeA.Position, bestTarget.Position, halfWidth);
	}

	private TerrainObject CreateRiverObject(RandomNumberGenerator rng, Vector2 posA, Vector2 posB, float halfWidth)
	{
		Vector2 origin = (posA + posB) * 0.5f;
		Vector2 delta = posB - posA;
		float dist = Mathf.Max(1f, delta.Length());
		Vector2 forward = delta / dist;
		Vector2 perp = new(-forward.Y, forward.X);

		int steps = Mathf.Clamp(Mathf.RoundToInt(dist / 120f), 10, 48);
		Vector2[] centerline = new Vector2[steps + 1];
		Vector2 noiseOffset = new(rng.RandfRange(-10_000f, 10_000f), rng.RandfRange(-10_000f, 10_000f));
		float bendAmp = dist * 0.22f;

		for (int i = 0; i <= steps; i++)
		{
			float t = (float)i / steps;
			Vector2 basePoint = posA.Lerp(posB, t);
			float envelope = Mathf.Sin(t * Mathf.Pi);
			float n = _noise.GetNoise2D(noiseOffset.X + t * NoiseScale * 3f, noiseOffset.Y);
			centerline[i] = basePoint + perp * (n * bendAmp * envelope) - origin;
		}

		TerrainColor palette = Palette ?? (_fallbackPalette ??= new TerrainColor());
		Color[] colors = palette.GetPalette(TerrainType.River);

		List<(Vector2[][] Polygons, Color Color)> layers = new(colors.Length);
		Vector2[] outerPoints = [];

		if (colors.Length > 0)
		{
			var outerRes = Geometry2D.OffsetPolyline(centerline, halfWidth, Geometry2D.PolyJoinType.Miter, Geometry2D.PolyEndType.Butt);

			if (outerRes.Count > 0)
			{
				outerPoints = outerRes[0];
				layers.Add((ToArray(outerRes), colors[0]));

				float stepWidth = Mathf.Min(LayerSize, halfWidth * 0.3f);
				if (stepWidth > 0f)
				{
					for (int i = 1; i < colors.Length; i++)
					{
						float w = halfWidth - stepWidth * i;
						if (w <= 4f) break;

						var res = Geometry2D.OffsetPolyline(centerline, w, Geometry2D.PolyJoinType.Miter, Geometry2D.PolyEndType.Butt);
						if (res.Count == 0) break;

						layers.Add((ToArray(res), colors[i]));
					}
				}
			}
		}

		TerrainObject riverObj = new() { Position = origin };
		riverObj.Setup(TerrainType.River, outerPoints, layers);

		(MapNode ?? this).AddChild(riverObj);
		return riverObj;
	}

	private (Vector2[] OuterPoints, List<(Vector2[][] Polygons, Color Color)> Layers) GenerateAreaLayers(RandomNumberGenerator rng, TerrainType type, float baseRadius, float rotation, Vector2 noiseOffset, Color[] colors)
	{
		int minPts = Mathf.Max(3, MinPointsPerObject);
		int maxPts = Mathf.Max(minPts, MaxPointsPerObject);
		int pointCount = rng.RandiRange(minPts, maxPts);

		float stretchX;
		float stretchY;
		float irregularity;
		int smoothIterations;

		switch (type)
		{
			case TerrainType.Mountain:
				stretchX = rng.RandfRange(0.7f, 1.4f);
				stretchY = 1f / stretchX;
				irregularity = Mathf.Min(0.7f, Irregularity * 1.25f);
				smoothIterations = 1;
				break;

			case TerrainType.Ravine:
				stretchX = rng.RandfRange(2.2f, 3.6f);
				stretchY = rng.RandfRange(0.28f, 0.45f);
				irregularity = Mathf.Min(0.65f, Irregularity * 1.15f);
				smoothIterations = 1;
				break;

			case TerrainType.Forest:
				stretchX = rng.RandfRange(0.8f, 1.25f);
				stretchY = 1f / stretchX;
				irregularity = Irregularity;
				smoothIterations = 2;
				break;

			default:
				stretchX = rng.RandfRange(0.75f, 1.35f);
				stretchY = 1f / stretchX;
				irregularity = Irregularity;
				smoothIterations = pointCount <= 5 ? 3 : 2;
				break;
		}

		Vector2[] rawPoints = GenerateControlPoints(rng, pointCount, baseRadius, stretchX, stretchY, rotation, irregularity, noiseOffset);
		Vector2[] outerPoints = SmoothChaikin(rawPoints, smoothIterations);

		List<(Vector2[][] Polygons, Color Color)> layers = new(colors.Length);
		if (colors.Length > 0) layers.Add(([outerPoints], colors[0]));

		if (LayerSize > 0f)
		{
			for (int i = 1; i < colors.Length; i++)
			{
				var offsetPolys = Geometry2D.OffsetPolygon(outerPoints, -LayerSize * i, Geometry2D.PolyJoinType.Miter);
				if (offsetPolys.Count == 0) break;

				layers.Add((ToArray(offsetPolys), colors[i]));
			}
		}

		return (outerPoints, layers);
	}

	private Vector2[] GenerateControlPoints(RandomNumberGenerator rng, int pointCount, float baseRadius, float stretchX, float stretchY, float rotation, float irregularity, Vector2 noiseOffset)
	{
		Vector2[] points = new Vector2[pointCount];
		float sector = Mathf.Tau / pointCount;
		float cosRot = Mathf.Cos(rotation);
		float sinRot = Mathf.Sin(rotation);

		for (int i = 0; i < pointCount; i++)
		{
			float angle = i * sector + rng.RandfRange(0.2f, 0.8f) * sector;
			float cosA = Mathf.Cos(angle);
			float sinA = Mathf.Sin(angle);

			float n = _noise.GetNoise2D(noiseOffset.X + cosA * NoiseScale, noiseOffset.Y + sinA * NoiseScale);
			float t = (n + 1f) * 0.5f;
			float radius = baseRadius * Mathf.Lerp(1f - irregularity, 1f + irregularity, t);

			float lx = radius * cosA * stretchX;
			float ly = radius * sinA * stretchY;

			points[i] = new Vector2(lx * cosRot - ly * sinRot, lx * sinRot + ly * cosRot);
		}

		return points;
	}

	private bool IsTooCloseToExisting(Vector2I chunkCoord, Vector2 pos, float candidateRadius)
	{
		for (int dx = -1; dx <= 1; dx++)
		{
			for (int dy = -1; dy <= 1; dy++)
			{
				if (!_chunkObjects.TryGetValue(new Vector2I(chunkCoord.X + dx, chunkCoord.Y + dy), out var list)) continue;

				foreach (TerrainObject existing in list)
				{
					float minDist = candidateRadius + existing.BoundingRadius * 0.85f + MinObjectSpacing;
					if (pos.DistanceSquaredTo(existing.Position) < minDist * minDist) return true;
				}
			}
		}
		return false;
	}

	private TerrainType PickWeightedBiome(RandomNumberGenerator rng)
	{
		float total = Mathf.Max(0f, ForestWeight) + Mathf.Max(0f, LakeWeight) + Mathf.Max(0f, MountainWeight) + Mathf.Max(0f, RavineWeight);

		if (total <= 0f) return TerrainType.Lake;

		float roll = rng.RandfRange(0f, total);
		if ((roll -= Mathf.Max(0f, ForestWeight)) < 0f) return TerrainType.Forest;
		if ((roll -= Mathf.Max(0f, LakeWeight)) < 0f) return TerrainType.Lake;
		if ((roll -= Mathf.Max(0f, MountainWeight)) < 0f) return TerrainType.Mountain;
		return TerrainType.Ravine;
	}

	private Vector2I WorldToChunk(Vector2 pos)
	{
		float safeChunk = Mathf.Max(200f, ChunkSize);
		return new Vector2I(Mathf.FloorToInt(pos.X / safeChunk), Mathf.FloorToInt(pos.Y / safeChunk));
	}

	private static (ulong, ulong) MakePairKey(ulong a, ulong b) => a < b ? (a, b) : (b, a);

	private static ulong CombineChunkSeed(ulong worldSeed, Vector2I chunk)
	{
		ulong x = unchecked((ulong)chunk.X);
		ulong y = unchecked((ulong)chunk.Y);
		ulong h = worldSeed ^ (x * 0x9E3779B97F4A7C15UL) ^ (y * 0xBF58476D1CE4E5B9UL);
		h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
		h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
		return h ^ (h >> 31);
	}

	private static Vector2[] SmoothChaikin(Vector2[] points, int iterations)
	{
		Vector2[] current = points;
		for (int iter = 0; iter < iterations; iter++)
		{
			int n = current.Length;
			Vector2[] next = new Vector2[n * 2];
			for (int i = 0; i < n; i++)
			{
				Vector2 a = current[i];
				Vector2 b = current[(i + 1) % n];
				next[i * 2] = a.Lerp(b, 0.25f);
				next[i * 2 + 1] = a.Lerp(b, 0.75f);
			}
			current = next;
		}
		return current;
	}

	private static Vector2[][] ToArray(Godot.Collections.Array<Vector2[]> source)
	{
		Vector2[][] result = new Vector2[source.Count][];
		for (int i = 0; i < source.Count; i++) result[i] = source[i];
		return result;
	}
}