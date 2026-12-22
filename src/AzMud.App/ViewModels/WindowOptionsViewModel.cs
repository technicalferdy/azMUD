using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// cMUD's Window Options for a capture window (#WIN, #CAPTURE, MXP &lt;DEST&gt;; "right-clicking the window and selecting
/// Window Options"): its own command line and status bar, how many lines it keeps (cMUD's child-window scrollback,
/// <c>MemChild</c>, unless the window has its own), word wrap, timestamps, and a font and size of its own. A draft:
/// nothing changes until Save.
/// </summary>
public sealed partial class WindowOptionsViewModel : ViewModelBase
{
    /// <summary>The timestamp choices: the session's (<c>ShowTimeWindows</c>), always, never.</summary>
    public static IReadOnlyList<string> TimestampChoices { get; } = ["As the session's windows", "Always", "Never"];

    public WindowOptionsViewModel(NamedWindowViewModel window, int sessionScrollback)
    {
        Window = window;
        SessionScrollback = sessionScrollback;
        HasCommandLine = window.HasCommandLine;
        HasStatusBar = window.HasStatusBar;
        WordWrap = window.WordWrap;
        OwnScrollback = window.ScrollbackLines > 0;
        ScrollbackLines = window.ScrollbackLines > 0 ? window.ScrollbackLines : sessionScrollback;
        TimestampIndex = window.Timestamps switch { "1" => 1, "0" => 2, _ => 0 };
        SessionFont = window.Display.OutputFont.Name;
        SessionFontSize = window.Display.OutputFontSize;
        Fonts = [SameFont, .. SystemFonts()];
        Font = window.FontName is { Length: > 0 } own ? own : SameFont;
        FontSize = window.FontSize > 0 ? window.FontSize : 0;
    }

    /// <summary>The computer's fonts by name (none where there is no font system, as in tests).</summary>
    internal static IReadOnlyList<string> SystemFonts()
    {
        try { return Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>The first choice of the font list: the session's output font.</summary>
    public const string SameFont = "Same as the output";

    /// <summary>The font choices: <see cref="SameFont"/>, then the computer's fonts.</summary>
    public IReadOnlyList<string> Fonts { get; }

    /// <summary>The session's output font and size (Preferences › Fonts), for the hints.</summary>
    public string SessionFont { get; }

    public double SessionFontSize { get; }

    /// <summary>The window's font (<see cref="SameFont"/>: the session's).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontHint))]
    public partial string Font { get; set; } = SameFont;

    /// <summary>The window's font size (0: the session's).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontHint))]
    public partial double FontSize { get; set; }

    public string FontHint
    {
        get
        {
            var font = Font == SameFont ? $"the output's font ({SessionFont})" : Font;
            var size = FontSize > 0 ? $"{FontSize:0.#} pt" : $"the output's size ({SessionFontSize:0.#} pt)";
            return $"Shown in {font}, {size}. Size 0 keeps the output's.";
        }
    }

    /// <summary>The window the options are for.</summary>
    public NamedWindowViewModel Window { get; }

    public string Title => $"Window Options — {Window.Name}";

    /// <summary>The session's scrollback for capture windows (<c>MemChild</c>).</summary>
    public int SessionScrollback { get; }

    [ObservableProperty] public partial bool HasCommandLine { get; set; }

    [ObservableProperty] public partial bool HasStatusBar { get; set; }

    [ObservableProperty] public partial bool WordWrap { get; set; }

    /// <summary>The window keeps its own number of lines (off: the session's <c>MemChild</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScrollbackHint))]
    public partial bool OwnScrollback { get; set; }

    /// <summary>The lines it keeps when <see cref="OwnScrollback"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScrollbackHint))]
    public partial int ScrollbackLines { get; set; }

    /// <summary>0 the session's, 1 always, 2 never (<see cref="TimestampChoices"/>).</summary>
    [ObservableProperty] public partial int TimestampIndex { get; set; }

    public string ScrollbackHint => OwnScrollback
        ? $"Keeps the last {Math.Max(MinScrollback, ScrollbackLines):N0} lines."
        : $"Keeps as many lines as the session's capture windows ({SessionScrollback:N0}, Preferences › Session › Scrollback).";

    /// <summary>The fewest lines a window keeps.</summary>
    public const int MinScrollback = 100; // the output buffer's least

    /// <summary>The most lines a window keeps.</summary>
    public const int MaxScrollback = 1_000_000;

    /// <summary>Save was pressed: the window and the profile have the options.</summary>
    public bool Saved { get; private set; }

    /// <summary>Raised by Save and Cancel (the dialog closes).</summary>
    public event EventHandler? CloseRequested;

    [RelayCommand]
    private void Save()
    {
        Window.HasCommandLine = HasCommandLine;
        Window.HasStatusBar = HasStatusBar;
        Window.WordWrap = WordWrap;
        Window.ScrollbackLines = OwnScrollback ? Math.Clamp(ScrollbackLines, MinScrollback, MaxScrollback) : 0;
        Window.Timestamps = TimestampIndex switch { 1 => "1", 2 => "0", _ => "" };
        Window.FontName = Font == SameFont || string.IsNullOrWhiteSpace(Font) ? null : Font;
        Window.FontSize = FontSize > 0 ? Math.Clamp(FontSize, 6, 72) : 0;
        Saved = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
