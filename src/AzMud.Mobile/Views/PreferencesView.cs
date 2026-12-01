using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Mobile.Sessions;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// Prefs: the session's text (font, size), word wrap and anti-spam, applied as they are changed (see
/// <see cref="SessionPreferences"/>; the desktop app's Preferences › Styles and Session pages have the same settings).
/// </summary>
internal sealed class PreferencesView : UserControl
{
    // Monospaced fonts first (MUD maps and tables stay aligned), then every other installed family.

    private readonly SessionPreferences _prefs;
    private readonly Action _changed;
    private readonly ComboBox _font;
    private readonly NumericUpDown _size, _wrapColumn, _spamLimit, _spamLength;
    private readonly CheckBox _wordWrap, _autoWrap, _autoClear, _logTimestamps, _logOnConnect, _notify, _notifyChime, _playBell;
    private readonly TextBox _notifyPatterns;
    private readonly TextBlock _notifyProblem;
    private readonly ComboBox _logFormat;
    private static readonly string[] LogFormats = ["Plain text", "Text with ANSI colour codes", "HTML page with the colours"];
    private readonly TextBox _spamCommand;
    private readonly TextBlock _sample;
    private bool _loading;

    /// <param name="changed">A setting changed: apply them all (and save the session).</param>
    /// <param name="close">Done.</param>
    public PreferencesView(SessionPreferences prefs, Action changed, Action close)
    {
        _prefs = prefs;
        _changed = changed;

        var done = new Button { Content = "Done" };
        done.Click += (_, _) => close();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(done, Avalonia.Controls.Dock.Right);
        header.Children.Add(done);
        header.Children.Add(new TextBlock { Text = "Preferences", FontSize = 17, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        // ---- Text
        _font = new ComboBox
        {
            ItemsSource = FontNames(prefs.FontName),
            ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock { Text = name == "monospace" ? "monospace (the system's)" : name, FontFamily = MobileFonts.Family(name) }),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 420,
        };
        _font.SelectionChanged += (_, _) => Changed();
        _size = Number(8, 32, 1);
        _sample = new TextBlock
        {
            Text = "You are hungry.  (808/808hp) |NESW|  0123456789",
            Background = Brushes.Black,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0)),
            Padding = new Thickness(8, 6),
            TextWrapping = TextWrapping.Wrap,
        };

        // ---- Word wrap
        _wordWrap = new CheckBox { Content = "Word wrap" };
        _wordWrap.IsCheckedChanged += (_, _) => Changed();
        _autoWrap = new CheckBox { Content = "Wrap at the window's width" };
        _autoWrap.IsCheckedChanged += (_, _) => Changed();
        _wrapColumn = Number(20, 1000, 1);

        // ---- Command line
        _autoClear = new CheckBox { Content = "Clear the command line after sending" };
        _autoClear.IsCheckedChanged += (_, _) => Changed();

        // ---- Logging
        _logFormat = new ComboBox { ItemsSource = LogFormats, HorizontalAlignment = HorizontalAlignment.Stretch };
        _logFormat.SelectionChanged += (_, _) => Changed();
        _logTimestamps = new CheckBox { Content = "Start each line with its time" };
        _logTimestamps.IsCheckedChanged += (_, _) => Changed();
        _logOnConnect = new CheckBox { Content = "Start a log whenever the session connects" };
        _logOnConnect.IsCheckedChanged += (_, _) => Changed();

        // ---- Notifications
        _notify = new CheckBox { Content = "Notify me of tells while azMUD is in the background" };
        _notify.IsCheckedChanged += (_, _) =>
        {
            if (_notify.IsChecked == true) Notifications.Platform?.RequestPermission();
            Changed();
        };
        _playBell = new CheckBox { Content = "Play the MUD's bell while azMUD is in front" };
        _playBell.IsCheckedChanged += (_, _) => Changed();
        _notifyChime = new CheckBox { Content = "Only when the MUD sends its chime with the line" };
        _notifyChime.IsCheckedChanged += (_, _) => Changed();
        _notifyPatterns = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 90, FontFamily = OutputView.Mono,
        };
        TextInputOptions.SetAutoCapitalization(_notifyPatterns, false);
        TextInputOptions.SetShowSuggestions(_notifyPatterns, false);
        _notifyPatterns.TextChanged += (_, _) => Changed();
        _notifyProblem = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A)), TextWrapping = TextWrapping.Wrap, IsVisible = false };

        // ---- Anti-spam
        _spamLimit = Number(0, 1000, 1);
        _spamLength = Number(0, 1000, 1);
        _spamCommand = new TextBox { PlaceholderText = "e.g. look", FontFamily = OutputView.Mono };
        TextInputOptions.SetAutoCapitalization(_spamCommand, false);
        TextInputOptions.SetShowSuggestions(_spamCommand, false);
        _spamCommand.TextChanged += (_, _) => Changed();

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(14, 10),
                Spacing = 6,
                Children =
                {
                    header,
                    Section("Text"),
                    Row("Font", _font),
                    Row("Size", _size),
                    _sample,
                    Section("Word wrap"),
                    _wordWrap,
                    _autoWrap,
                    Row("Wrap column", _wrapColumn),
                    Note("Scripts can change wrapping for the session with #WRAP."),
                    Section("Command line"),
                    _autoClear,
                    Note("Off (cMUD's way): the last command stays there, selected: typing replaces it, Return sends it again."),
                    Section("Logging"),
                    Row("Format", _logFormat),
                    _logTimestamps,
                    _logOnConnect,
                    Note(OperatingSystem.IsAndroid()
                        ? "More › Start Log and Stop Log. Logs are kept in the app's own storage; More › Save Log As… puts a copy where you choose (Downloads, Drive…)."
                        : "More › Start Log and Stop Log. Logs are kept in Files › On My iPad › azMUD › sessions › (session) › logs; More › Save Log As… puts a copy anywhere else (iCloud Drive, AirDrop…)."),
                    Section("Bell and notifications"),
                    _playBell,
                    _notify,
                    _notifyChime,
                    Row("Lines to notify of (one regular expression per line; ^\\S+ tells you is \"<anyone> tells you\")", _notifyPatterns),
                    _notifyProblem,
                    Note("Each match comes as a notification with the system's chime. azMUD has to keep running in the background for this: turn on Windows › Keep Connection Alive in Background (iOS suspends other apps and their connections soon after they leave the screen)."),
                    Section("Anti-spam"),
                    Note("When the same command is sent many times in a row, some MUDs disconnect you. Anti-spam sends another command in between."),
                    Row("Repeats before it steps in (0: off)", _spamLimit),
                    Row("Ignore commands shorter than", _spamLength),
                    Row("Command to send in between", _spamCommand),
                },
            },
        };
        Load();
    }

    private void Load()
    {
        _loading = true;
        _font.SelectedItem = _prefs.FontName;
        _size.Value = (decimal)_prefs.FontSize;
        _wordWrap.IsChecked = _prefs.WordWrap;
        _autoWrap.IsChecked = _prefs.AutoWrap;
        _wrapColumn.Value = _prefs.WrapColumn;
        _autoClear.IsChecked = _prefs.AutoClear;
        _logFormat.SelectedIndex = (int)_prefs.LogFormat;
        _logTimestamps.IsChecked = _prefs.LogTimestamps;
        _logOnConnect.IsChecked = _prefs.LogOnConnect;
        _notify.IsChecked = _prefs.NotifyTells;
        _notifyPatterns.Text = _prefs.NotifyPatterns;
        _notifyChime.IsChecked = _prefs.NotifyNeedsChime;
        _playBell.IsChecked = _prefs.PlayBell;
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
        _prefs.WordWrap = _wordWrap.IsChecked == true;
        _prefs.AutoWrap = _autoWrap.IsChecked == true;
        if (_wrapColumn.Value is { } column) _prefs.WrapColumn = (int)column;
        _prefs.AutoClear = _autoClear.IsChecked == true;
        if (_logFormat.SelectedIndex >= 0) _prefs.LogFormat = (AzMud.Client.Logging.LogFormat)_logFormat.SelectedIndex;
        _prefs.LogTimestamps = _logTimestamps.IsChecked == true;
        _prefs.LogOnConnect = _logOnConnect.IsChecked == true;
        _prefs.NotifyTells = _notify.IsChecked == true;
        _prefs.NotifyPatterns = _notifyPatterns.Text ?? "";
        _prefs.NotifyNeedsChime = _notifyChime.IsChecked == true;
        _prefs.PlayBell = _playBell.IsChecked == true;
        Notifications.Compile(_prefs.NotifyPatterns, out var invalid);
        _notifyProblem.Text = invalid.Count == 0 ? "" : "Not valid, so not used: " + string.Join(", ", invalid);
        _notifyProblem.IsVisible = invalid.Count > 0;
        if (_spamLimit.Value is { } limit) _prefs.SpamLimit = (int)limit;
        if (_spamLength.Value is { } length) _prefs.SpamMinLength = (int)length;
        _prefs.SpamCommand = _spamCommand.Text ?? "";
        UpdateControls();
        _changed();
    }

    private void UpdateControls()
    {
        _autoWrap.IsEnabled = _wordWrap.IsChecked == true;
        _notifyPatterns.IsEnabled = _notifyChime.IsEnabled = _notify.IsChecked == true;
        _wrapColumn.IsEnabled = _wordWrap.IsChecked == true && _autoWrap.IsChecked != true;
        _sample.FontFamily = MobileFonts.Family(_prefs.FontName);
        _sample.FontSize = _prefs.FontSize;
    }

    private NumericUpDown Number(int min, int max, int step)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, FormatString = "0", MinWidth = 130 };
        box.ValueChanged += (_, _) => Changed();
        return box;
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

    private static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Classes = { "section" } };

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };

    private static Control Row(string label, Control editor)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2) };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap };
        if (editor is TextBox or ComboBox)
        {
            // Wide editors go below their label.
            return new StackPanel { Spacing = 4, Margin = new Thickness(0, 2), Children = { text, editor } };
        }
        DockPanel.SetDock(editor, Avalonia.Controls.Dock.Right);
        row.Children.Add(editor);
        row.Children.Add(text);
        return row;
    }
}
