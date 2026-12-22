using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Mobile.Sessions;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// Prefs: the session's text (font, size), word wrap, command line, logging, bell and notifications and anti-spam,
/// applied as they are changed (see <see cref="SessionPreferences"/>; the desktop app's Preferences › Styles and Session
/// pages have the same settings). Laid out like the package editor: a list of sections, each with a line saying how it
/// is set, and a section's settings on their own page with switches. From <see cref="PhoneSettingsEditorView.SplitWidth"/>
/// wide (a tablet's floating window) the list and the section sit side by side; narrower (a phone) a page at a time.
/// </summary>
internal sealed class PreferencesView : UserControl
{
    private static readonly string[] LogFormats = ["Plain text", "Text with ANSI colour codes", "HTML page with the colours"];

    private readonly SessionPreferences _prefs;
    private readonly Action _changed;
    private readonly ComboBox _font, _logFormat;
    private readonly NumericUpDown _size, _wrapColumn, _spamLimit, _spamLength;
    private readonly StackPanel _themeRows;
    private readonly SwitchRow _wordWrap, _autoWrap, _autoClear, _logTimestamps, _logOnConnect, _notify, _notifyChime, _playBell;
    private readonly TextBox _notifyPatterns, _spamCommand;
    private readonly TextBlock _notifyProblem, _sample;
    private bool _loading;

    // ---- the pages
    private readonly List<Section> _sections;
    private readonly StackPanel _sectionRows = new();
    private readonly Grid _pages = new();
    private readonly Border _listHost;
    private readonly Grid _sectionPage;
    private readonly TextBlock _sectionTitle;
    private readonly ScrollViewer _sectionScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _backButton, _doneButton;
    private Section? _open;
    private bool _split;

    /// <summary>A section: its name, a line saying how it is set, and its settings.</summary>
    private sealed record Section(string Name, Func<string> Summary, Control Page, Action? Opening = null);

    /// <summary>The session's windows and their own fonts (Window fonts): their names, a window's font and size, and setting them.</summary>
    internal sealed record WindowFonts(Func<IReadOnlyList<string>> Names, Func<string, (string? Font, double Size)> Get, Action<string, string?, double> Set);

    private readonly WindowFonts? _windowFonts;
    private readonly StackPanel _windowFontRows = new() { Spacing = 14 };

    /// <param name="changed">A setting changed: apply them all (and save the session).</param>
    /// <param name="close">Done.</param>
    public PreferencesView(SessionPreferences prefs, Action changed, Action close, WindowFonts? windowFonts = null)
    {
        _prefs = prefs;
        _changed = changed;
        _windowFonts = windowFonts;

        // ---- Text
        _font = new ComboBox
        {
            ItemsSource = FontNames(prefs.FontName),
            ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock { Text = name == "monospace" ? "monospace (the system's)" : name, FontFamily = MobileFonts.Family(name) }),
            HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 420, MinHeight = 44,
        };
        _font.SelectionChanged += (_, _) => Changed();
        _size = Number(8, 32, 1);
        _sample = new TextBlock
        {
            Text = "You are hungry.  (808/808hp) |NESW|  0123456789",
            Background = AppTheme.OutputBackground, Foreground = AppTheme.OutputText, Padding = new Thickness(10, 8), TextWrapping = TextWrapping.Wrap,
        };

        // ---- Word wrap
        _wordWrap = Toggle("Word wrap");
        _autoWrap = Toggle("Wrap at the window's width");
        _wrapColumn = Number(20, 1000, 1);

        // ---- Command line
        _autoClear = Toggle("Clear the command line after sending");

        // ---- Logging
        _logFormat = new ComboBox { ItemsSource = LogFormats, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        _logFormat.SelectionChanged += (_, _) => Changed();
        _logTimestamps = Toggle("Start each line with its time");
        _logOnConnect = Toggle("Start a log whenever the session connects");

        // ---- Bell and notifications
        _notify = Toggle("Notify me of tells while azMUD is in the background");
        _notify.Toggled += () =>
        {
            if (_notify.IsOn) Notifications.Platform?.RequestPermission();
        };
        _playBell = Toggle("Play the MUD's bell while azMUD is in front");
        _notifyChime = Toggle("Only when the MUD sends its chime with the line");
        _notifyPatterns = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 90, FontFamily = OutputView.Mono,
            CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
        };
        NoAutoCorrect(_notifyPatterns);
        _notifyPatterns.TextChanged += (_, _) => Changed();
        _notifyProblem = new TextBlock { FontSize = 12, Foreground = AppTheme.Warning, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        // ---- Anti-spam
        _spamLimit = Number(0, 1000, 1);
        _spamLength = Number(0, 1000, 1);
        _spamCommand = new TextBox
        {
            PlaceholderText = "e.g. look", FontFamily = OutputView.Mono, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
        };
        NoAutoCorrect(_spamCommand);
        _spamCommand.TextChanged += (_, _) => Changed();

        _themeRows = new StackPanel { Spacing = 8 };
        _sections =
        [
            new("Theme", () => AppTheme.Current.Name,
                Page(Note("The app's colours, for every session, applied at once and kept. The game's own colours stay as they are."), _themeRows)),
            new("Text", () => $"{FontLabel(_prefs.FontName)} · {_prefs.FontSize:0} pt",
                Page(Row("Font", _font), Row("Size", _size), Block(PhoneSettingsEditorView.Caption("SAMPLE"), _sample))),
            new("Window fonts", () => WindowFontsSummary(),
                Page(Note("Each window can have a font and size of its own. \"Same as the output\" follows the Text section's font; size 0 its size."), _windowFontRows),
                FillWindowFonts),
            new("Word wrap", () => !_prefs.WordWrap ? "Off" : _prefs.AutoWrap ? "At the window's width" : $"At column {_prefs.WrapColumn}",
                Page(_wordWrap, _autoWrap, Row("Wrap column", _wrapColumn), Note("Scripts can change wrapping for the session with #WRAP."))),
            new("Command line", () => _prefs.AutoClear ? "Cleared after sending" : "The last command stays, selected",
                Page(_autoClear, Note("Off (cMUD's way): the last command stays there, selected: typing replaces it, Return sends it again."))),
            new("Logging", () => LogFormats[Math.Clamp((int)_prefs.LogFormat, 0, LogFormats.Length - 1)] + (_prefs.LogOnConnect ? " · on connect" : ""),
                Page(Row("Format", _logFormat), _logTimestamps, _logOnConnect,
                    Note(OperatingSystem.IsAndroid()
                        ? "More › Start Log and Stop Log. Logs are kept in the app's own storage; More › Save Log As… puts a copy where you choose (Downloads, Drive…)."
                        : "More › Start Log and Stop Log. Logs are kept in Files › On My iPad › azMUD › sessions › (session) › logs; More › Save Log As… puts a copy anywhere else (iCloud Drive, AirDrop…)."))),
            new("Bell and notifications", () => (_prefs.NotifyTells ? "Tells notify" : "No notifications") + (_prefs.PlayBell ? " · bell on" : ""),
                Page(_playBell, _notify, _notifyChime,
                    Row("Lines to notify of (one regular expression per line; ^\\S+ tells you is \"<anyone> tells you\")", _notifyPatterns),
                    _notifyProblem,
                    Note("Each match comes as a notification with the system's chime. azMUD has to keep running in the background for this: turn on Windows › Keep Connection Alive in Background (iOS suspends other apps and their connections soon after they leave the screen)."))),
            new("Anti-spam", () => _prefs.SpamLimit <= 0 ? "Off" : $"After {_prefs.SpamLimit} repeats: {(_prefs.SpamCommand.Length > 0 ? _prefs.SpamCommand : "(no command)")}",
                Page(Note("When the same command is sent many times in a row, some MUDs disconnect you. Anti-spam sends another command in between."),
                    Row("Repeats before it steps in (0: off)", _spamLimit), Row("Ignore commands shorter than", _spamLength), Row("Command to send in between", _spamCommand))),
        ];

        // ---- the list page
        _doneButton = PhoneSettingsEditorView.TextButton("Done", close);
        var listBar = PhoneSettingsEditorView.Bar(new Border { Width = 8 }, PhoneSettingsEditorView.Title("Preferences"), _doneButton);
        var listPage = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(listBar, 0);
        var listScroll = new ScrollViewer { Content = _sectionRows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(listScroll, 1);
        listPage.Children.Add(listBar);
        listPage.Children.Add(listScroll);
        _listHost = new Border { Child = listPage, BorderBrush = AppTheme.Line };

        // ---- a section's page
        _backButton = PhoneSettingsEditorView.IconButton(Icons.ChevronLeft, "Back to Preferences", () => OpenSection(null));
        _sectionTitle = PhoneSettingsEditorView.Title("");
        var sectionBar = PhoneSettingsEditorView.Bar(_backButton, _sectionTitle, new Border { Width = 8 });
        _sectionPage = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(sectionBar, 0);
        Grid.SetRow(_sectionScroll, 1);
        _sectionPage.Children.Add(sectionBar);
        _sectionPage.Children.Add(_sectionScroll);

        _pages.Children.Add(_listHost);
        _pages.Children.Add(_sectionPage);
        Content = new Panel { Background = AppTheme.Background, Children = { _pages } };
        SizeChanged += (_, e) =>
        {
            var split = e.NewSize.Width >= PhoneSettingsEditorView.SplitWidth;
            if (split == _split) return;
            _split = split;
            // Side by side, a section is always open (the first, to start with).
            if (_split && _open is null) _open = _sections[0];
            Arrange();
        };
        Load();
        RefreshThemes();
        Arrange();
    }

    /// <summary>The theme list: a swatch, the name, a tick on the one in use. A tap changes the whole app at once.</summary>
    private void RefreshThemes()
    {
        _themeRows.Children.Clear();
        foreach (var theme in AzMud.App.Themes.NamedThemes.All)
        {
            var target = theme;
            var chosen = ReferenceEquals(theme, AppTheme.Current);
            Border Stripe(Color color) => new() { Width = 14, Background = new SolidColorBrush(color) };
            var swatch = new Border
            {
                CornerRadius = new CornerRadius(8), ClipToBounds = true, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
                Width = 58, Height = 40, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Stripe(theme.Background), Stripe(theme.KeyMain), Stripe(theme.Accent), Stripe(theme.Text) },
                },
            };
            var tick = new TextBlock { Text = chosen ? "✓" : "", FontSize = 18, Foreground = AppTheme.AccentText, VerticalAlignment = VerticalAlignment.Center };
            var line = new DockPanel();
            DockPanel.SetDock(swatch, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(tick, Avalonia.Controls.Dock.Right);
            line.Children.Add(swatch);
            line.Children.Add(tick);
            line.Children.Add(new TextBlock { Text = theme.Name, FontSize = 16, FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center });
            var row = new Button
            {
                Content = line, MinHeight = 56, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
                BorderBrush = chosen ? AppTheme.Accent : AppTheme.Line, Background = chosen ? AppTheme.KeyMain : Brushes.Transparent,
            };
            row.Click += (_, _) =>
            {
                AppTheme.Apply(target.Id);
                RefreshThemes();
                RefreshRows();
            };
            _themeRows.Children.Add(row);
        }
    }

    /// <summary>Shows or hides Done (a floating window has its own close button).</summary>
    public void SetDoneVisible(bool visible) => _doneButton.IsVisible = visible;

    private void OpenSection(Section? section)
    {
        section?.Opening?.Invoke();
        _open = section ?? (_split ? _open : null);
        if (_open is not null)
        {
            _sectionTitle.Text = _open.Name;
            _sectionScroll.Content = _open.Page;
            _sectionScroll.Offset = default;
        }
        Arrange();
    }

    private void Arrange()
    {
        if (_open is not null && !ReferenceEquals(_sectionScroll.Content, _open.Page))
        {
            _sectionTitle.Text = _open.Name;
            _sectionScroll.Content = _open.Page;
        }
        _pages.ColumnDefinitions = _split ? new ColumnDefinitions("320,*") : new ColumnDefinitions("*");
        Grid.SetColumn(_listHost, 0);
        Grid.SetColumn(_sectionPage, _split ? 1 : 0);
        _listHost.BorderThickness = new Thickness(0, 0, _split ? 1 : 0, 0);
        _listHost.IsVisible = _split || _open is null;
        _sectionPage.IsVisible = _open is not null;
        _backButton.IsVisible = !_split;
        RefreshRows();
    }

    /// <summary>The list of sections, each with how it is set now (the open one marked, side by side).</summary>
    private void RefreshRows()
    {
        _sectionRows.Children.Clear();
        foreach (var section in _sections)
        {
            var target = section;
            var arrow = new PathIcon { Data = Icons.ChevronRight, Width = 16, Height = 16, Foreground = AppTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
            var lines = new StackPanel
            {
                Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = section.Name, FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = section.Summary(), FontSize = 13, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            var content = new DockPanel();
            DockPanel.SetDock(arrow, Avalonia.Controls.Dock.Right);
            content.Children.Add(arrow);
            content.Children.Add(lines);
            var row = new Button
            {
                Content = content, MinHeight = 62, Padding = new Thickness(16, 8, 12, 8), CornerRadius = new CornerRadius(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 0, 0, 1),
                Background = _split && ReferenceEquals(section, _open) ? AppTheme.KeyMain : Brushes.Transparent,
            };
            row.Click += (_, _) => OpenSection(target);
            _sectionRows.Children.Add(row);
        }
    }

    private void Load()
    {
        _loading = true;
        _font.SelectedItem = _prefs.FontName;
        _size.Value = (decimal)_prefs.FontSize;
        _wordWrap.IsOn = _prefs.WordWrap;
        _autoWrap.IsOn = _prefs.AutoWrap;
        _wrapColumn.Value = _prefs.WrapColumn;
        _autoClear.IsOn = _prefs.AutoClear;
        _logFormat.SelectedIndex = (int)_prefs.LogFormat;
        _logTimestamps.IsOn = _prefs.LogTimestamps;
        _logOnConnect.IsOn = _prefs.LogOnConnect;
        _notify.IsOn = _prefs.NotifyTells;
        _notifyPatterns.Text = _prefs.NotifyPatterns;
        _notifyChime.IsOn = _prefs.NotifyNeedsChime;
        _playBell.IsOn = _prefs.PlayBell;
        _spamLimit.Value = _prefs.SpamLimit;
        _spamLength.Value = _prefs.SpamMinLength;
        _spamCommand.Text = _prefs.SpamCommand;
        _loading = false;
        UpdateControls();
    }

    private void Changed()
    {
        if (_loading) return;
        if (_font.SelectedItem is string font) _prefs.FontName = font;
        if (_size.Value is { } size) _prefs.FontSize = (double)size;
        _prefs.WordWrap = _wordWrap.IsOn;
        _prefs.AutoWrap = _autoWrap.IsOn;
        if (_wrapColumn.Value is { } column) _prefs.WrapColumn = (int)column;
        _prefs.AutoClear = _autoClear.IsOn;
        if (_logFormat.SelectedIndex >= 0) _prefs.LogFormat = (AzMud.Client.Logging.LogFormat)_logFormat.SelectedIndex;
        _prefs.LogTimestamps = _logTimestamps.IsOn;
        _prefs.LogOnConnect = _logOnConnect.IsOn;
        _prefs.NotifyTells = _notify.IsOn;
        _prefs.NotifyPatterns = _notifyPatterns.Text ?? "";
        _prefs.NotifyNeedsChime = _notifyChime.IsOn;
        _prefs.PlayBell = _playBell.IsOn;
        Notifications.Compile(_prefs.NotifyPatterns, out var invalid);
        _notifyProblem.Text = invalid.Count == 0 ? "" : "Not valid, so not used: " + string.Join(", ", invalid);
        _notifyProblem.IsVisible = invalid.Count > 0;
        if (_spamLimit.Value is { } limit) _prefs.SpamLimit = (int)limit;
        if (_spamLength.Value is { } length) _prefs.SpamMinLength = (int)length;
        _prefs.SpamCommand = _spamCommand.Text ?? "";
        UpdateControls();
        RefreshRows();
        _changed();
    }

    private void UpdateControls()
    {
        _autoWrap.IsEnabled = _wordWrap.IsOn;
        _notifyPatterns.IsEnabled = _notifyChime.IsEnabled = _notify.IsOn;
        _wrapColumn.IsEnabled = _wordWrap.IsOn && !_autoWrap.IsOn;
        _sample.FontFamily = MobileFonts.Family(_prefs.FontName);
        _sample.FontSize = _prefs.FontSize;
    }

    private SwitchRow Toggle(string label)
    {
        var row = new SwitchRow(label);
        row.Toggled += Changed;
        return row;
    }

    private NumericUpDown Number(int min, int max, int step)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, FormatString = "0", MinWidth = 130, MinHeight = 44 };
        box.ValueChanged += (_, _) => Changed();
        return box;
    }

    private static string FontLabel(string name) => name == "monospace" ? "System monospace" : name;

    private const string SameFont = "Same as the output";

    private string WindowFontsSummary()
    {
        if (_windowFonts is null) return "Not available here";
        var own = _windowFonts.Names().Count(n => _windowFonts.Get(n) is { } f && (f.Font is { Length: > 0 } || f.Size > 0));
        return own == 0 ? "All as the output" : $"{own} window{(own == 1 ? "" : "s")} with their own";
    }

    /// <summary>The Window fonts page: a font and a size for each of the session's windows (made again as it opens).</summary>
    private void FillWindowFonts()
    {
        _windowFontRows.Children.Clear();
        if (_windowFonts is null) return;
        var names = _windowFonts.Names();
        if (names.Count == 0)
        {
            _windowFontRows.Children.Add(Note("This session has no windows yet: they appear here once the game opens them."));
            return;
        }
        foreach (var name in names)
        {
            var (font, size) = _windowFonts.Get(name);
            var fonts = new List<string> { SameFont };
            fonts.AddRange(FontNames(font is { Length: > 0 } ? font : _prefs.FontName));
            var picker = new ComboBox
            {
                ItemsSource = fonts,
                SelectedItem = font is { Length: > 0 } ? fonts.FirstOrDefault(f => string.Equals(f, font, StringComparison.OrdinalIgnoreCase)) ?? SameFont : SameFont,
                ItemTemplate = new FuncDataTemplate<string>((n, _) => new TextBlock
                {
                    Text = n == SameFont ? $"{SameFont} ({FontLabel(_prefs.FontName)})" : n == "monospace" ? "monospace (the system's)" : n ?? "",
                    FontFamily = string.IsNullOrWhiteSpace(n) || n == SameFont ? MobileFonts.Family(_prefs.FontName) : MobileFonts.Family(n),
                }),
                HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 420, MinHeight = 44,
            };
            var sizeBox = new NumericUpDown { Minimum = 0, Maximum = 32, Increment = 1, FormatString = "0", MinWidth = 130, MinHeight = 44, Value = (decimal)size };
            var sample = new TextBlock
            {
                Text = "You are hungry.  0123456789", Background = AppTheme.OutputBackground, Foreground = AppTheme.OutputText,
                Padding = new Thickness(10, 6), TextWrapping = TextWrapping.Wrap,
            };
            void Show()
            {
                var picked = picker.SelectedItem as string;
                sample.FontFamily = MobileFonts.Family(picked is null || picked == SameFont ? _prefs.FontName : picked);
                sample.FontSize = sizeBox.Value is { } v && v > 0 ? (double)v : _prefs.FontSize;
            }
            void Save()
            {
                var picked = picker.SelectedItem as string;
                _windowFonts.Set(name, picked is null || picked == SameFont ? null : picked, sizeBox.Value is { } v && v > 0 ? (double)v : 0);
                Show();
            }
            picker.SelectionChanged += (_, _) => Save();
            sizeBox.ValueChanged += (_, _) => Save();
            Show();
            _windowFontRows.Children.Add(Block(PhoneSettingsEditorView.Caption(name.ToUpperInvariant()), picker, Row("Size (0: the output's)", sizeBox), sample));
        }
    }

    private static List<string> FontNames(string current)
    {
        var installed = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // The system's "monospace" is always there on Android, though it is not listed as an installed family.
        var names = MobileFonts.Monospaced.Where(m => installed.Contains(m, StringComparer.OrdinalIgnoreCase) || m == "monospace" && OperatingSystem.IsAndroid()).ToList();
        names.AddRange(installed.Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase));
        // A font from the desktop that this device does not have still shows (it falls back to a monospaced one it has).
        if (!names.Contains(current, StringComparer.OrdinalIgnoreCase)) names.Insert(0, current);
        return names;
    }

    private static void NoAutoCorrect(TextBox box)
    {
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
    }

    private static Control Page(params Control[] children)
    {
        var page = new StackPanel { Spacing = 10, Margin = new Thickness(16, 14, 16, 40) };
        foreach (var child in children) page.Children.Add(child);
        return page;
    }

    private static StackPanel Block(params Control[] children)
    {
        var block = new StackPanel { Spacing = 6 };
        foreach (var child in children) block.Children.Add(child);
        return block;
    }

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };

    private static Control Row(string label, Control editor)
    {
        var text = new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap };
        // Wide editors go below their label.
        if (editor is TextBox or ComboBox) return new StackPanel { Spacing = 6, Children = { text, editor } };
        var row = new DockPanel { MinHeight = 44 };
        DockPanel.SetDock(editor, Avalonia.Controls.Dock.Right);
        row.Children.Add(editor);
        row.Children.Add(text);
        return row;
    }

    /// <summary>A setting that is on or off: its label, and the package editor's switch on the right.</summary>
    private sealed class SwitchRow : DockPanel
    {
        private readonly Button _switch;
        private bool _on;

        public SwitchRow(string label)
        {
            MinHeight = 48;
            _switch = PhoneSettingsEditorView.Switch(false, () =>
            {
                IsOn = !IsOn;
                Toggled?.Invoke();
            });
            Avalonia.Automation.AutomationProperties.SetName(_switch, label);
            DockPanel.SetDock(_switch, Avalonia.Controls.Dock.Right);
            Children.Add(_switch);
            Children.Add(new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) });
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsEnabledProperty) Opacity = IsEnabled ? 1 : 0.45;
            };
        }

        /// <summary>Raised when the user flips it (not when <see cref="IsOn"/> is set).</summary>
        public event Action? Toggled;

        public bool IsOn
        {
            get => _on;
            set
            {
                _on = value;
                PhoneSettingsEditorView.SetSwitch(_switch, value);
            }
        }
    }
}
