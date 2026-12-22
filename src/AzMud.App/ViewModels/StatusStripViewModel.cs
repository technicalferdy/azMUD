using System.Collections.ObjectModel;
using System.Globalization;
using AzMud.Client.Ansi;
using AzMud.Core.Model;
using AzMud.Core.Text;
using AzMud.ZScript.Runtime;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// The script status strip under the output (cMUD's status bar): status items (<see cref="StatusBarItem"/>,
/// <c>#STATUS</c>, MXP <c>&lt;STAT&gt;</c>) in their colours, with MXP links, and gauges (<see cref="Gauge"/>,
/// <c>#GAUGE</c>, gauge buttons, MXP <c>&lt;GAUGE&gt;</c>, GMCP) that run their command when clicked. The status window
/// (<c>#STWIN</c>) is <see cref="Window"/>.
/// </summary>
/// <remarks>
/// <see cref="Refresh"/> re-evaluates every enabled setting (the owner calls it when variables change and on a timer).
/// Items and gauges set only through <see cref="SetItem"/>/<see cref="UpdateGauge"/> (no setting of that id) keep their
/// last value. An expression that fails is not evaluated again until it changes, so a broken gauge reports its error
/// once rather than on every refresh. Gauges that name a button bar (<c>button.panel</c>, <c>button.toolbar</c>) are
/// drawn on that bar instead (<see cref="BarGauge"/>).
/// </remarks>
public sealed class StatusStripViewModel : ViewModelBase
{
    /// <summary>The prefix of the ids of MXP gauges and stats (<c>mxp:hp</c>).</summary>
    public const string MxpPrefix = "mxp:";

    private readonly HashSet<string> _broken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MxpBinding> _mxp = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GaugeViewModel> _barGauges = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<StatusItemViewModel> Items { get; } = [];

    public ObservableCollection<GaugeViewModel> Gauges { get; } = [];

    /// <summary>The status window (#STWIN).</summary>
    public StatusWindowViewModel Window { get; } = new();

    public bool HasContent => Items.Count > 0 || Gauges.Count > 0;

    /// <summary>Number of refreshes so far (diagnostics, tests).</summary>
    public int RefreshCount { get; private set; }

    /// <summary>Runs a clicked gauge's command (the session's scripts).</summary>
    public Action<string, ScriptLanguage>? RunScript { get; set; }

    /// <summary>Runs a clicked MXP link of a status item (the session's link handler).</summary>
    public System.Windows.Input.ICommand? LinkCommand { get; set; }

    /// <summary>MXP tags in status items are interpreted (cMUD's <c>MXPStatus</c>); off, they are shown as text.</summary>
    public bool AllowMxp { get; set; } = true;

    public void Clear()
    {
        Items.Clear();
        Gauges.Clear();
        _broken.Clear();
        _mxp.Clear();
        _barGauges.Clear();
        Window.Clear();
        OnPropertyChanged(nameof(HasContent));
    }

    /// <summary>
    /// Sets the text of a status item (<c>IClientUi.SetStatusItem</c>); "" is the default item. The engine's status
    /// window text (id <c>stwin</c>) goes to <see cref="Window"/> when no setting defines it.
    /// </summary>
    public void SetItem(string id, string text)
    {
        if (string.Equals(id, StatusWindowId, StringComparison.OrdinalIgnoreCase))
        {
            if (!Window.FromSettings) Window.SetText(text, AllowMxp);
            return;
        }
        var item = FindItem(id);
        if (item is null)
        {
            Items.Add(item = new StatusItemViewModel(id, this));
            OnPropertyChanged(nameof(HasContent));
        }
        item.SetText(text, AllowMxp);
    }

    /// <summary>
    /// A status item that is only the game's tick ("Tick: 23", DSLPNP's TickBar) gives the seconds to the next tick; the
    /// status bar shows it in its own place, and the item is kept off the strip.
    /// </summary>
    public event Action<int>? TickSeen;

    internal void OnTick(int seconds) => TickSeen?.Invoke(seconds);

    /// <summary>The status item id the engine uses for the status window's joined text (<c>#STWIN</c>).</summary>
    public const string StatusWindowId = "stwin";

    /// <summary>Updates a gauge (<c>IClientUi.UpdateGauge</c>), creating it if needed.</summary>
    public void UpdateGauge(string id, string caption, double value, double max, string? color)
    {
        var gauge = FindGauge(id);
        if (gauge is null)
        {
            Gauges.Add(gauge = new GaugeViewModel(id, this));
            OnPropertyChanged(nameof(HasContent));
        }
        gauge.Set(caption, value, max, ParseColor(color) ?? GaugeViewModel.DefaultColor, null);
    }

    // ------------------------------------------------------------------ MXP <GAUGE> and <STAT>

    /// <summary>
    /// MXP <c>&lt;GAUGE entity Max=entity Caption=text Color=color&gt;</c>: a gauge that follows the MUD's entities (cMUD's
    /// Automatic Gauges, <c>MXPGauges</c>). A second tag for the same entity changes it.
    /// </summary>
    public void SetMxpGauge(string entity, string? maxEntity, string? caption, string? color, IReadOnlyDictionary<string, string> entities)
    {
        if (entity.Trim().Length == 0) return;
        var binding = new MxpBinding(entity.Trim(), NullIfBlank(maxEntity), NullIfBlank(caption), NullIfBlank(color), IsGauge: true);
        _mxp[MxpPrefix + "gauge:" + binding.Entity] = binding;
        ApplyMxp(binding, entities);
    }

    /// <summary>MXP <c>&lt;STAT entity Max=entity Caption=text&gt;</c>: a status item showing the entities (<c>MXPStatbar</c>).</summary>
    public void SetMxpStat(string entity, string? maxEntity, string? caption, IReadOnlyDictionary<string, string> entities)
    {
        if (entity.Trim().Length == 0) return;
        var binding = new MxpBinding(entity.Trim(), NullIfBlank(maxEntity), NullIfBlank(caption), null, IsGauge: false);
        _mxp[MxpPrefix + "stat:" + binding.Entity] = binding;
        ApplyMxp(binding, entities);
    }

    /// <summary>An MXP entity changed: the gauges and stats that show it follow.</summary>
    public void OnMxpEntity(string name, IReadOnlyDictionary<string, string> entities)
    {
        foreach (var binding in _mxp.Values)
            if (string.Equals(binding.Entity, name, StringComparison.OrdinalIgnoreCase) || string.Equals(binding.Max, name, StringComparison.OrdinalIgnoreCase))
                ApplyMxp(binding, entities);
    }

    /// <summary>Removes the MXP gauges (<paramref name="gauges"/>) or stats (preference switched off, new connection).</summary>
    public void ClearMxp(bool gauges, bool stats)
    {
        foreach (var (key, binding) in _mxp.ToList())
        {
            if (binding.IsGauge ? !gauges : !stats) continue;
            _mxp.Remove(key);
            if (binding.IsGauge && FindGauge(MxpPrefix + binding.Entity) is { } g) Gauges.Remove(g);
            if (!binding.IsGauge && FindItem(MxpPrefix + binding.Entity) is { } i) Items.Remove(i);
        }
        OnPropertyChanged(nameof(HasContent));
    }

    private void ApplyMxp(MxpBinding b, IReadOnlyDictionary<string, string> entities)
    {
        string? Entity(string? name) => name is not null && entities.TryGetValue(name, out var v) ? v : null;
        var value = Entity(b.Entity);
        var max = Entity(b.Max);
        var caption = b.Caption ?? b.Entity;
        var id = MxpPrefix + b.Entity;
        if (b.IsGauge)
        {
            var gauge = FindGauge(id);
            if (gauge is null)
            {
                Gauges.Add(gauge = new GaugeViewModel(id, this));
                OnPropertyChanged(nameof(HasContent));
            }
            gauge.Set(caption, Number(value) ?? 0, Number(max) is { } m && m > 0 ? m : 100, ParseColor(b.Color) ?? GaugeViewModel.DefaultColor, null);
            return;
        }
        var text = max is null ? $"{caption}: {value ?? ""}" : $"{caption}: {value ?? ""}/{max}";
        var item = FindItem(id);
        if (item is null)
        {
            Items.Add(item = new StatusItemViewModel(id, this));
            OnPropertyChanged(nameof(HasContent));
        }
        item.SetText(text, allowMxp: false);
    }

    private sealed record MxpBinding(string Entity, string? Max, string? Caption, string? Color, bool IsGauge);

    // ------------------------------------------------------------------ the profile's settings

    /// <summary>
    /// Re-evaluates the profile's enabled status items, status window items and gauges. <paramref name="expand"/>
    /// renders a status expression (<c>HP: @hp</c>), <paramref name="evaluate"/> a gauge expression; both return null on failure.
    /// </summary>
    public void Refresh(Profile profile, Func<string, string?> expand, Func<string, string?> evaluate)
    {
        RefreshCount++;
        var itemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windowLines = new List<string>();
        var anyWindowItem = false;
        foreach (var setting in profile.Active<StatusBarItem>())
        {
            var inWindow = IsStatusWindowItem(setting);
            anyWindowItem |= inWindow;
            var inBar = inWindow ? setting.GetExtension("status.showInBar") is "1" or "true" : setting.GetExtension("status.showInBar") is not ("0" or "false");
            string? text = null;
            if (inWindow)
            {
                text = Run(expand, setting.Expression);
                if (text is not null) windowLines.Add(text);
            }
            if (!inBar || !itemIds.Add(setting.Name)) continue;
            var item = FindItem(setting.Name);
            if (item is null) Items.Add(item = new StatusItemViewModel(setting.Name, this));
            item.FromSetting = true;
            if ((text ?? Run(expand, setting.Expression)) is { } shown) item.SetText(shown, AllowMxp);
        }
        foreach (var setting in profile.Active<StatusBarItem>().Where(s => !IsStatusWindowItem(s) && s.GetExtension("status.showInWin") is "1" or "true"))
            if (Run(expand, setting.Expression) is { } text)
            {
                windowLines.Add(text);
                anyWindowItem = true;
            }
        foreach (var stale in Items.Where(i => i.FromSetting && !itemIds.Contains(i.Id)).ToList()) Items.Remove(stale);
        if (anyWindowItem) Window.SetText(string.Join("\n", windowLines), AllowMxp);
        else if (Window.FromSettings) Window.SetText("", AllowMxp); // #STW off, or the items went
        Window.FromSettings = anyWindowItem;

        var gaugeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in GaugeDefinitions(profile))
        {
            if (definition.Bar is not null)
            {
                // On a button bar: evaluated here, drawn by the bar.
                if (!_barGauges.TryGetValue(definition.Key, out var barGauge)) _barGauges[definition.Key] = barGauge = new GaugeViewModel(definition.Id, this);
                Evaluate(barGauge, definition, expand, evaluate);
                continue;
            }
            if (!gaugeIds.Add(definition.Id)) continue;
            var gauge = FindGauge(definition.Id);
            if (gauge is null) Gauges.Add(gauge = new GaugeViewModel(definition.Id, this));
            gauge.FromSetting = true;
            Evaluate(gauge, definition, expand, evaluate);
        }
        foreach (var stale in Gauges.Where(g => g.FromSetting && !gaugeIds.Contains(g.Id)).ToList()) Gauges.Remove(stale);
        OnPropertyChanged(nameof(HasContent));
    }

    /// <summary>The gauge of a setting drawn on a button bar (evaluated by <see cref="Refresh"/>), created when first asked for.</summary>
    public GaugeViewModel BarGauge(SettingItem setting)
    {
        var definition = GaugeDefinition.From(setting)!;
        if (!_barGauges.TryGetValue(definition.Key, out var gauge)) _barGauges[definition.Key] = gauge = new GaugeViewModel(definition.Id, this);
        gauge.Apply(definition);
        return gauge;
    }

    /// <summary>The enabled gauges of a profile: <see cref="Gauge"/> settings and gauge buttons (<c>#BUTTON … Gauge</c>).</summary>
    internal static IEnumerable<GaugeDefinition> GaugeDefinitions(Profile profile)
    {
        var all = profile.All<SettingItem>().Where(s => s is Gauge or Button { Type: ButtonType.Gauge } && s.IsEffectivelyEnabled)
            .Select((s, i) => (s, i)).OrderBy(t => t.s.Priority).ThenBy(t => t.i).Select(t => t.s);
        foreach (var setting in all)
            if (GaugeDefinition.From(setting) is { } d) yield return d;
    }

    private void Evaluate(GaugeViewModel gauge, GaugeDefinition d, Func<string, string?> expand, Func<string, string?> evaluate)
    {
        gauge.Apply(d);
        var value = Number(Run(evaluate, d.Value)) ?? gauge.Value;
        var max = Number(Run(evaluate, d.Max)) is { } m && m > 0 ? m : 100;
        var low = d.Low is { Length: > 0 } lowExpr ? Number(Run(evaluate, lowExpr)) : null;
        var color = ParseColor(d.Color) ?? GaugeViewModel.DefaultColor;
        if (low is { } l && value <= l) color = ParseColor(d.LowColor) ?? GaugeViewModel.LowColor;
        // Captions may refer to variables and functions (HP @hp, %proper(@target)).
        var caption = d.Caption.IndexOfAny(['@', '%', '$']) >= 0 ? expand(d.Caption) ?? d.Caption : d.Caption;
        gauge.Set(caption, value, max, color, ParseColor(d.BackColor));
    }

    /// <summary>A #STWIN item: named "stwin", or created by #STWIN with an id (<c>status.window</c>), or shown only in the window.</summary>
    internal static bool IsStatusWindowItem(StatusBarItem item) =>
        string.Equals(item.Name, StatusWindowId, StringComparison.OrdinalIgnoreCase) || item.GetExtension("status.window") == "1";

    private string? Run(Func<string, string?> f, string expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || _broken.Contains(expression)) return null;
        var result = f(expression);
        if (result is null) _broken.Add(expression);
        return result;
    }

    private GaugeViewModel? FindGauge(string id) =>
        Gauges.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));

    private StatusItemViewModel? FindItem(string id) =>
        Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>
    /// A cMUD colour: an HTML colour name (also Delphi's <c>clRed</c>), <c>#rrggbb</c>, a zMUD colour number 0..15 or
    /// name with <c>high</c>, or a Delphi TColor (BGR) number. <c>None</c> and empty are no colour.
    /// </summary>
    public static Color? ParseColor(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        spec = spec.Trim();
        if (spec.Equals("none", StringComparison.OrdinalIgnoreCase) || spec.Equals("clNone", StringComparison.OrdinalIgnoreCase)) return null;
        if (int.TryParse(spec, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 15)
            return Color.FromRgb((byte)n, (byte)(n >> 8), (byte)(n >> 16));
        if (spec.Length > 2 && spec.StartsWith("cl", StringComparison.OrdinalIgnoreCase) && char.IsUpper(spec[2])) spec = DelphiColor(spec[2..]);
        // Names are HTML colour names, as %colorname and #STYLE take them (red is #FF0000); zMUD's numbers and
        // "high red" follow the ANSI palette.
        if (!int.TryParse(spec, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) && AzMud.Client.Mxp.MxpColors.TryParse(spec, out var html) && !html.IsDefault)
            return Color.FromRgb(html.R, html.G, html.B);
        if (CmudColors.TryParse(spec, AnsiPalette.ZMud, out RgbColor rgb) && !rgb.IsDefault) return Color.FromRgb(rgb.R, rgb.G, rgb.B);
        return Color.TryParse(spec, out var c) ? c : null;
    }

    /// <summary>Delphi's colour names that are not HTML names (<c>clMoneyGreen</c>, <c>clMedGray</c>...).</summary>
    private static string DelphiColor(string name) => name.ToLowerInvariant() switch
    {
        "moneygreen" => "#C0DCC0",
        "skyblue" => "#A6CAF0",
        "cream" => "#FFFBF0",
        "medgray" => "#A0A0A4",
        "ltgray" => "#C0C0C0",
        "dkgray" => "#808080",
        _ => name,
    };
}

/// <summary>What a gauge setting shows (a <see cref="Gauge"/>, or a button of type Gauge).</summary>
internal sealed record GaugeDefinition(string Key, string Id, string Caption, string Value, string Max, string? Low, string? Color, string? LowColor,
    string? BackColor, string? TextColor, string? Command, ScriptLanguage Language, int? Bar, string? Hint, double Width, double Height)
{
    public static GaugeDefinition? From(SettingItem setting)
    {
        var bar = ButtonAppearance.BarNumber(setting);
        var (width, height) = ButtonAppearance.FixedSize(setting);
        switch (setting)
        {
            case Gauge g:
                return new GaugeDefinition(g.Id, g.Name.Length > 0 ? g.Name : g.Caption, g.Caption, g.ValueExpression, g.MaxExpression, g.LowExpression,
                    g.Color, g.GetExtension("gauge.lowColor"), g.GetExtension("gauge.backColor"), g.GetExtension("button.textColor"),
                    g.GetExtension("gauge.command"), ScriptLanguage.ZScript, bar, g.GetExtension("button.hint"), width, height);
            case Button { Type: ButtonType.Gauge } b:
                // #BUTTON's Button-Kind "Gauge|normal colour|low colour|max|low"; the value is the Value expression and the
                // background the Off-color.
                var kind = (b.GetExtension("button.kind") ?? "").Split('|');
                string? Part(int i) => i < kind.Length && kind[i].Trim().Length > 0 ? kind[i].Trim() : null;
                return new GaugeDefinition(b.Id, b.Name.Length > 0 ? b.Name : b.Caption, b.Caption, b.GetExtension("button.value") ?? "", Part(2) ?? b.GetExtension("gauge.max") ?? "",
                    Part(3) ?? b.GetExtension("gauge.low"), Part(0) ?? b.GetExtension("button.color"), Part(1) ?? b.GetExtension("gauge.lowColor"),
                    b.GetExtension("button.offColor") ?? b.GetExtension("gauge.backColor"), b.GetExtension("button.textColor"),
                    b.Script.Length > 0 ? b.Script : null, b.Language, bar, b.ToolTip, width, height);
            default:
                return null;
        }
    }
}

/// <summary>One status-bar item of the strip, in its colours (ANSI and MXP), with clickable MXP links.</summary>
public sealed partial class StatusItemViewModel(string id, StatusStripViewModel? owner = null) : ViewModelBase
{
    public string Id { get; } = id;

    /// <summary>Backed by a <see cref="StatusBarItem"/> setting (removed with it).</summary>
    internal bool FromSetting { get; set; }

    /// <summary>The plain text (tooltips, tests).</summary>
    [ObservableProperty] public partial string Text { get; set; } = "";

    /// <summary>The styled text shown.</summary>
    [ObservableProperty] public partial StyledLine Line { get; set; } = new();

    /// <summary>The item is only the tick ("Tick: 23"): the status bar shows it in its own place instead.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    public partial bool IsTick { get; set; }

    /// <summary>Shown on the strip (everything but the tick).</summary>
    public bool IsShown => !IsTick;

    private static readonly System.Text.RegularExpressions.Regex TickOnly =
        new(@"^\W*tick\s*:?\s*(\d+)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Runs a clicked link of the item.</summary>
    public System.Windows.Input.ICommand? LinkCommand => owner?.LinkCommand;

    internal void SetText(string text, bool allowMxp)
    {
        var line = StatusText.Parse(OneLine(text), allowMxp);
        Line = line;
        Text = line.Text;
        var tick = TickOnly.Match(line.Text.Trim());
        IsTick = tick.Success;
        if (tick.Success && int.TryParse(tick.Groups[1].Value, out var seconds)) owner?.OnTick(seconds);
    }

    private static string OneLine(string text) => text.Replace("\r\n", "  ").Replace('\r', ' ').Replace('\n', ' ');
}

/// <summary>Status text: ANSI colours (<c>%ansi</c>) and, when allowed, MXP tags (<c>&lt;color&gt;</c>, <c>&lt;send&gt;</c>).</summary>
internal static class StatusText
{
    private const char NoTag = '​';

    public static StyledLine Parse(string text, bool allowMxp)
    {
        if (allowMxp || text.IndexOf('<') < 0) return DisplayText.ToLine(text);
        // MXP off: the tags stay text (a zero-width mark keeps the parser from reading them, then goes).
        var line = DisplayText.ToLine(text.Replace("<", "<" + NoTag));
        foreach (var run in line.Runs) run.Text = run.Text.Replace(NoTag.ToString(), "");
        return line;
    }

    public static List<StyledLine> ParseLines(string text, bool allowMxp) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => Parse(l, allowMxp)).ToList();
}

/// <summary>
/// The status window (cMUD's <c>#STWIN</c>): several lines of status items, with <c>%cr</c> line breaks, <c>%ansi</c>
/// colours and MXP. A dock tool (at the right by default) shown while it has something to show.
/// </summary>
public sealed partial class StatusWindowViewModel : ViewModelBase
{
    private string _text = "";

    public ObservableCollection<StyledLine> Lines { get; } = [];

    /// <summary>The Affects look (shared with the phone): spells, fighting, language and Level Up from GMCP; the lines are its fallback.</summary>
    public AzMud.Mobile.Affects.AffectsTracker Affects { get; } = new();

    public bool HasContent => Lines.Any(l => l.Length > 0);

    /// <summary>The window's lines come from the profile's status window items (not the engine's joined text).</summary>
    internal bool FromSettings { get; set; }

    /// <summary>Runs a clicked MXP link.</summary>
    [ObservableProperty] public partial System.Windows.Input.ICommand? LinkCommand { get; set; }

    /// <summary>The window's text colour (cMUD's <c>StatusColor</c>), or null for the theme's.</summary>
    [ObservableProperty] public partial IBrush? Foreground { get; set; }

    /// <summary>The window's background (<c>StatusBackColor</c>), or null for the theme's.</summary>
    [ObservableProperty] public partial IBrush? Background { get; set; }

    /// <summary>The window's font (cMUD's <c>StatusFontName</c>), or null for the output's.</summary>
    [ObservableProperty] public partial FontFamily? Font { get; set; }

    /// <summary>The window's font size (<c>StatusFontSize</c>), or null for the output's.</summary>
    [ObservableProperty] public partial double? FontSize { get; set; }

    /// <summary>The whole text, lines joined with new lines (tests, the window's tooltip).</summary>
    public string Text => _text;

    public void SetText(string text, bool allowMxp)
    {
        if (text == _text && Lines.Count > 0) return;
        _text = text;
        var had = HasContent;
        Lines.Clear();
        if (text.Length > 0)
            foreach (var line in StatusText.ParseLines(text, allowMxp)) Lines.Add(line);
        OnPropertyChanged(nameof(Text));
        if (had != HasContent) OnPropertyChanged(nameof(HasContent));
    }

    public void Clear()
    {
        FromSettings = false;
        SetText("", true);
    }
}

/// <summary>One gauge: a bar filled to <see cref="Value"/>/<see cref="Maximum"/> with a caption; a click runs its command.</summary>
public sealed partial class GaugeViewModel(string id, StatusStripViewModel? owner = null) : ViewModelBase
{
    public static readonly Color DefaultColor = Color.FromRgb(0x2E, 0xA0, 0x43);
    public static readonly Color LowColor = Color.FromRgb(0xD0, 0x3B, 0x3B);
    public static readonly Color DefaultBackColor = Color.FromRgb(0x3A, 0x3A, 0x3A);

    /// <summary>Width of the bar in the strip.</summary>
    public const double BarWidth = 140;

    public string Id { get; } = id;

    internal bool FromSetting { get; set; }

    [ObservableProperty] public partial string Caption { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillWidth), nameof(Text))]
    public partial double Value { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillWidth), nameof(Text))]
    public partial double Maximum { get; set; } = 100;

    [ObservableProperty] public partial IBrush Fill { get; set; } = new SolidColorBrush(DefaultColor);

    [ObservableProperty] public partial IBrush Back { get; set; } = new SolidColorBrush(DefaultBackColor);

    /// <summary>The caption's colour (the button's text colour), or null for the theme's.</summary>
    [ObservableProperty] public partial IBrush? CaptionBrush { get; set; }

    /// <summary>The gauge's width: the button's when it is not auto-sized, else <see cref="BarWidth"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillWidth))]
    public partial double Width { get; set; } = BarWidth;

    /// <summary>The gauge's height, or NaN for the strip's.</summary>
    [ObservableProperty] public partial double Height { get; set; } = double.NaN;

    /// <summary>The command a click runs (the gauge button's script), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommand), nameof(ToolTip))]
    public partial string? Command { get; set; }

    public ScriptLanguage Language { get; private set; }

    /// <summary>The gauge's hint, or null for its value text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    public partial string? Hint { get; set; }

    public bool HasCommand => !string.IsNullOrWhiteSpace(Command);

    public string ToolTip => Hint is { Length: > 0 } hint ? hint : Text;

    public double FillWidth => Maximum <= 0 ? 0 : Width * Math.Clamp(Value / Maximum, 0, 1);

    public string Text => string.Create(CultureInfo.InvariantCulture, $"{Caption} {Value:0.##}/{Maximum:0.##}").Trim();

    /// <summary>A click (cMUD: "you can click on a gauge to execute a script, just like with a button").</summary>
    [RelayCommand]
    private void Click()
    {
        if (HasCommand) owner?.RunScript?.Invoke(Command!, Language);
    }

    internal void Apply(GaugeDefinition d)
    {
        Command = d.Command;
        Language = d.Language;
        Hint = d.Hint;
        Width = d.Width > 0 ? d.Width : BarWidth;
        Height = d.Height > 0 ? d.Height : double.NaN;
        var text = StatusStripViewModel.ParseColor(d.TextColor);
        CaptionBrush = text is { } t ? new SolidColorBrush(t) : null;
    }

    internal void Set(string caption, double value, double max, Color color, Color? back)
    {
        Caption = caption;
        Value = value;
        Maximum = max > 0 ? max : 100;
        if (Fill is not SolidColorBrush f || f.Color != color) Fill = new SolidColorBrush(color);
        var b = back ?? DefaultBackColor;
        if (Back is not SolidColorBrush bb || bb.Color != b) Back = new SolidColorBrush(b);
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(ToolTip));
    }
}
