using Godot;
using JustCity.Script.Core;
using JustCity.Script.Core.Save;
using System;

namespace JustCity.Script.Level.Interface;

public partial class Interface : CanvasLayer
{
    [ExportGroup("Nodes")]
    [Export] public Label BalanceLabel;

    [ExportGroup("Settings")]
    [Export] public float BalanceRefreshTimeout = 0.25f;
    [Export] public float BalanceAnimationSpeed = 6f;

    private double _balanceRefreshTimer = 0.0;
    private double _targetBalance = 0.0;
    private double _displayedBalance = 0.0;
    private double _lastRendered = double.MinValue;
    private bool _initialized = false;

    public override void _Ready()
    {
        SaveData save = this.CurrentSaveData();
        if (save != null)
        {
            _targetBalance = save.Balance;
            _displayedBalance = save.Balance;
        }
        _initialized = true;
    }

    public override void _Process(double delta)
    {
        double step = Mathf.Max(0.01f, BalanceRefreshTimeout);
        _balanceRefreshTimer += delta;
        if (_balanceRefreshTimer >= step)
        {
            _balanceRefreshTimer -= step;
            var save = this.CurrentSaveData();
            if (save != null) _targetBalance = save.Balance;
        }
        if (!_initialized)
        {
            _initialized = true;
            _displayedBalance = _targetBalance;
        }
        double diff = _targetBalance - _displayedBalance;
        if (Mathf.Abs(diff) > 0.01)
        {
            double t = 1.0 - Mathf.Exp(-BalanceAnimationSpeed * delta);
            _displayedBalance += diff * t;
            if (Mathf.Abs(_targetBalance - _displayedBalance) < 0.5) _displayedBalance = _targetBalance;
        }
        else _displayedBalance = _targetBalance;

        double display = Math.Round(_displayedBalance) + 0.0;
        if (display != _lastRendered)
        {
            _lastRendered = display;
            BalanceLabel?.Text = display.ToString("0");
        }
    }
}
