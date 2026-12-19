using AzMud.App.Preferences;
using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.Client;
using AzMud.Client.Mxp;
using AzMud.Core.Model;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AzMud.App.ViewModels;

/// <summary>
/// The status bar side of a session tab (cMUD's status bar options): MXP <c>&lt;GAUGE&gt;</c> and <c>&lt;STAT&gt;</c>
/// feeding the status strip (<c>MXPGauges</c>, <c>MXPStatbar</c>, <c>MXPStatus</c>), the status colours, the connection
/// timer (<c>ConnTimer</c>) and tick timer (cMUD's "Show tick timer"), and the four button bars (<c>Toolbar1</c>…
/// <c>Toolbar4</c>, <c>ButtonBarStyle</c>, <c>DefButtonWidth</c>/<c>DefButtonHeight</c>) with the buttons' images, the
/// buttons floating over the output (cMUD's Toolbar 0) and moving buttons while they are unlocked (Layout › Lock Buttons).
/// </summary>
public sealed partial class SessionViewModel
{
    private ClientSession? _statusClient;
    private DateTimeOffset? _connectedAt;
    private bool _mxpGauges = true;
    private bool _mxpStats = true;
    private bool _showConnectionTimer = true;
    private bool _showTickTimer;
    private DateTimeOffset? _gameTickAt; // when the game's next tick comes, from its "Tick: 23" status item
    private ButtonLook _buttonLook = ButtonLook.Default;
    private readonly Dictionary<string, IImage?> _buttonImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The four button bars (cMUD's Toolbar1…Toolbar4); bar 1 holds the buttons that name no bar.</summary>
    public IReadOnlyList<ButtonBarViewModel> ButtonBars { get; } = [new(1), new(2), new(3), new(4)];

    /// <summary>
    /// cMUD's free-floating buttons: "Set the Toolbar number to zero to place buttons over the main MUD window instead of
    /// docked to a button panel" (cMUD 3.06). Drawn over the output, each at its Left and Top.
    /// </summary>
    public ButtonBarViewModel FloatingButtons { get; } = new(0);

    private IEnumerable<ButtonBarViewModel> AllButtonBars => ButtonBars.Append(FloatingButtons);

    /// <summary>How long the session has been connected (h:mm:ss), or "" when it is not shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionTimer))]
    public partial string ConnectionTimerText { get; set; } = "";

    public bool HasConnectionTimer => ConnectionTimerText.Length > 0;

    /// <summary>The seconds to the next tick ("Tick 23"), or "" when the tick timer is off or not shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTickTimer))]
    public partial string TickTimerText { get; set; } = "";

    public bool HasTickTimer => TickTimerText.Length > 0;

    /// <summary>The tick is five seconds or less away (the tick spot lights up).</summary>
    [ObservableProperty] public partial bool TickSoon { get; set; }

    private void InitStatusBar()
    {
        StatusStrip.RunScript = RunScript;
        StatusStrip.LinkCommand = OpenLinkCommand;
        StatusStrip.Window.LinkCommand = OpenLinkCommand;
        _buttonLook = new ButtonLook(0, 0, LoadButtonImage);
        foreach (var bar in AllButtonBars)
        {
            bar.Owner = this;
            bar.MoveButton = MoveButton;
        }
        ApplyButtonLock();
        StatusStrip.TickSeen += seconds =>
        {
            _gameTickAt = Shell.Time.GetUtcNow().AddSeconds(seconds);
            UpdateTimers();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsConnected)) return;
            _connectedAt = IsConnected ? Shell.Time.GetUtcNow() : null;
            if (!IsConnected) _gameTickAt = null;
            TrackPlayTime(IsConnected);
            UpdateTimers();
        };
    }

    // ------------------------------------------------------------------ timers

    /// <summary>Updates the connection and tick timers (every second while a scripted session is open).</summary>
    internal void UpdateTimers()
    {
        ConnectionTimerText = _showConnectionTimer && IsConnected && _connectedAt is { } at ? Elapsed(Shell.Time.GetUtcNow() - at) : "";
        int? left = null;
        if (_showTickTimer && Client?.Scripting?.ZScript is { TickTimerRunning: true } engine) left = engine.TickSecondsLeft;
        else if (IsConnected && _gameTickAt is { } tickAt)
        {
            // The game's tick counts down here between its updates; an item not updated for a while is gone or stuck.
            var seconds = (int)Math.Ceiling((tickAt - Shell.Time.GetUtcNow()).TotalSeconds);
            if (seconds >= -10) left = Math.Max(0, seconds);
            else _gameTickAt = null;
        }
        TickTimerText = left is { } s ? $"Tick {s}" : "";
        TickSoon = left is <= 5;
        UpdatePathRecording(); // a script's #MARK shows the path being recorded too
    }

    private static string Elapsed(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    // ------------------------------------------------------------------ MXP <GAUGE> and <STAT>

    private void AttachStatusBar(ClientMudSession client)
    {
        _statusClient = client.Client;
        _statusClient.MxpTagReceived += OnStatusMxpTag;
        _statusClient.MxpEntityChanged += OnStatusMxpEntity;
        _statusClient.Triggers.IgnoreTriggersChanged += OnIgnoreTriggersChanged;
        OnPropertyChanged(nameof(TriggersEnabled));
    }

    private void DetachStatusBar()
    {
        if (_statusClient is { } c)
        {
            c.MxpTagReceived -= OnStatusMxpTag;
            c.MxpEntityChanged -= OnStatusMxpEntity;
            c.Triggers.IgnoreTriggersChanged -= OnIgnoreTriggersChanged;
        }
        _statusClient = null;
    }

    private void OnStatusMxpTag(object? sender, MxpTagEventArgs tag)
    {
        if (tag.Tag is not ("GAUGE" or "STAT") || sender is not ClientSession client) return;
        OnUiThread(() =>
        {
            var entity = tag["entity"] ?? tag.Attributes.Keys.FirstOrDefault(k => tag[k] is { Length: 0 }) ?? "";
            if (tag.Tag == "GAUGE" && _mxpGauges)
                StatusStrip.SetMxpGauge(entity, tag["max"], tag["caption"], tag["color"], client.MxpEntities);
            else if (tag.Tag == "STAT" && _mxpStats)
                StatusStrip.SetMxpStat(entity, tag["max"], tag["caption"], client.MxpEntities);
        });
    }

    private void OnStatusMxpEntity(object? sender, MxpEntityChange change)
    {
        if (sender is not ClientSession client) return;
        OnUiThread(() => StatusStrip.OnMxpEntity(change.Name, client.MxpEntities));
    }

    /// <summary>#IGNORE (or the menu, or the bolt) turned triggers off or on: the command line's bolt dims or lights again.</summary>
    private void OnIgnoreTriggersChanged(object? sender, EventArgs e) => OnUiThread(() => OnPropertyChanged(nameof(TriggersEnabled)));

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    // ------------------------------------------------------------------ preferences

    /// <summary>The status bar preferences: MXP gauges and stats, MXP in status items, the status colours, the timers.</summary>
    private void ApplyStatusBarPreferences(PreferenceService p, Profile? profile)
    {
        _mxpGauges = p.GetBool("MXPGauges", profile);
        _mxpStats = p.GetBool("MXPStatbar", profile);
        StatusStrip.ClearMxp(gauges: !_mxpGauges, stats: !_mxpStats);
        var allowMxp = p.GetBool("MXPStatus", profile);
        var reparse = StatusStrip.AllowMxp != allowMxp;
        StatusStrip.AllowMxp = allowMxp;
        // cMUD: "the default text and background color for the status window" (the status bar keeps the theme's).
        StatusStrip.Window.Foreground = Brush(p.GetColor("StatusColor", profile));
        StatusStrip.Window.Background = Brush(p.GetColor("StatusBackColor", profile));
        _showConnectionTimer = p.GetBool("ConnTimer", profile);
        _showTickTimer = p.GetBool("ShowTickTimer", profile);
        UpdateTimers();
        if (reparse) ScheduleStatusRefresh();
    }

    /// <summary>The button bar preferences: each bar's edge, docked or fixed, and the size of auto-sized buttons.</summary>
    private void ApplyButtonPreferences(PreferenceService p, Profile? profile)
    {
        var isFixed = p.Get("ButtonBarStyle", profile) == "fixed";
        var rebuild = false;
        for (var i = 0; i < ButtonBars.Count; i++)
        {
            var bar = ButtonBars[i];
            var edge = ButtonBarViewModel.ParseEdge(p.Get($"Toolbar{i + 1}", profile));
            rebuild |= bar.IsVertical != edge is ButtonBarEdge.Left or ButtonBarEdge.Right;
            bar.Edge = edge;
            bar.IsFixed = isFixed;
        }
        var look = _buttonLook with { DefaultWidth = p.GetInt("DefButtonWidth", profile), DefaultHeight = p.GetInt("DefButtonHeight", profile) };
        rebuild |= look != _buttonLook;
        _buttonLook = look;
        if (rebuild) RebuildButtons();
    }

    // ------------------------------------------------------------------ the button bars

    /// <summary>
    /// Builds the four bars from the profile: every enabled button in priority order on the bar its Toolbar option names
    /// (bar 1 when none; not when "Show on session toolbar" is off), and the gauges that name a bar. Gauges that name no
    /// bar stay in the status strip.
    /// </summary>
    private void BuildButtonBars()
    {
        foreach (var b in Buttons) b.Detach();
        Buttons.Clear();
        var bars = ButtonBars.Select(_ => new List<object>()).ToArray();
        var floating = new List<object>();
        var gauges = false;
        if (_session?.Profile is { } profile)
            foreach (var setting in profile.Active<SettingItem>())
                switch (setting)
                {
                    case Gauge or Button { Type: ButtonType.Gauge }:
                        if (ButtonAppearance.BarNumber(setting) is not { } n) break;
                        bars[n - 1].Add(new ButtonBarGaugeViewModel(StatusStrip.BarGauge(setting), ButtonAppearance.IsStacked(setting),
                            ButtonAppearance.IsRightAligned(setting)));
                        gauges = true;
                        break;
                    case Button b:
                        if (ButtonAppearance.Flag(b, "button.showBar") == false) break;
                        var item = new ButtonBarItemViewModel(b, RunScript, ExpandCaption, SetButtonVariable, caption => MenuCaption = caption, _buttonLook,
                            EvaluateButtonValue);
                        Buttons.Add(item);
                        if (ButtonAppearance.IsFloating(b)) floating.Add(item);
                        else bars[(ButtonAppearance.BarNumber(b) ?? 1) - 1].Add(item);
                        break;
                }
        for (var i = 0; i < ButtonBars.Count; i++) ButtonBars[i].SetItems(bars[i]);
        FloatingButtons.SetItems(floating);
        OnPropertyChanged(nameof(HasButtons));
        if (gauges) ScheduleStatusRefresh();
    }

    /// <summary>Layout › Lock Buttons (the shell's, for every tab): off, the buttons are dragged to new places rather than clicked.</summary>
    internal void ApplyButtonLock()
    {
        foreach (var bar in AllButtonBars) bar.IsUnlocked = !Shell.AreButtonsLocked;
    }

    /// <summary>
    /// A button dragged while unlocked was dropped on <paramref name="target"/> (a bar, or the output for bar 0) at
    /// <paramref name="left"/>, <paramref name="top"/>: its Toolbar, Auto Position (off), Left and Top are set in the setting
    /// and saved at once, as cMUD does (a drop is the explicit action; there is no Save to wait for outside the package
    /// editor, which shows the change as made outside it). A button in a loaded package is written back to the package.
    /// </summary>
    internal void MoveButton(ButtonBarItemViewModel item, ButtonBarViewModel target, double left, double top)
    {
        var button = item.Model;
        if ((ButtonAppearance.Toolbar(button) ?? 1) != target.Number) ButtonAppearance.SetToolbar(button, target.Number);
        ButtonAppearance.SetPosition(button, left, top);
        OnSettingsChanged(button);
        var where = target.IsFloating ? "over the output" : $"on button bar {target.Number}";
        StatusText = SaveMovedButton(button) is { } error
            ? $"Button {item.Caption} moved {where}, but it could not be saved: {error}"
            : $"Button {item.Caption} moved {where} ({left:0}, {top:0}).";
    }

    /// <summary>Saves the profile, or the loaded package <paramref name="button"/> is in; the error, or null.</summary>
    private string? SaveMovedButton(Button button)
    {
        for (var c = button.Parent; c is not null; c = c.Parent)
        {
            if (c.GetExtension(PackageLoader.PackageExtension) is null) continue;
            try
            {
                PackageExport.SaveModule(c, new PackageLibrary(), _session?.Profile);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                return ex.Message;
            }
        }
        SaveProfile();
        return null;
    }

    /// <summary>
    /// A button's image (cMUD's Image Name): a file, relative to the session folder or its <c>images</c> folder, with or
    /// without its extension. cMUD's built-in images (the names its image list offers) are not available: none is shown.
    /// </summary>
    private IImage? LoadButtonImage(string name)
    {
        if (_buttonImages.TryGetValue(name, out var cached)) return cached;
        IImage? image = null;
        foreach (var path in ImageCandidates(name))
        {
            if (!File.Exists(path)) continue;
            try { image = new Bitmap(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                image = null;
            }
            break;
        }
        _buttonImages[name] = image;
        return image;
    }

    private IEnumerable<string> ImageCandidates(string name)
    {
        var names = Path.HasExtension(name) ? [name] : new[] { name + ".png", name + ".bmp", name + ".ico", name + ".gif", name };
        foreach (var n in names)
        {
            if (Path.IsPathRooted(n))
            {
                yield return n;
                continue;
            }
            yield return Path.Combine(ProfileDirectory, "images", n);
            yield return Path.Combine(ProfileDirectory, n);
        }
    }

    // ------------------------------------------------------------------ named windows

    /// <summary>A named window's display: the session's selection colour and its timestamps (<c>ShowTimeWindows</c>).</summary>
    private void ApplyWindowDisplay(NamedWindowViewModel window)
    {
        window.ShowTimestamps = window.Timestamps switch { "1" => true, "0" => false, _ => WindowTimestamps }; // its Window Options first
        window.DeltaTimestamps = DeltaTimestamps;
        window.TimestampFormat = TimestampFormat;
        window.TimestampForeground = TimestampForeground;
        window.SelectionBrush = SelectionBrush;
        window.DetectUrls = DetectUrls;
        if (_session?.Profile is { } profile)
        {
            window.WindowForeground = Services.CmudConfigColors.Brush(profile.Options.GetValueOrDefault(Services.CmudConfigColors.WindowForeKey(window.Name)));
            window.WindowBackground = Services.CmudConfigColors.Brush(profile.Options.GetValueOrDefault(Services.CmudConfigColors.WindowBackKey(window.Name)));
        }
    }

    /// <summary>Named windows show timestamps: as the main output, always or never (<c>ShowTimeWindows</c>).</summary>
    private bool WindowTimestamps => _windowTimestamps switch
    {
        "1" => true,
        "0" => false,
        _ => ShowTimestamps,
    };

    private string _windowTimestamps = "main";

    /// <summary>The colour behind selected text (cMUD's <c>HighlightColor</c>), or null for the theme's.</summary>
    [ObservableProperty] public partial IBrush? SelectionBrush { get; set; }

    partial void OnShowTimestampsChanged(bool value) => ApplyNamedWindowDisplay();

    partial void OnDeltaTimestampsChanged(bool value) => ApplyNamedWindowDisplay();

    partial void OnTimestampFormatChanged(string value) => ApplyNamedWindowDisplay();

    partial void OnTimestampForegroundChanged(IBrush? value) => ApplyNamedWindowDisplay();

    partial void OnSelectionBrushChanged(IBrush? value) => ApplyNamedWindowDisplay();

    private void ApplyNamedWindowDisplay()
    {
        foreach (var window in NamedWindows) ApplyWindowDisplay(window);
    }
}
