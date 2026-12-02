using System;
using System.Runtime.CompilerServices;
using Godot;

namespace JustCity.Script.Core.Utils;

public static class Utils
{
    public static string Tr(string text)
    {
        string trText = TranslationServer.Translate(text);
        if (Core.Instance?.IsDebug == true) ExtendedPrint($"Translated: {text} -> {trText}");
        return trText;
    }

    public static void ExtendedPrint(string text, [CallerMemberName] string method = "", [CallerLineNumber] int line = 0, Exception e = null)
    {
        var pt = Core.Instance?.CurrentSaveData?.PlayTime;
        int d = pt?.Days ?? 0;
        int h = pt?.Hours ?? 0;
        int m = pt?.Minutes ?? 0;
        int s = pt?.Seconds ?? 0;
        string error = e == null ? "info" : "error";
        string time = d > 0 ? $"{d}d {h:D2}:{m:D2}:{s:D2}" : $"{h:D2}:{m:D2}:{s:D2}";
        string message = $"{method}:{line} | {time} | {error}: {text}";
        if (e != null) message += $" | {e}";
        GD.Print(message);
    }
}
