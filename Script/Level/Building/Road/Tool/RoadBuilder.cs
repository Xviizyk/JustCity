using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using JustCity.Script.Core.Save;
using JustCity.Script.Level.Building.Road.Graph;
using JustCity.Script.Level.Building.Road.Logic;
using JustCity.Script.Level.Building.Road.View;
using JustCity.Script.Level.Landscape;
using JustCity.Script.Level.Player;
using static JustCity.Script.Level.Building.Road.Logic.RoadValidation;
using static JustCity.Script.Level.Building.Road.Logic.RoadWorld;

namespace JustCity.Script.Level.Building.Road.Tool;

public enum BuildMode { Build, Clear }

public enum BuildType { Straight, Grid, GridSmooth, Smooth, Circular, Smart }

public partial class RoadBuilder : Node2D
{
	private static readonly StringName ActionForwardUp = "lanes_forward_increase";
	private static readonly StringName ActionForwardDown = "lanes_forward_decrease";
	private static readonly StringName ActionBackwardUp = "lanes_backward_increase";
	private static readonly StringName ActionBackwardDown = "lanes_backward_decrease";

	[ExportGroup("Nodes")]
	[Export] public RoadRenderer Renderer;
	[Export] public RoadOverlay Overlay;
	[Export] public InputHandler InputHandlerer;
	[Export] public Node TerrainRoot;

	[ExportGroup("State")]
	[Export] public RoadGraph Network;
	[Export] public bool Active = true;

	[ExportGroup("Road")]
	[Export] public int LanesPerDirection = 1;
	[Export] public int LanesBackward = 0;
	[Export] public int MaxLanes = 4;
	[Export] public int Level = 0;
	[Export] public BuildType Type = BuildType.Smart;
	[Export] public float GridSize = 20f;

	[ExportGroup("Audio")]
	[Export] public AudioStreamPlayer SnapSound;
	[Export] public AudioStreamPlayer PlaceSound;
	[Export] public AudioStreamPlayer DenySound;
	[Export] public AudioStreamPlayer ClearSound;

	[ExportGroup("Debug")]
	[Export] public bool ShowDebug = false;

	public SaveData Data;
	public BuildMode Mode = BuildMode.Build;
	public bool Placing;
	public LaneCreationPoint Start;
	public LaneCreationPoint Hover;
	public ConstructionAction Draft;
	public PlacementResult Result;
	public ApplyResult Applied;
	public WorldState Scratch;
	public RoadDefinition Definition;
	public Vector2 Mouse;
	public float Zoom = 1f;
	public bool Shift;
	public bool Alt;
	public bool Ctrl;
	public float Shake;
	public bool Clearing;
	public Vector2 ClearStart;
	public HashSet<int> ClearIds = [];

	private readonly List<LaneCreationPoint> startTrail = [];
	private int stateKey;
	private int definitionKey = -1;
	private LaneCreationPointType lastHoverType;
	private int lastHoverSection = -1;
	private List<TerrainObject> terrain = [];
	private int terrainCount = -1;

	public WorldState World => Network.World;
	public RoadDefinition ActiveDefinition;

	public override void _Ready()
	{
		Renderer?.ShowDirectionArrows = Active && Mode == BuildMode.Build && Placing;

		if (Renderer == null || Overlay == null)
		{
			Active = false;
			return;
		}
		Renderer.ZIndex = 50;
		Overlay.ZIndex = 60;
		Data = Core.Core.Instance.CurrentSaveData;
		Data.RoadNetwork ??= new RoadGraph();
		Network = Data.RoadNetwork;
		Renderer.Network = Network;
		Renderer.ShowDebug = ShowDebug;
	}

	public override void _ExitTree()
	{
		if (Network != null && Data != null) Data.RoadNetwork = Network;
	}

	public override void _Process(double delta)
    {
        Renderer?.ShowDirectionArrows = Active && Mode == BuildMode.Build && Placing;
        if (!Active || Network == null) return;
        Shift = InputHandlerer != null && InputHandlerer.IsShifting;
        Alt = InputHandlerer != null && InputHandlerer.IsAlting;
        Ctrl = InputHandlerer != null && InputHandlerer.IsCtrling;

        Zoom = Mathf.Max(0.01f, GetGlobalTransformWithCanvas().Scale.X);

        Vector2 rawMouse = GetLocalMousePosition();
        Mouse = GridActive && GridSize > 0.01f ? new Vector2(Mathf.Round(rawMouse.X / GridSize) * GridSize, Mathf.Round(rawMouse.Y / GridSize) * GridSize) : rawMouse;

        WorldState w = World;
        w.CameraZoom = Zoom;
        w.DisableSnappingHeld = Alt;
        w.RoadPlacementElevation = Level;
        w.AngleSnappingEnabled = Type != BuildType.Smooth;
        w.RoadPlacementMode = Type == BuildType.Straight || Type == BuildType.Grid || Type == BuildType.Circular || Shift ? RoadPlacementMode.Straight : RoadPlacementMode.Curvy;

        int defKey = HashCode.Combine(LanesPerDirection, LanesBackward);
        if (defKey != definitionKey || Definition == null)
        {
            definitionKey = defKey;
            Definition = RoadWorld.MakeDefinition(LanesPerDirection, LanesBackward, w.DrivingSide);
        }

        int key = HashCode.Combine(Mouse.X, Mouse.Y, Shift, Alt, Level, definitionKey, Network.Version);
        key = HashCode.Combine(key, Mode, Zoom, Placing, Type, Data.Balance, Clearing, Ctrl);
        if (key == stateKey) return;
        stateKey = key;
        Refresh();
        Overlay.QueueRedraw();
    }

	public bool GridActive => Ctrl || Type == BuildType.Grid || Type == BuildType.GridSmooth;

	public override void _UnhandledInput(InputEvent @event)
	{
		if (!Active) return;
		if (Hit(@event, ActionForwardUp)) ChangeForward(1);
		else if (Hit(@event, ActionForwardDown)) ChangeForward(-1);
		else if (Hit(@event, ActionBackwardUp)) ChangeBackward(1);
		else if (Hit(@event, ActionBackwardDown)) ChangeBackward(-1);
	}

	private static bool Hit(InputEvent e, StringName action)
	{
		return InputMap.HasAction(action) && e.IsActionPressed(action);
	}

	private void Refresh()
    {
        WorldState w = World;
        RoadIndex index = Network.Index;
        w.SpatialIndex = index;

        if (Mode == BuildMode.Clear)
        {
            RefreshClear();
            return;
        }

        if (Placing && !StartStillValid())
        {
            StopPlacing();
        }

        if (!Placing)
        {
            Hover = Alt ? RoadSnapper.Absolute(Mouse.X, Mouse.Y, Level, Definition.Lanes.Count) : RoadSnapper.Snap(w, index, Mouse.X, Mouse.Y, Zoom, true, Definition, Level, true);
            ActiveDefinition = Hover.Type == LaneCreationPointType.SnappedRoadEndOut ? AdoptFromSnap(Definition, Hover, isStart: true) : Definition;

            Draft = null;
            Result = null;
            Applied = null;
            Scratch = null;
            NoteHover();
            return;
        }

        bool startLocked = Start.Type == LaneCreationPointType.SnappedRoadEndOut;
        RoadDefinition baseForHover = startLocked ? AdoptFromSnap(Definition, Start, isStart: true) : Definition;

        Hover = Alt ? RoadSnapper.Absolute(Mouse.X, Mouse.Y, Level, baseForHover.Lanes.Count) : RoadSnapper.Snap(w, index, Mouse.X, Mouse.Y, Zoom, false, baseForHover, Level, !startLocked, Start);

        ActiveDefinition = startLocked ? baseForHover : (Hover.Type == LaneCreationPointType.SnappedRoadEndIn ? AdoptFromSnap(Definition, Hover, isStart: false) : Definition);

        NoteHover();

        Draft = null;
        Result = null;
        Applied = null;
        Scratch = null;
        if (!Far(Start, Hover)) return;

        Draft = TryBuild(w, ActiveDefinition, Start, Hover);
        if (Start.AllowedStatus != LaneCreationPointAllowedStatus.Allowed || Hover.AllowedStatus != LaneCreationPointAllowedStatus.Allowed || !StartMatchesDefinition())
        {
            Result = new PlacementResult { Ok = false, Reason = "lanes" };
        }
        else
        {
            Result = Evaluate(w, index, Draft, Data.Balance, TerrainBlocked);
        }
        if (!Draft.Exists) return;
        try
        {
            Applied = PreviewApply(w, Network.Ids, Draft, out Scratch);
        }
        catch (Exception)
        {
            Applied = null;
            Scratch = null;
            Result = new PlacementResult { Ok = false, Reason = "cannot build" };
        }
    }
	
	private static RoadDefinition CloneDefinition(RoadDefinition src)
    {
        RoadDefinition copy = new() { Name = src.Name };
        foreach (RoadLaneSpec l in src.Lanes)
            copy.Lanes.Add(new RoadLaneSpec { OppositeDirection = l.OppositeDirection });
        return copy;
    }

	private bool StartMatchesDefinition()
	{
		if (Start.Type != LaneCreationPointType.SnappedRoadEndOut) return true;
		RoadDefinition def = ActiveDefinition ?? Definition;
		List<LanePointLocator> ends = Start.RoadEndLocators;
		int left = Start.AdditionalLanesLeft;
		if (left < 0 || left + ends.Count > def.Lanes.Count) return false;
		for (int j = 0; j < ends.Count; j++) if (def.Lanes[left + j].OppositeDirection != (ends[j].PointIndex == 0)) return false;
		return true;
	}

	private void StopPlacing()
	{
		ActiveDefinition = Definition;
		Placing = false;
		startTrail.Clear();
		stateKey = 0;
	}

	private bool StartStillValid()
	{
		if (Start == null) return false;
		try
		{
			if (Start.Type == LaneCreationPointType.Absolute) return true;
			if (Start.Type == LaneCreationPointType.Midpoint) return Start.SpanEndLocators.All(l => World.LaneSections.ContainsKey(l.LaneSectionId));
			return World.LaneSections.ContainsKey(Start.Locator.LaneSectionId) && Start.RoadEndLocators.All(l => World.LaneSections.ContainsKey(l.LaneSectionId));
		}
		catch (Exception)
		{
			return false;
		}
	}

	private bool Far(LaneCreationPoint a, LaneCreationPoint b)
	{
		try
		{
			Vec2 pa = GetPositionFromLaneCreationPoint(World.LaneSections, a);
			Vec2 pb = GetPositionFromLaneCreationPoint(World.LaneSections, b);
			double dx = pa.X - pb.X, dy = pa.Y - pb.Y;
			return Math.Sqrt(dx * dx + dy * dy) > LaneWidth * 1.5;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private void NoteHover()
	{
		int section = Hover.Type == LaneCreationPointType.Absolute ? -1 : Hover.Locator.LaneSectionId;
		if (Hover.Type == LaneCreationPointType.Midpoint && Hover.SpanEndLocators.Count > 0) section = Hover.SpanEndLocators[0].LaneSectionId;
		if (Hover.Type == lastHoverType && section == lastHoverSection) return;
		if (Hover.Type != LaneCreationPointType.Absolute)
            Play(SnapSound, 1f);
		lastHoverType = Hover.Type;
		lastHoverSection = section;
	}

	private static RoadDefinition AdoptFromSnap(RoadDefinition baseDef, LaneCreationPoint snap, bool isStart)
    {
        RoadDefinition def = CloneDefinition(baseDef);
        if (snap == null) return def;

        int left = snap.AdditionalLanesLeft;
        if (left < 0 || left + snap.RoadEndLocators.Count > def.Lanes.Count) return def;

        for (int j = 0; j < snap.RoadEndLocators.Count; j++)
        {
            bool entryStartsHere = snap.RoadEndLocators[j].PointIndex == 0;
            def.Lanes[left + j].OppositeDirection = isStart ? entryStartsHere : !entryStartsHere;
        }
        return def;
    }

	private bool TerrainBlocked(double x, double y, double elevation)
	{
		if (TerrainRoot == null) return false;
		if (terrainCount != TerrainRoot.GetChildCount())
		{
			terrain = [.. TerrainRoot.GetChildren().OfType<TerrainObject>()];
			terrainCount = TerrainRoot.GetChildCount();
		}
		Vector2 global = ToGlobal(new Vector2((float)x, (float)y));
		foreach (TerrainObject t in terrain)
		{
			if (!t.ContainsGlobalPoint(global)) continue;
			if (t.Type == TerrainType.Mountain) return true;
			if (t.Type != TerrainType.Forest && elevation < 0.5) return true;
		}
		return false;
	}

	public void BuildPressed()
	{
		if (!Active || Network == null) return;
		if (Mode == BuildMode.Clear)
		{
			Clearing = true;
			ClearStart = Mouse;
			stateKey = 0;
			return;
		}

		if (!Placing)
		{
			if (Hover == null || Hover.AllowedStatus != LaneCreationPointAllowedStatus.Allowed)
			{
				Deny();
				return;
			}
			Start = Hover;
			startTrail.Clear();
			Placing = true;
			stateKey = 0;
			return;
		}

		if (Draft == null || !Draft.Exists || Result == null || !Result.Ok)
		{
			if (Draft != null || Result != null) Deny();
			return;
		}
		Commit();
	}

	public void BuildReleased()
	{
		if (!Active || Mode != BuildMode.Clear || !Clearing) return;
		CommitClear();
	}

	private void Commit()
	{
		double cost = Result.Cost;
		ApplyResult applied = Network.Commit(Draft, cost);
		if (applied == null)
		{
			Deny();
			StopPlacing();
			return;
		}
		Data.Balance -= cost;
        Play(PlaceSound, 1f);

		LaneCreationPoint after = Draft.LaneCreationPointAfter;
		if (after != null)
		{
			startTrail.Add(Start);
			Start = Remap(after, applied);
			Placing = true;
			stateKey = 0;
		}
		else
		{
			StopPlacing();
		}
	}

	private static LaneCreationPoint Remap(LaneCreationPoint p, ApplyResult applied)
	{
		LanePointLocator Map(LanePointLocator l)
		{
			return new LanePointLocator { LaneSectionId = applied.Lanes.TryGetValue(l.LaneSectionId, out int real) ? real : l.LaneSectionId, PointIndex = l.PointIndex };
		}
		return new LaneCreationPoint
		{
			Type = p.Type,
			X = p.X,
			Y = p.Y,
			Elevation = p.Elevation,
			LanesWide = p.LanesWide,
			Locator = Map(p.Locator),
			AdditionalLanesLeft = p.AdditionalLanesLeft,
			AdditionalLanesRight = p.AdditionalLanesRight,
			RoadEndLocators = [.. p.RoadEndLocators.Select(Map)],
			SpanEndLocators = [.. p.SpanEndLocators.Select(Map)],
			GluedToLocatorOn = p.GluedToLocatorOn,
			IntersectionId = p.IntersectionId,
			AllowedStatus = p.AllowedStatus
		};
	}

	private void RefreshClear()
	{
		ClearIds.Clear();
		if (Clearing)
		{
			Rect2 rect = ClearRect();
			if (rect.Size.X < 6f / Zoom && rect.Size.Y < 6f / Zoom) ClearIds = IdsNear();
			else ClearIds = IdsInRect(rect);
			return;
		}
		ClearIds = IdsNear();
	}

	private Rect2 ClearRect()
	{
		Vector2 a = ClearStart.Min(Mouse), b = ClearStart.Max(Mouse);
		return new Rect2(a, b - a);
	}

	private HashSet<int> IdsNear()
	{
		if (!Network.Index.Nearest(World, Mouse.X, Mouse.Y, LaneWidth * 0.8, out int section, out _, out _)) return [];
		return [section];
	}

	private HashSet<int> IdsInRect(Rect2 rect)
	{
		HashSet<int> hit = [];
		foreach (LaneSection s in World.LaneSections.Values)
		{
			for (int i = 0; i < s.Points.Count; i++)
			{
				Vector2 a = new((float)s.Points[i].X, (float)s.Points[i].Y);
				Vector2 b = i + 1 < s.Points.Count ? new Vector2((float)s.Points[i + 1].X, (float)s.Points[i + 1].Y) : a;
				if (!SegmentHitsRect(rect, a, b)) continue;
				hit.Add(s.Id);
				break;
			}
		}
		return hit;
	}

	private static bool SegmentHitsRect(Rect2 rect, Vector2 a, Vector2 b)
	{
		if (rect.HasPoint(a) || rect.HasPoint(b)) return true;
		float t0 = 0f, t1 = 1f;
		Vector2 d = b - a;
		float[] p = { -d.X, d.X, -d.Y, d.Y };
		float[] q = { a.X - rect.Position.X, rect.End.X - a.X, a.Y - rect.Position.Y, rect.End.Y - a.Y };
		for (int i = 0; i < 4; i++)
		{
			if (Mathf.IsZeroApprox(p[i]))
			{
				if (q[i] < 0f) return false;
				continue;
			}
			float t = q[i] / p[i];
			if (p[i] < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
			else { if (t < t0) return false; if (t < t1) t1 = t; }
		}
		return true;
	}

	private void CommitClear()
	{
		Rect2 rect = ClearRect();
		HashSet<int> ids = rect.Size.X < 6f / Zoom && rect.Size.Y < 6f / Zoom ? IdsNear() : IdsInRect(rect);
		Clearing = false;
		stateKey = 0;
		if (ids.Count == 0) return;

		ConstructionAction action = RoadWorld.DeleteAction(World, ids);
		if (!action.Exists)
		{
			Deny();
			return;
		}
		double cost = GetConstructionActionCost(action, World.LaneSections);
		if (Network.Commit(action, cost) == null)
		{
			Deny();
			return;
		}
		Data.Balance -= cost;
        Play(ClearSound, 1f);
		StopPlacing();
	}

	public void Back()
	{
		Cancel();
	}

	public void Cancel()
	{
		if (!Active) return;
		if (Placing)
		{
			StopPlacing();
			return;
		}
		if (Clearing)
		{
			Clearing = false;
			stateKey = 0;
		}
	}

	public void Escape()
	{
		if (!Active) return;
		if (Placing || Clearing) Cancel();
		else if (Mode != BuildMode.Build) SetMode(BuildMode.Build);
	}

	public void ToggleClear()
	{
		if (Active) SetMode(Mode == BuildMode.Clear ? BuildMode.Build : BuildMode.Clear);
	}

	public void ToggleParallel()
	{
		if (!Active) return;
		if (LanesBackward > 0)
		{
			LanesBackward = 0;
			if (LanesPerDirection == 0) LanesPerDirection = 1;
		}
		else LanesBackward = Math.Max(1, LanesPerDirection);
		stateKey = 0;
	}

	public void StepBack()
	{
		if (!Active || !Placing) return;
		if (startTrail.Count == 0)
		{
			StopPlacing();
			return;
		}
		RoadDelta delta = Network.Undo();
		if (delta == null)
		{
			StopPlacing();
			return;
		}
		Data.Balance += delta.Cost;
		Start = startTrail[^1];
		startTrail.RemoveAt(startTrail.Count - 1);
		stateKey = 0;
	}

	public void ToggleLevel()
	{
		if (!Active) return;
		Level = (Level + 1) % (MaxDiscreteRoadElevation + 1);
		stateKey = 0;
	}

	public void ToggleDebug()
	{
		if (!Active) return;
		ShowDebug = !ShowDebug;
		Renderer.ShowDebug = ShowDebug;
		Renderer.QueueRedraw();
	}

	public void ChangeLanes(int delta)
	{
		if (!Active) return;
		if (LanesPerDirection > 0) LanesPerDirection = Mathf.Clamp(LanesPerDirection + delta, 1, MaxLanes);
		if (LanesBackward > 0) LanesBackward = Mathf.Clamp(LanesBackward + delta, 1, MaxLanes);
		stateKey = 0;
	}

	public void ChangeForward(int delta)
	{
		if (!Active) return;
		int forward = Mathf.Clamp(LanesPerDirection + delta, 0, MaxLanes);
		if (forward + LanesBackward >= 1) LanesPerDirection = forward;
		else if (delta < 0)
		{
			LanesPerDirection = 0;
			LanesBackward = 1;
		}
		stateKey = 0;
	}

	public void ChangeBackward(int delta)
	{
		if (!Active) return;
		int backward = Mathf.Clamp(LanesBackward + delta, 0, MaxLanes);
		if (LanesPerDirection + backward >= 1) LanesBackward = backward;
		else if (delta < 0)
		{
			LanesBackward = 0;
			LanesPerDirection = 1;
		}
		stateKey = 0;
	}

	private void SetMode(BuildMode mode)
	{
		StopPlacing();
		Clearing = false;
		Mode = mode;
	}

	public void Undo()
    {
        if (!Active) return;
        RoadDelta delta = Network.Undo();
        if (delta == null) return;
        Data.Balance += delta.Cost;
        Clearing = false;
        StopPlacing();
    }

	public void Redo()
    {
        if (!Active) return;
        RoadDelta next = Network.PeekRedo();
        if (next == null) return;
        if (Data.Balance < next.Cost)
        {
            Deny();
            return;
        }
        Network.Redo();
        Data.Balance -= next.Cost;
        Clearing = false;
        StopPlacing();
    }

	public void Deny()
	{
		Shake = 0.25f;
        Play(DenySound, 1f);
	}

	public static void Play(AudioStreamPlayer player, float pitch)
	{
		if (player == null) return;
		player.PitchScale = pitch * (0.97f + GD.Randf() * 0.06f);
		player.Play();
	}
}
