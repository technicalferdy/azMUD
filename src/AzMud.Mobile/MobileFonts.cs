using Avalonia.Media;

namespace AzMud.Mobile;

/// <summary>
/// The monospaced fonts of the output, the windows and the command line: MUD maps, tables and status windows only line
/// up in one. iPads have Courier New and Menlo; Android devices have none of those, but every one has the system's
/// "monospace" (Droid Sans Mono, or Roboto Mono or Noto Sans Mono on newer ones). A font the device lacks (a desktop
/// session's Consolas, say) falls through this list to one it has, never to a proportional font.
/// </summary>
public static class MobileFonts
{
    /// <summary>The font sessions start with: Courier New on the iPad (and the Mac preview), the system's monospace on Android.</summary>
    public static string Default => OperatingSystem.IsAndroid() ? "monospace" : "Courier New";

    /// <summary>What is tried after the chosen font, in order.</summary>
    public const string Fallback = "Courier New, Menlo, Roboto Mono, Noto Sans Mono, Droid Sans Mono, Consolas, DejaVu Sans Mono, monospace";

    /// <summary>The monospaced fonts listed first in Prefs (those the device has).</summary>
    public static readonly string[] Monospaced =
    [
        "monospace", "Courier New", "Menlo", "Courier", "Monaco", "Andale Mono", "SF Mono", "Roboto Mono", "Noto Sans Mono",
        "Droid Sans Mono", "Cutive Mono", "Consolas", "DejaVu Sans Mono", "Fira Code", "JetBrains Mono",
    ];

    /// <summary><paramref name="name"/>, then <see cref="Fallback"/>.</summary>
    public static FontFamily Family(string? name) =>
        new(string.IsNullOrWhiteSpace(name) ? $"{Default}, {Fallback}" : $"{name}, {Fallback}");
}
