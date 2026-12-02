using Godot;
using JustCity.Script.Core;
using JustCity.Script.Level.Building.Road.Tool;

namespace JustCity.Script.Level.Player;

public partial class InputHandler : Node
{
    private static readonly StringName ActionBuild = "lmb";
    private static readonly StringName ActionCameraPan = "mmb";
    private static readonly StringName ActionOpenContextWindow = "rmb";
    private static readonly StringName ActionLanesIncrease = "lanes_increase";
    private static readonly StringName ActionLanesDecrease = "lanes_decrease";
    private static readonly StringName ActionUndo = "undo";
    private static readonly StringName ActionRedo = "redo";
    private static readonly StringName ActionEscape = "road_escape";
    private static readonly StringName ActionToggleClear = "road_toggle_clear";
    private static readonly StringName ActionToggleParallel = "road_toggle_parallel";
    private static readonly StringName ActionStepBack = "road_step_back";
    private static readonly StringName ActionToggleLevel = "road_level_change";
    private static readonly StringName ActionToggleDebug = "debug";
    private static readonly StringName ActionShift = "shift";
    private static readonly StringName ActionAlt = "alt";
    private static readonly StringName ActionCtrl = "ctrl";
    private static readonly StringName ActionTool1 = "tool_1";
    private static readonly StringName ActionTool2 = "tool_2";
    private static readonly StringName ActionTool3 = "tool_3";
    private static readonly StringName ActionTool4 = "tool_4";
    private static readonly StringName ActionTool5 = "tool_5";
    private static readonly StringName ActionTool6 = "tool_6";
    private static readonly StringName ActionMoveUp = "move_up";
    private static readonly StringName ActionMoveDown = "move_down";
    private static readonly StringName ActionMoveLeft = "move_left";
    private static readonly StringName ActionMoveRight = "move_right";

    [ExportGroup("Nodes")]
    [Export] public Movement PlayerMovement;
    [Export] public RoadBuilder Builder;

    [ExportGroup("Settings")]
    [Export] public float PanThreshold = 4f;

    [ExportGroup("Keys")]
    [Export] public bool IsShifting = false;
    [Export] public bool IsAlting = false;
    [Export] public bool IsCtrling = false;

    private bool _panDown;
    private bool _panned;
    private Vector2 _panStart;
    private Vector2 _panAccum;

    private bool LmbMovement => this.CurrentConfigData()?.LBMMovement ?? true;
    private StringName BuildAction => LmbMovement ? ActionCameraPan : ActionBuild;
    private StringName PanAction => LmbMovement ? ActionBuild : ActionCameraPan;

    public override void _Process(double delta)
    {
        if (PlayerMovement == null) return;
        PlayerMovement.VerticalDirection = "None";
        PlayerMovement.HorizontalDirection = "None";
        if (Input.IsActionPressed(ActionMoveUp)) PlayerMovement.VerticalDirection = "Up";
        else if (Input.IsActionPressed(ActionMoveDown)) PlayerMovement.VerticalDirection = "Down";
        if (Input.IsActionPressed(ActionMoveLeft)) PlayerMovement.HorizontalDirection = "Left";
        else if (Input.IsActionPressed(ActionMoveRight)) PlayerMovement.HorizontalDirection = "Right";
    }

    public override void _Input(InputEvent @event)
    {
        UpdateModifiers(@event);
        if (Builder == null || PlayerMovement == null) return;

        if (Builder.Active && @event.IsActionPressed(ActionLanesIncrease))
        {
            Builder.ChangeLanes(1);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (Builder.Active && @event.IsActionPressed(ActionLanesDecrease))
        {
            Builder.ChangeLanes(-1);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (@event.IsActionReleased(BuildAction)) Builder.BuildReleased();
        else if (@event.IsActionReleased(PanAction)) EndPan();

        if (@event is InputEventMouseMotion motion) OnMotion(motion);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Builder == null || PlayerMovement == null) return;

        if (@event.IsActionPressed(BuildAction))
        {
            Builder.BuildPressed();
            return;
        }
        if (@event.IsActionPressed(PanAction))
        {
            _panDown = true;
            _panned = false;
            _panAccum = Vector2.Zero;
            _panStart = (@event as InputEventMouse)?.Position ?? GetViewport().GetMousePosition();
            return;
        }
        if (@event is InputEventMouseButton { Pressed: true } mb &&
            (mb.ButtonIndex == MouseButton.WheelUp || mb.ButtonIndex == MouseButton.WheelDown))
        {
            PlayerMovement.Zoom(mb);
            return;
        }

        if (@event.IsActionPressed(ActionRedo, exactMatch: true)) { Builder.Redo(); MarkHandled(); return; }
        if (@event.IsActionPressed(ActionUndo, exactMatch: true)) { Builder.Undo(); MarkHandled(); return; }
        if (@event.IsActionPressed(ActionEscape)) { Builder.Escape(); return; }
        if (@event.IsActionPressed(ActionToggleClear)) { Builder.ToggleClear(); return; }
        if (@event.IsActionPressed(ActionToggleParallel)) { Builder.ToggleParallel(); return; }
        if (@event.IsActionPressed(ActionStepBack)) { Builder.StepBack(); return; }
        if (@event.IsActionPressed(ActionToggleLevel)) { Builder.ToggleLevel(); return; }
        if (@event.IsActionPressed(ActionToggleDebug)) { Builder.ToggleDebug(); return; }
        if (Builder.Active && Builder.Mode == BuildMode.Build)
        {
            if (@event.IsActionPressed(ActionTool1)) { Builder.Type = BuildType.Straight; return; }
            if (@event.IsActionPressed(ActionTool2)) { Builder.Type = BuildType.Circular; return; }
            if (@event.IsActionPressed(ActionTool3)) { Builder.Type = BuildType.Grid; return; }
            if (@event.IsActionPressed(ActionTool4)) { Builder.Type = BuildType.GridSmooth; return; }
            if (@event.IsActionPressed(ActionTool5)) { Builder.Type = BuildType.Smooth; return; }
            if (@event.IsActionPressed(ActionTool6)) { Builder.Type = BuildType.Smart; return; }
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            IsShifting = false;
            IsAlting = false;
            IsCtrling = false;
            _panDown = false;
            _panned = false;
            PlayerMovement?.IsMoving = false;
            if (Builder != null && Builder.Clearing) Builder.Cancel();
        }
    }

    private void UpdateModifiers(InputEvent e)
    {
        if (e.IsActionPressed(ActionShift)) IsShifting = true;
        else if (e.IsActionReleased(ActionShift)) IsShifting = false;
        if (e.IsActionPressed(ActionAlt)) IsAlting = true;
        else if (e.IsActionReleased(ActionAlt)) IsAlting = false;
        if (e.IsActionPressed(ActionCtrl)) IsCtrling = true;
        else if (e.IsActionReleased(ActionCtrl)) IsCtrling = false;
    }

    private void EndPan()
    {
        if (!_panDown) return;
        _panDown = false;
        PlayerMovement.IsMoving = false;
        if (!_panned) Builder.Back();
    }

    private void OnMotion(InputEventMouseMotion motion)
    {
        if (_panDown && !_panned)
        {
            _panAccum += motion.Relative;
            if (motion.Position.DistanceTo(_panStart) > PanThreshold)
            {
                _panned = true;
                PlayerMovement.IsMoving = true;
                PlayerMovement.MoveCamera(new InputEventMouseMotion { Position = motion.Position, Relative = _panAccum });
            }
            return;
        }
        if (PlayerMovement.IsMoving) PlayerMovement.MoveCamera(motion);
    }

    private void MarkHandled() => GetViewport().SetInputAsHandled();
}