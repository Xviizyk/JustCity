using Godot;

namespace JustCity.Script.Core.Save;

[GlobalClass]
public partial class Version : Resource
{
    [ExportGroup("Version data")]
    [Export] public int Major = 0;
    [Export] public int Minor = 0;
    [Export] public int Patch = 0;
    [Export] public string Type = "unknown";

    public Version(int major, int minor, int patch, string type = "")
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Type = type;
    }

    public Version() {}

    public static Version GetProjectVersion()
    {
        string info = ProjectSettings.GetSetting("application/config/version", "0.0.0-unknown").AsString();

        string[] statusParts = info.Split(['-'], 2);
        
        string versionNumbers = statusParts[0];
        string status = statusParts.Length > 1 ? statusParts[1] : "";

        string[] numbers = versionNumbers.Split('.');
        
        int major = 0;
        int minor = 0;
        int patch = 0;
        
        if (numbers.Length > 0) _ = int.TryParse(numbers[0], out major);
        if (numbers.Length > 1) _ = int.TryParse(numbers[1], out minor);
        if (numbers.Length > 2) _ = int.TryParse(numbers[2], out patch);

        return new Version(major, minor, patch, status);
    }

    public override string ToString()
    {
        string result = $"{Major}.{Minor}.{Patch}";
        if (!string.IsNullOrEmpty(Type) && Type != "unknown")
        {
            result += $"-{Type}";
        }
        return result;
    }
}