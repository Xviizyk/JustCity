using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using JustCity.Script.Level.Building.Road.Logic;

namespace JustCity.Script.Level.Building.Road.Graph;

public class RoadSaveData
{
    public Dictionary<int, LaneSection> Lanes = [];
    public Dictionary<int, Junction> Junctions = [];
    public Dictionary<int, Intersection> Intersections = [];
    public int NextLane = 1;
    public int NextJunction = 1;
}

[GlobalClass]
public partial class RoadGraph : Resource
{
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    private readonly List<RoadDelta> undo = [];
    private readonly List<RoadDelta> redo = [];
    private readonly RoadIndex index = new();
    private int indexVersion = -1;

    public WorldState World { get; private set; } = new();
    public Ids Ids { get; private set; } = new();
    public int Version { get; private set; }
    public event Action TopologyChanged;

    public RoadIndex Index
    {
        get
        {
            if (indexVersion != Version)
            {
                index.Build(World);
                indexVersion = Version;
            }
            return index;
        }
    }

    [Export]
    public string WorldJson
    {
        get => Serialize();
        set => Deserialize(value);
    }

    private string Serialize()
    {
        RoadSaveData data = new()
        {
            Lanes = World.LaneSections,
            Junctions = World.Junctions,
            Intersections = World.Intersections,
            NextLane = Ids.Lane,
            NextJunction = Ids.Junction
        };
        return JsonSerializer.Serialize(data, Options);
    }

    private void Deserialize(string json)
    {
        World = new WorldState();
        Ids = new Ids();
        undo.Clear();
        redo.Clear();
        Version++;
        if (string.IsNullOrEmpty(json)) return;

        try
        {
            RoadSaveData data = JsonSerializer.Deserialize<RoadSaveData>(json, Options);
            if (data == null) return;
            World.LaneSections = data.Lanes ?? [];
            World.Junctions = data.Junctions ?? [];
            World.Intersections = data.Intersections ?? [];
            int maxLane = World.LaneSections.Count == 0 ? 0 : World.LaneSections.Keys.Max();
            int maxJunction = World.Junctions.Count == 0 ? 0 : World.Junctions.Keys.Max();
            Ids.Lane = Math.Max(Math.Max(1, data.NextLane), maxLane + 1);
            Ids.Junction = Math.Max(Math.Max(1, data.NextJunction), maxJunction + 1);
        }
        catch (Exception e)
        {
            GD.PushWarning("Road data could not be read: " + e.Message);
            World = new WorldState();
            Ids = new Ids();
        }
    }

    public void RoadChanged()
    {
        Version++;
        TopologyChanged?.Invoke();
    }

    public ApplyResult Commit(ConstructionAction action, double cost)
    {
        RoadDelta delta = new() { Cost = cost };
        ApplyResult result;
        try
        {
            result = RoadWorld.Apply(World, Ids, action, delta);
        }
        catch (Exception e)
        {
            RoadWorld.Revert(World, Ids, delta);
            GD.PushWarning("Road action failed: " + e.Message);
            RoadChanged();
            return null;
        }
        undo.Add(delta);
        redo.Clear();
        RoadChanged();
        return result;
    }

    public RoadDelta Undo()
    {
        if (undo.Count == 0) return null;
        RoadDelta delta = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        RoadWorld.Revert(World, Ids, delta);
        redo.Add(delta);
        RoadChanged();
        return delta;
    }

    public RoadDelta PeekRedo()
    {
        return redo.Count == 0 ? null : redo[^1];
    }

    public RoadDelta Redo()
    {
        if (redo.Count == 0) return null;
        RoadDelta delta = redo[^1];
        redo.RemoveAt(redo.Count - 1);
        RoadWorld.Reapply(World, Ids, delta);
        undo.Add(delta);
        RoadChanged();
        return delta;
    }
}
