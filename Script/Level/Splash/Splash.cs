using Godot;

namespace JustCity.Script.Level.SplashScreen;

public partial class Splash : Node
{
	[Export] public PackedScene MainMenuScene;
	[Export] public AnimatedSprite2D Logo;
	[Export] public ColorRect LogoDissapering;
	[Export] public float DissapearingDuration = 1.5f;
	[Export] public bool CanStartTimer;

	private double _timer = 0.0;

	public override void _Ready()
	{
		if (Logo == null)
		{
			CallDeferred(nameof(ChangeScene));
			return;
		}
		Logo.Play("default");
		Logo.AnimationFinished += OnLogoAnimationFinished;
	}

	public override void _Process(double delta)
	{
		if (CanStartTimer)
		{
			_timer = DissapearingDuration > 0f ? Mathf.Min(1.0, _timer + delta / DissapearingDuration) : 1.0;
		}
		LogoDissapering?.SetInstanceShaderParameter("progress", (float)_timer);
	}

	private async void OnLogoAnimationFinished()
	{
		CanStartTimer = true;
		if (DissapearingDuration > 0f && IsInsideTree())
		{
			await ToSignal(GetTree().CreateTimer(DissapearingDuration), SceneTreeTimer.SignalName.Timeout);
		}
		if (IsInsideTree()) CallDeferred(nameof(ChangeScene));
	}

	private void ChangeScene()
	{
		if (MainMenuScene != null && IsInsideTree()) GetTree().ChangeSceneToPacked(MainMenuScene);
	}
}
