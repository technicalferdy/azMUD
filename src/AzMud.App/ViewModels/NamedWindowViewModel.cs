using AzMud.App.Output;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// A named output window (cMUD <c>#WINDOW</c>/<c>#WIN</c>, <c>#CAPTURE</c>, MXP <c>&lt;DEST&gt;</c>), created on its first
/// text and shown as a tab of the window pane below the main output. Closing the tab removes it (a later
/// <c>#WIN</c> creates it again, empty).
/// </summary>
public sealed partial class NamedWindowViewModel(string name, int capacity, Action<NamedWindowViewModel> close,
    DisplaySettings? display = null, System.Windows.Input.ICommand? linkCommand = null) : ViewModelBase, AzMud.App.Controls.IOutputMenuProvider
{
    /// <summary>The fonts it is shown with (the session's display settings), unless it has its own (<see cref="FontName"/>).</summary>
    public DisplaySettings Display { get; } = display ?? new DisplaySettings();

    /// <summary>The window's own font (Window Options › Font), or null for the session's output font.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFont))]
    public partial string? FontName { get; set; }

    /// <summary>The window's own font size (Window Options), or 0 for the session's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFontSize))]
    public partial double FontSize { get; set; }

    /// <summary>The font the window's text and command line are in: its own, else the session's.</summary>
    public Avalonia.Media.FontFamily EffectiveFont => FontName is { Length: > 0 } name ? new Avalonia.Media.FontFamily(name) : Display.OutputFont;

    public double EffectiveFontSize => FontSize > 0 ? FontSize : Display.OutputFontSize;

    /// <summary>The session's font changes reach the windows that use it (called once, as the window is set up).</summary>
    internal void FollowDisplay() => Display.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(DisplaySettings.OutputFont)) OnPropertyChanged(nameof(EffectiveFont));
        if (e.PropertyName == nameof(DisplaySettings.OutputFontSize)) OnPropertyChanged(nameof(EffectiveFontSize));
    };

    /// <summary>Runs a clicked link (the session's link handler).</summary>
    public System.Windows.Input.ICommand? LinkCommand { get; } = linkCommand;

    /// <summary>The window name as scripts use it (matched case-insensitively).</summary>
    public string Name { get; } = name;

    public OutputBuffer Output { get; } = new(capacity);

    /// <summary>Where the inline images of its lines come from (the session's).</summary>
    [ObservableProperty] public partial IInlineImageSource? Images { get; set; }

    /// <summary>Web addresses in its text are links (the session's <c>UrlLinks</c> preference).</summary>
    [ObservableProperty] public partial bool DetectUrls { get; set; } = true;

    /// <summary>The window shows a timestamp column (the session's <c>ShowTime</c>, or <c>ShowTimeWindows</c>).</summary>
    [ObservableProperty] public partial bool ShowTimestamps { get; set; }

    /// <summary>The timestamps are the time since the previous line (<c>DeltaTime</c>).</summary>
    [ObservableProperty] public partial bool DeltaTimestamps { get; set; }

    /// <summary>The timestamps' <c>%time</c> format (the session's).</summary>
    [ObservableProperty] public partial string TimestampFormat { get; set; } = AzMud.App.Preferences.PreferenceCatalog.DefaultTimestampFormat;

    /// <summary>#STYLE 3's colour of the timestamps, or null.</summary>
    [ObservableProperty] public partial Avalonia.Media.IBrush? TimestampForeground { get; set; }

    /// <summary>The colour behind selected text (<c>HighlightColor</c>), or null for the theme's.</summary>
    [ObservableProperty] public partial Avalonia.Media.IBrush? SelectionBrush { get; set; }

    /// <summary>The window's text colour (an imported cMUD window's style), or null for the theme's.</summary>
    [ObservableProperty] public partial Avalonia.Media.IBrush? WindowForeground { get; set; }

    /// <summary>The window's background, or null for the theme's.</summary>
    [ObservableProperty] public partial Avalonia.Media.IBrush? WindowBackground { get; set; }

    /// <summary>Hidden by %autohide (its tab is not shown until it is shown again).</summary>
    [ObservableProperty] public partial bool IsHidden { get; set; }

    /// <summary>
    /// The window's text scrolls (cMUD's #MAKEWINDOW <c>scrolling</c>, yes by default); with <c>scrolling=no</c> it has no
    /// scroll bar and shows the newest lines.
    /// </summary>
    [ObservableProperty] public partial bool IsScrolling { get; set; } = true;

    // ------------------------------------------------------------------ cMUD's child-window command line and status bar

    /// <summary>
    /// The window has a command line of its own (cMUD: a capture window has none "by default ... You can change these
    /// options ... by right-clicking the window and selecting Window Options"). Its commands run in the session.
    /// </summary>
    [ObservableProperty] public partial bool HasCommandLine { get; set; }

    /// <summary>The window has a status bar of its own: the session's status bar items and gauges.</summary>
    [ObservableProperty] public partial bool HasStatusBar { get; set; }

    /// <summary>
    /// The session whose gauges the window shows as the vitals strip (big numbers, thin bars, the tick), for the window
    /// named Vitals (the DSLPNP's); null for every other window.
    /// </summary>
    [ObservableProperty] public partial SessionViewModel? Vitals { get; set; }

    /// <summary>Its text is word-wrapped (Window Options; off, long lines scroll sideways).</summary>
    [ObservableProperty] public partial bool WordWrap { get; set; } = true;

    /// <summary>The lines it keeps (Window Options), or 0 for the session's child-window scrollback (<c>MemChild</c>).</summary>
    [ObservableProperty] public partial int ScrollbackLines { get; set; }

    /// <summary>Its timestamps (Window Options): "1" always, "0" never, "" as the session's (<c>ShowTimeWindows</c>).</summary>
    [ObservableProperty] public partial string Timestamps { get; set; } = "";

    /// <summary>Raised when its Window Options are changed (the menu's switches, or the dialog's Save).</summary>
    public event Action<NamedWindowViewModel>? OptionsChanged;

    /// <summary>Opens the Window Options dialog (the session shows it).</summary>
    public Func<NamedWindowViewModel, Task>? EditOptions { get; set; }

    /// <summary>Window Options…: the dialog with all the window's options.</summary>
    [RelayCommand]
    public async Task OpenOptions()
    {
        if (EditOptions is { } edit) await edit(this);
    }

    /// <summary>Opens the font picker for this window (the session shows it).</summary>
    public Func<NamedWindowViewModel, Task>? EditFont { get; set; }

    /// <summary>Font…: the window's own font and size, with a preview.</summary>
    public async Task OpenFont()
    {
        if (EditFont is { } edit) await edit(this);
    }

    /// <summary>The options were changed (the dialog's Save): the session applies and keeps them.</summary>
    internal void RaiseOptionsChanged() => OptionsChanged?.Invoke(this);

    /// <summary>What the window's command line sends to (the session's command processor).</summary>
    public Action<NamedWindowViewModel, string>? Submit { get; set; }

    private CommandInputViewModel? _input;

    /// <summary>The window's own command line, with its own history.</summary>
    public CommandInputViewModel Input => _input ??= new CommandInputViewModel(text => Submit?.Invoke(this, text));

    /// <summary>What the window's status bar shows (the session's status bar), or null.</summary>
    public StatusStripViewModel? Status { get; set; }

    /// <summary>Window Options: shows or hides the command line.</summary>
    [RelayCommand]
    public void ToggleCommandLine()
    {
        HasCommandLine = !HasCommandLine;
        OptionsChanged?.Invoke(this);
    }

    /// <summary>Window Options: shows or hides the status bar.</summary>
    [RelayCommand]
    public void ToggleStatusBar()
    {
        HasStatusBar = !HasStatusBar;
        OptionsChanged?.Invoke(this);
    }

    /// <summary>The window's right-click menu adds its Window Options (the command line and the status bar).</summary>
    public AzMud.App.Controls.OutputMenuContent MenuFor(AzMud.App.Controls.OutputClick? click) => new(
    [
        new AzMud.App.Controls.OutputMenuEntry(HasCommandLine ? "Hide Command Line" : "Show Command Line", ToggleCommandLine,
            ToolTip: "Window Options: a command line of this window's own"),
        new AzMud.App.Controls.OutputMenuEntry(HasStatusBar ? "Hide Status Bar" : "Show Status Bar", ToggleStatusBar,
            ToolTip: "Window Options: the status bar under this window"),
        new AzMud.App.Controls.OutputMenuEntry("Font…", () => _ = OpenFont(),
            ToolTip: "This window's own font and size"),
        new AzMud.App.Controls.OutputMenuEntry("Window Options…", () => _ = OpenOptions(),
            ToolTip: "This window's command line, status bar, scrollback, word wrap and timestamps"),
    ]);

    [RelayCommand]
    private void Close() => close(this);
}
