using Godot;

namespace JustCity.Script.Core.Save;

public static partial class Save
{
    public static void SaveField(StringName field, Variant value)
    {
        Core core = Core.Instance;
        if (core?.CurrentSaveData == null) return;
        if (core.IsDebug) GD.Print($"[SAVE | SetField | INFO] {field} was successfully set to {value}");
        core.CurrentSaveData.Set(field, value);
    }

    public static Variant GetField(StringName field)
    {
        Core core = Core.Instance;
        if (core?.CurrentSaveData == null) return default;
        Variant value = core.CurrentSaveData.Get(field);
        if (core.IsDebug) GD.Print($"[SAVE | GetField | INFO] Got {field}: {value}");
        return value;
    }
}
