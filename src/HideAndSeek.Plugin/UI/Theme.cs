using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace HideAndSeek.Plugin.UI;

/// <summary>
/// Dark (default) and light palettes. Status colours always come with a text label so nothing relies on colour alone;
/// colourblind mode swaps green/red for blue/orange.
/// </summary>
public static class Theme
{
    public static PluginSettings? Settings { get; set; }

    private static bool Light => Settings?.Theme == UiTheme.Light;
    private static bool Cb => Settings?.ColorblindMode == true;

    public static Vector4 Bg => Light ? new(0.95f, 0.94f, 0.92f, 1f) : new(0.12f, 0.12f, 0.13f, 1f);
    public static Vector4 Panel => Light ? new(0.88f, 0.87f, 0.85f, 1f) : new(0.06f, 0.06f, 0.07f, 1f);
    public static Vector4 PanelHover => Light ? new(0.82f, 0.81f, 0.79f, 1f) : new(0.20f, 0.20f, 0.22f, 1f);
    public static Vector4 Border => Light ? new(0.70f, 0.70f, 0.70f, 1f) : new(0.30f, 0.30f, 0.32f, 1f);
    public static Vector4 Text => Light ? new(0.10f, 0.10f, 0.12f, 1f) : new(0.93f, 0.93f, 0.93f, 1f);
    public static Vector4 Dim => Light ? new(0.38f, 0.38f, 0.42f, 1f) : new(0.62f, 0.62f, 0.65f, 1f);
    public static Vector4 Good => Cb ? new(0.35f, 0.65f, 1f, 1f) : new(0.20f, 0.78f, 0.42f, 1f);
    public static Vector4 Bad => Cb ? new(1f, 0.55f, 0.10f, 1f) : new(0.92f, 0.36f, 0.36f, 1f);
    public static Vector4 Chaos => new(0.96f, 0.60f, 0.20f, 1f);
    public static Vector4 ChaosBar => new(0.92f, 0.66f, 0.28f, 1f);
    public static Vector4 Accent => Settings?.KittyTheme == false ? new(0.45f, 0.65f, 0.95f, 1f) : new(0.95f, 0.62f, 0.78f, 1f);
    public static Vector4 PillGreenBg => Cb ? new(0.10f, 0.25f, 0.45f, 1f) : new(0.10f, 0.32f, 0.18f, 1f);

    private const int Colors = 14;

    public static void Push()
    {
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Bg);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Panel);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, PanelHover);
        ImGui.PushStyleColor(ImGuiCol.Border, Border);
        ImGui.PushStyleColor(ImGuiCol.Text, Text);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Dim);
        ImGui.PushStyleColor(ImGuiCol.Button, PanelHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Border);
        ImGui.PushStyleColor(ImGuiCol.Header, PanelHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Border);
        ImGui.PushStyleColor(ImGuiCol.Tab, Panel);
        ImGui.PushStyleColor(ImGuiCol.TabActive, PanelHover);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, Good);
    }

    public static void Pop() => ImGui.PopStyleColor(Colors);

    public static void Dimmed(string text) => ImGui.TextColored(Dim, text);

    public static void Help(string tooltip)
    {
        ImGui.SameLine();
        ImGui.TextColored(Dim, "(?)");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
    }

    public static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    public static string Clock(long ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static void Bar(float fraction, Vector4 color, float height = 6f)
    {
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, color);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Light ? new Vector4(0.8f, 0.8f, 0.8f, 1f) : new Vector4(0.22f, 0.22f, 0.24f, 1f));
        ImGui.ProgressBar(Math.Clamp(fraction, 0, 1), new Vector2(-1, height), "");
        ImGui.PopStyleColor(2);
    }

    public static void CenteredText(string text, Vector4? color = null)
    {
        var width = ImGui.CalcTextSize(text).X;
        var avail = ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (avail - width) / 2));
        if (color is { } c) ImGui.TextColored(c, text);
        else ImGui.TextUnformatted(text);
    }

    public static void RightAlignedText(string text, Vector4 color)
    {
        var width = ImGui.CalcTextSize(text).X;
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - width);
        ImGui.TextColored(color, text);
    }
}

/// <summary>
/// Localization-ready lookup. English text is the key; translations come from an optional
/// <c>loc/&lt;language&gt;.json</c> file next to the plugin config. Missing entries fall back to English.
/// </summary>
public static class Loc
{
    private static Dictionary<string, string> table = new();

    public static void Load(string directory, string language)
    {
        var path = Path.Combine(directory, "loc", language + ".json");
        if (!File.Exists(path)) return;
        try { table = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new(); }
        catch (Exception) { table = new(); }
    }

    public static string T(string english) => table.TryGetValue(english, out var t) && t.Length > 0 ? t : english;
}
