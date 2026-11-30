using System.Text.Json;
using System.Text.Json.Serialization;

namespace AzMud.App.Docking;

/// <summary>
/// A session tab's saved dock layout (<c>sessions/&lt;session&gt;/layout.json</c>, read and written by LayoutStore.cs): the dock tree of the main window, the
/// floating windows with their positions and sizes, which tools were closed on purpose and where floating tools were
/// when they were closed. Tools are referred to by id (<see cref="ToolIds"/>), so the file does not depend on Dock's
/// types and survives Dock upgrades. Unknown ids are skipped when it is applied.
/// </summary>
public sealed class LayoutState
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>The main window's dock tree.</summary>
    public LayoutNode? Root { get; set; }

    /// <summary>Floating windows.</summary>
    public List<FloatingWindowState> Windows { get; set; } = [];

    /// <summary>Tools the user closed that would otherwise open by themselves (the status strip, the button bar).</summary>
    public List<string> Closed { get; set; } = [];

    /// <summary>The last floating bounds of tools that were floating when they were closed: they reopen floating there.</summary>
    public Dictionary<string, WindowBounds> FloatingWhenClosed { get; set; } = [];

    /// <summary>The name a layout was saved under (Layout › Save Layout As…); null for a session's own layout.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// The session was in a window of its own (torn off the main window's tabs), there; null when it was a tab of the main
    /// window. It opens in that window again when it is opened.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionWindowState? SessionWindow { get; set; }
}

/// <summary>A session's own window: its bounds (screen pixels for the position, DIPs for the size) and whether it was maximised.</summary>
public sealed class SessionWindowState
{
    public WindowBounds Bounds { get; set; } = new();

    /// <summary>"normal" (null) or "maximized".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; set; }
}

/// <summary>A dock of the tree: a split (<see cref="Children"/>), a tool dock or the document dock (<see cref="Items"/>).</summary>
public sealed class LayoutNode
{
    public const string SplitType = "split";
    public const string ToolsType = "tools";
    public const string DocumentsType = "documents";

    /// <summary><see cref="SplitType"/>, <see cref="ToolsType"/> or <see cref="DocumentsType"/>.</summary>
    public string Type { get; set; } = ToolsType;

    public string? Id { get; set; }

    /// <summary>The share of the parent split (null: shared equally).</summary>
    public double? Proportion { get; set; }

    /// <summary>A split's direction: "horizontal" (side by side) or "vertical" (stacked).</summary>
    public string? Orientation { get; set; }

    /// <summary>A tool dock's edge: "left", "right", "top" or "bottom".</summary>
    public string? Alignment { get; set; }

    /// <summary>A split's docks.</summary>
    public List<LayoutNode>? Children { get; set; }

    /// <summary>The tools (or documents) of a dock, in tab order.</summary>
    public List<LayoutItem>? Items { get; set; }

    /// <summary>The id of the selected tab.</summary>
    public string? Active { get; set; }
}

/// <summary>A tool in a dock; <see cref="Pinned"/> tools are auto-hidden at that edge of the window.</summary>
public sealed class LayoutItem
{
    public string Id { get; set; } = "";

    /// <summary>A named window's name as scripts created it (the id is lower-case).</summary>
    public string? Name { get; set; }

    /// <summary>"left", "right", "top" or "bottom" when the tool is pinned (auto-hidden); null when shown in its dock.</summary>
    public string? Pinned { get; set; }
}

/// <summary>
/// A floating window: its bounds (screen pixels for the position, DIPs for the size, and whether it stays on top) and its
/// dock tree.
/// </summary>
public sealed class FloatingWindowState
{
    public WindowBounds Bounds { get; set; } = new();

    /// <summary>"normal" or "maximized".</summary>
    public string? State { get; set; }

    public LayoutNode? Root { get; set; }
}

public sealed class WindowBounds
{
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public double Width { get; set; } = double.NaN;
    public double Height { get; set; } = double.NaN;

    /// <summary>
    /// The window stays on top of azMUD's other windows (cMUD's Stay on Top). Kept with the bounds, so a tool that was pinned
    /// on top floats on top again when it is floated again, reopened or restored.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StayOnTop { get; set; }

    /// <summary>How opaque the window is (cMUD's Transparency, 0.2–1); null when it is opaque.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Opacity { get; set; }

    [JsonIgnore]
    public bool HasPosition => double.IsFinite(X) && double.IsFinite(Y);

    [JsonIgnore]
    public bool HasSize => double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;
}

public static class LayoutSerializer
{
    public static string Serialize(LayoutState layout) => JsonSerializer.Serialize(layout, LayoutJsonContext.Default.LayoutState);

    /// <summary>The layout in <paramref name="json"/>, or null when it is not a layout this version understands.</summary>
    public static LayoutState? Deserialize(string json)
    {
        try
        {
            var layout = JsonSerializer.Deserialize(json, LayoutJsonContext.Default.LayoutState);
            return layout is { Version: > 0 and <= LayoutState.CurrentVersion } ? layout : null;
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: ignoring an unreadable layout: {ex.Message}");
            return null;
        }
    }
}

/// <summary>Source-generated serializer metadata for the layout files (the published app is trimmed).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LayoutState))]
internal sealed partial class LayoutJsonContext : JsonSerializerContext;
