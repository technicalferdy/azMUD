using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The reply box along the bottom of the phone's Chat tab: with a window's filter chosen, what is typed goes out on that
/// window's channel ("hi all" on Gossip sends <c>gossip hi all</c>). A tells window (cap) sends <c>tell &lt;name&gt; …</c> to
/// whoever told you something last (the name can be changed). The commands are DSL's (from Shattered Archive's channel
/// list); any window can be given its own (press and hold its chip › Set reply command…), or none. Windows with no
/// command (Gains, XPs) and All show no box.
/// </summary>
internal sealed class ChatComposer : Border
{
    /// <summary>DSL's channel commands, by the window names scripts usually capture to.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cap"] = "tell", ["tell"] = "tell", ["tells"] = "tell",
        ["gossip"] = "gossip", ["clan"] = "clan", ["cgossip"] = "cgossip", ["clangossip"] = "cgossip",
        ["kingdom"] = "king", ["king"] = "king", ["okingdom"] = "oking", ["oking"] = "oking",
        ["oclan"] = "oclan", ["ooc"] = "ooc", ["gtell"] = "gt", ["group"] = "gt",
        ["say"] = "say", ["yell"] = "yell", ["shout"] = "shout", ["whisper"] = "whisper", ["pray"] = "pray",
        ["radio"] = "radio", ["newbie"] = "newbie", ["quest"] = "quest", ["auction"] = "auction", ["grats"] = "grats",
        ["ask"] = "ask", ["askanswer"] = "ask", ["bb"] = "bbchat", ["bloodbath"] = "bbchat", ["bbchat"] = "bbchat",
        ["telepathy"] = "telepath", ["telepath"] = "telepath",
    };

    /// <summary>DSL's channel command for a window's usual name ("Tells" → tell), or null.</summary>
    internal static string? KnownCommand(string window) => Known.GetValueOrDefault(window);

    /// <summary>A command the destination chip switches with, on a tap (Kingdom: king ⇄ oking; Gossip: gossip ⇄ cgossip; Ask/Answer: ask ⇄ answer).</summary>
    private static readonly Dictionary<string, string> Alternates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["king"] = "oking",
        ["gossip"] = "cgossip",
        ["ask"] = "answer",
    };

    /// <summary>The languages a character can speak (DSL's <c>speak</c>), offered by the language button.</summary>
    private static readonly string[] Languages =
    [
        "common", "elvish", "dwarvish", "goblin", "gnomish", "ogre", "minotaur", "yinnish", "kender", "leonine",
        "althainian", "arkanian", "new thalosian", "verminasian",
    ];

    /// <summary>The channels where what is said is in a language: the language button shows on these.</summary>
    private static readonly HashSet<string> Spoken = new(StringComparer.OrdinalIgnoreCase) { "gossip", "cgossip", "clan", "tell", "king" };

    private readonly Dictionary<string, string> _custom;
    private readonly Button _language;

    /// <summary>Windows switched to their other command (by a tap on the chip), for as long as the app runs.</summary>
    private readonly HashSet<string> _switched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _send;
    private readonly Action<IReadOnlyDictionary<string, string>> _remember;
    private readonly TextBlock _destination = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _recipient, _message, _commandBox;
    private readonly TextBlock _commandLabel;
    private readonly Control _sendRow, _editRow;
    private string? _window;
    private string? _editing;

    /// <param name="send">Sends a command to the game.</param>
    /// <param name="custom">Commands set for windows (an empty one: no reply box for that window).</param>
    /// <param name="remember">Called with the windows' own commands when one is set or cleared.</param>
    public ChatComposer(Action<string> send, IReadOnlyDictionary<string, string> custom, Action<IReadOnlyDictionary<string, string>> remember)
    {
        _send = send;
        _custom = new Dictionary<string, string>(custom, StringComparer.OrdinalIgnoreCase);
        _remember = remember;
        Background = AppTheme.Bar;
        BorderBrush = AppTheme.Line;
        BorderThickness = new Thickness(0, 1, 0, 0);
        Padding = new Thickness(8, 6);
        IsVisible = false;

        // ---- sending
        var chip = new Button
        {
            Content = _destination, Padding = new Thickness(10, 0), Height = 36, CornerRadius = new CornerRadius(18), Focusable = false,
            Background = AppTheme.KeyMain, BorderBrush = AppTheme.Accent, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Foreground = AppTheme.Text,
        };
        // A channel with another command (Kingdom: king and oking; Gossip: gossip and cgossip): a tap on the chip switches between them.
        chip.Click += (_, _) =>
        {
            if (_window is not { } window || BaseCommand(window) is not { } command || !Alternates.ContainsKey(command)) return;
            if (!_switched.Remove(window)) _switched.Add(window);
            Update();
        };
        _recipient = Box("Name", 110);
        _recipient.Margin = new Thickness(0, 0, 6, 0);
        _message = Box("Message", double.NaN);
        _message.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            SendMessage();
        };
        _recipient.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            _message.Focus();
        };
        // The language button (Gossip, Clan, Tells, Kingdom…): picking one sends "speak <language>".
        _language = new Button
        {
            Height = 36, Padding = new Thickness(10, 0), CornerRadius = new CornerRadius(18), Focusable = false, FontSize = 13,
            Background = AppTheme.Key, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Foreground = AppTheme.Text,
        };
        Avalonia.Automation.AutomationProperties.SetName(_language, "Language");
        _languageMenu = new MenuFlyout();
        FillLanguages();
        _language.Flyout = _languageMenu;
        ShowLanguage(null);
        var sendButton = SmallButton("Send", main: true, SendMessage);
        sendButton.Margin = new Thickness(6, 0, 0, 0);
        var sendRow = new DockPanel();
        DockPanel.SetDock(chip, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(_recipient, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(_language, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(sendButton, Avalonia.Controls.Dock.Right);
        sendRow.Children.Add(chip);
        sendRow.Children.Add(_recipient);
        sendRow.Children.Add(_language);
        sendRow.Children.Add(sendButton);
        sendRow.Children.Add(_message);
        _sendRow = sendRow;

        // ---- setting a window's command
        _commandLabel = new TextBlock { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
        _commandBox = Box("e.g. cgossip  (empty: no reply box)", double.NaN);
        _commandBox.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            SaveCommand();
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0),
            Children = { SmallButton("Cancel", main: false, () => EndEdit()), SmallButton("Save", main: true, SaveCommand) },
        };
        var editLine = new DockPanel();
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        editLine.Children.Add(buttons);
        editLine.Children.Add(_commandBox);
        _editRow = new StackPanel { Children = { _commandLabel, editLine }, IsVisible = false };

        Child = new Panel { Children = { _sendRow, _editRow } };
    }

    /// <summary>The window Chat shows now (null: All).</summary>
    public void SetWindow(string? window)
    {
        if (!string.Equals(window, _window, StringComparison.OrdinalIgnoreCase)) EndEdit(update: false);
        _window = window;
        Update();
    }

    /// <summary>A line in a window: in a tells window, the name of whoever told you something (or whom you told) is kept.</summary>
    public void Line(string window, string text)
    {
        if (CommandFor(window) != "tell" || _recipient.IsFocused) return;
        var match = TellLine.Match(text);
        if (match.Success) _recipient.Text = match.Groups["from"].Success ? match.Groups["from"].Value : match.Groups["to"].Value;
    }

    /// <summary>Asks for the command a window's replies go out with (press and hold its chip).</summary>
    public void EditCommand(string window, string label)
    {
        _editing = window;
        _commandLabel.Text = $"Reply command for {label}: what is typed goes after it.";
        _commandBox.Text = _custom.TryGetValue(window, out var own) ? own : BaseCommand(window) ?? "";
        _sendRow.IsVisible = false;
        _editRow.IsVisible = true;
        IsVisible = true;
        Dispatcher.UIThread.Post(() => _commandBox.Focus());
    }

    /// <summary>The command a window's replies use now (switched to its other one, if tapped), or null for none.</summary>
    private string? CommandFor(string? window)
    {
        var command = BaseCommand(window);
        return command is not null && window is not null && _switched.Contains(window) && Alternates.TryGetValue(command, out var other) ? other : command;
    }

    /// <summary>The command set or known for a window, or null for none.</summary>
    private string? BaseCommand(string? window)
    {
        if (window is null) return null;
        if (_custom.TryGetValue(window, out var own)) return own.Trim().Length == 0 ? null : own.Trim();
        return Known.GetValueOrDefault(window);
    }

    private void Update()
    {
        if (_editing is not null) return;
        var command = CommandFor(_window);
        IsVisible = command is not null;
        _sendRow.IsVisible = true;
        _editRow.IsVisible = false;
        if (command is null) return;
        var tell = command == "tell";
        var switchable = BaseCommand(_window) is { } baseCommand && Alternates.ContainsKey(baseCommand);
        _destination.Text = tell ? "Tell" : switchable ? $"{command} ⇄" : command;
        _recipient.IsVisible = tell;
        _language.IsVisible = Spoken.Contains(command);
        _message.PlaceholderText = tell ? "Message" : $"Message on {command}";
    }

    private void SendMessage()
    {
        var command = CommandFor(_window);
        var text = _message.Text?.Trim() ?? "";
        if (command is null || text.Length == 0) return;
        if (command == "tell")
        {
            var name = _recipient.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                _recipient.Focus();
                return;
            }
            _send($"tell {name} {text}");
        }
        else _send($"{command} {text}");
        _message.Text = "";
        _message.Focus();
    }

    /// <summary>
    /// The language the character speaks, as the game says (GMCP char_data.language): shown on the language button.
    /// </summary>
    public void SetLanguage(string? language) => ShowLanguage(language?.Trim().ToLowerInvariant());

    private readonly MenuFlyout _languageMenu;
    private IReadOnlyList<string>? _known;

    /// <summary>
    /// The languages this character can speak, from the game's "You can speak: …" (null while not yet known: then every
    /// language is offered). Dragon is listed only when the game lists it.
    /// </summary>
    public void SetKnownLanguages(IReadOnlyList<string>? known)
    {
        _known = known?.ToList();
        FillLanguages();
    }

    /// <summary>Asks the game again which languages the character can speak (the menu's Refresh languages).</summary>
    public Action? RefreshLanguages { get; set; }

    private void FillLanguages()
    {
        _languageMenu.Items.Clear();
        IEnumerable<string> names = _known is { Count: > 0 } known ? known : Languages;
        foreach (var name in names)
        {
            var target = name;
            var item = new MenuItem { Header = Title(name) };
            item.Click += (_, _) => Speak(target);
            _languageMenu.Items.Add(item);
        }
        if (RefreshLanguages is null) return;
        _languageMenu.Items.Add(new Separator());
        var refresh = new MenuItem { Header = "Refresh languages" };
        refresh.Click += (_, _) => RefreshLanguages?.Invoke();
        _languageMenu.Items.Add(refresh);
    }

    /// <summary>
    /// The languages in DSL's "You can speak: common elvish new thalosian …" (null if the line is not that). Two-word
    /// names are matched before single words.
    /// </summary>
    public static List<string>? ParseCanSpeak(string line)
    {
        const string Lead = "You can speak:";
        var text = line.Trim();
        if (!text.StartsWith(Lead, StringComparison.OrdinalIgnoreCase)) return null;
        var words = text[Lead.Length..].ToLowerInvariant()
            .Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries);
        var found = new List<string>();
        for (var i = 0; i < words.Length; i++)
        {
            if (i + 1 < words.Length && Languages.Contains($"{words[i]} {words[i + 1]}"))
            {
                found.Add($"{words[i]} {words[i + 1]}");
                i++;
            }
            else if (words[i] != "and") found.Add(words[i]);
        }
        return found;
    }

    /// <summary>
    /// Asks the game to switch the language spoken (<c>speak &lt;language&gt;</c>). The button changes when the game says it
    /// has (its GMCP), so a language the character does not know leaves it as it was.
    /// </summary>
    private void Speak(string language) => _send($"speak {language}");

    private void ShowLanguage(string? language) =>
        _language.Content = language is { Length: > 0 } ? $"{Title(language)} ▾" : "Language ▾";

    private static string Title(string language) =>
        string.Join(' ', language.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));

    private void SaveCommand()
    {
        if (_editing is not { } window) return;
        var command = (_commandBox.Text ?? "").Trim();
        // The same as the built-in one: nothing of its own to keep.
        if (Known.TryGetValue(window, out var known) && known == command) _custom.Remove(window);
        else _custom[window] = command;
        _remember(_custom);
        EndEdit();
    }

    private void EndEdit(bool update = true)
    {
        _editing = null;
        if (update) Update();
    }

    private static TextBox Box(string placeholder, double width)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder, Width = width, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
            FontFamily = OutputView.Mono, FontSize = 15,
        };
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
        // A plain Return key on iOS: its Send key puts the keyboard away after every message.
        TextInputOptions.SetReturnKeyType(box, OperatingSystem.IsIOS() ? TextInputReturnKeyType.Return : TextInputReturnKeyType.Send);
        return box;
    }

    private static Button SmallButton(string text, bool main, Action act)
    {
        var button = new Button
        {
            Content = text, Height = 40, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), Focusable = false,
            FontWeight = main ? FontWeight.Bold : FontWeight.Normal, VerticalContentAlignment = VerticalAlignment.Center,
            Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
        };
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>"Kael tells you '…'" (or "[Tells] Kael tells you…") and "You tell Kael '…'".</summary>
    private static readonly Regex TellLine = new(@"^\s*(?:\[[^\]]*\]\s*)?(?:(?<from>[A-Z][A-Za-z']+) tells you|You tell (?<to>[A-Za-z']+))");
}
