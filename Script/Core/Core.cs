#nullable enable

using System.Linq;
using System.Text;
using Godot;
using JustCity.Script.Core.Save;
using JustCity.Script.Core.Utils;

namespace JustCity.Script.Core;

public partial class Core : Node
{
    [ExportGroup("Save System")]
    [Export] public bool IsDebug;
    [Export] public string SaveDir = "saves/save.svmew";
    [Export] public string ConfigDir = "config/config.cfgmew";
    [Export] public double AutosaveInterval = 60.0;

    [ExportGroup("Cursor")]
    [Export] public string CursorFolder = "res://Resources/Textures/Cursor/";
    [Export] public string MinimalisticCursorTextureDir = "MinimalisticCursor.png";
    [Export] public string DefaultCursorTextureDir = "DefaultCursor.png";

    public ConfigData CurrentConfigData = null!;
    public SaveData CurrentSaveData = null!;
    public Version? LoadedVersion { get; private set; }

    private Resource _defaultCursorTexture = null!;
    private Resource _minimalisticCursorTexture = null!;

    public static Core Instance { get; private set; } = null!;

    private double secondTimer = 0.0;
    private double autosaveTimer = 0.0;

    public override void _EnterTree()
    {
        Instance = this;

        _defaultCursorTexture = ResourceLoader.Load(CursorFolder + DefaultCursorTextureDir);
        _minimalisticCursorTexture = ResourceLoader.Load(CursorFolder + MinimalisticCursorTextureDir);

        string[] args = OS.GetCmdlineArgs();
        if (args.Contains("_debug") || args.Contains("__DEBUG")) IsDebug = true;

        if (IsDebug) GD.Print("Game is in debug mode");

        GetPlayerData();
        ChangeCursor((int)CurrentConfigData.CurrentCursor);
    }

    public override void _ExitTree()
    {
        SaveNow();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) SaveNow();
    }

    public override void _Process(double delta)
    {
        secondTimer += delta;

        while (secondTimer >= 1.0)
        {
            CurrentSaveData.PlayTime.UpdateTime();
            secondTimer -= 1.0;
        }

        if (AutosaveInterval > 0.0)
        {
            autosaveTimer += delta;
            if (autosaveTimer >= AutosaveInterval)
            {
                autosaveTimer = 0.0;
                SaveNow();
            }
        }
    }

    public void SaveNow()
    {
        if (CurrentSaveData == null || CurrentConfigData == null) return;
        CurrentSaveData.Version = Version.GetProjectVersion();
        TrySave(ConfigDir, CurrentConfigData);
        TrySave(SaveDir, CurrentSaveData);
    }

    private void GetPlayerData()
    {
        CurrentConfigData = LoadResource(ConfigDir, () => new ConfigData(), "config");
        CurrentSaveData = LoadResource(SaveDir, () => new SaveData(), "save");
        LoadedVersion = CurrentSaveData.Version;
    }

    private static T LoadResource<T>(string path, System.Func<T> create, string label) where T : Resource
    {
        T instance = create();
        try
        {
            byte[]? bytes = FileUtils.Load(path);
            if (bytes != null) ReflectSave.FillFromJson(instance, Encoding.UTF8.GetString(bytes));
        }
        catch (System.Exception e)
        {
            GD.PushWarning($"Failed to load {label}: {e.Message}");
            BackupBroken(path);
            instance = create();
        }
        return instance;
    }

    private static void BackupBroken(string path)
    {
        try
        {
            FileUtils.Move(path, path + ".bak", true);
        }
        catch (System.Exception e)
        {
            GD.PushWarning($"Failed to back up {path}: {e.Message}");
        }
    }

    private static void TrySave(string path, Resource data)
    {
        try
        {
            FileUtils.Save(path, Encoding.UTF8.GetBytes(ReflectSave.ToJson(data)));
        }
        catch (System.Exception e)
        {
            GD.PushError($"Failed to save {path}: {e.Message}");
        }
    }

    public void ChangeCursor(int type)
    {
        switch (type)
        {
            case 1:
                Input.SetCustomMouseCursor(_minimalisticCursorTexture);
                CurrentConfigData.CurrentCursor = ConfigData.CursorType.Minimalistic;
                break;
            case 2:
                Input.SetCustomMouseCursor(null);
                CurrentConfigData.CurrentCursor = ConfigData.CursorType.User;
                break;
            case 0:
            default:
                Input.SetCustomMouseCursor(_defaultCursorTexture);
                CurrentConfigData.CurrentCursor = ConfigData.CursorType.Default;
                break;
        }
    }
}