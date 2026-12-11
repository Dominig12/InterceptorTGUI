namespace Interceptor.Core;

/// <summary>Versioned, reversible textual patches. Unknown templates are never rewritten.</summary>
public static class CachePatch
{
    private const string Start = "/* INTERCEPTOR_TGUI_EXPORTER_BEGIN */";
    private const string End = "/* INTERCEPTOR_TGUI_EXPORTER_END */";
    private const string HookStart = "/* INTERCEPTOR_TGUI_HOOK_BEGIN */";
    private const string HookEnd = "/* INTERCEPTOR_TGUI_HOOK_END */";
    private const string Modern = "window.__recordIncomingTguiMessage__ = function (message) {";
    private const string Legacy = "var message = Byond.parseJson(rawMessage);";

    public static bool TryRemove(string input, out string clean)
    {
        clean = input;
        foreach (var (begin, end) in new[] { (Start, End), (HookStart, HookEnd) })
        {
            var a = clean.IndexOf(begin, StringComparison.Ordinal);
            var b = clean.IndexOf(end, StringComparison.Ordinal);
            if (a == -1 && b == -1) continue;
            if (a < 0 || b < a ||
                clean.IndexOf(begin, a + begin.Length, StringComparison.Ordinal) >= 0 ||
                clean.IndexOf(end, b + end.Length, StringComparison.Ordinal) >= 0)
            { clean = input; return false; }
            clean = clean.Remove(a, b + end.Length - a);
        }
        return true;
    }

    public static bool TryPatch(string input, string exporter, out string result, out string profile)
    {
        result = input;
        profile = "unsupported";
        if (!TryRemove(input, out var clean)) return false;
        // The script must be trusted embedded code; HTML terminators would break the template.
        if (exporter.Contains("</script", StringComparison.OrdinalIgnoreCase)) return false;
        var marker = Unique(clean, Modern) ? Modern : Unique(clean, Legacy) ? Legacy : null;
        if (marker is null) return false;
        profile = marker == Modern ? "bluemoon-516" : "legacy";
        var hook = HookStart +
            "try { window.__interceptorTguiObserve(message); } catch (_) {}" + HookEnd;
        var block = Start + "\n" + exporter + "\n" + End;
        // Modern declaration is in script top-level; legacy declaration may run on every update.
        // The exporter guards against repeated initialization.
        result = clean.Replace(marker, marker == Modern
            ? block + marker + hook
            : marker + block + hook, StringComparison.Ordinal);
        return true;
    }

    private static bool Unique(string input, string marker)
    {
        var i = input.IndexOf(marker, StringComparison.Ordinal);
        return i >= 0 && input.IndexOf(marker, i + marker.Length, StringComparison.Ordinal) < 0;
    }
}
