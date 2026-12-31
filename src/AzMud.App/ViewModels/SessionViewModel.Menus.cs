using System.Globalization;
using System.Text;
using AzMud.App.Services;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Core.Text;

namespace AzMud.App.ViewModels;

/// <summary>
/// The session's side of cMUD's menus (File, Edit, View, Actions, Tools and Layout) where no older command does it:
/// the package editor opened on one kind of setting, the quick-create items (Record Alias, Make Button, Add Tab Word...),
/// the tick timer, sending a file, the command history, Spell Check and Statistics.
/// </summary>
public sealed partial class SessionViewModel
{
    // ------------------------------------------------------------------ View › Classes, Aliases, Variables...

    /// <summary>
    /// View › Aliases, Triggers...: the package editor listing only <paramref name="kind"/> (every kind when null, View ›
    /// All Settings). False without a session.
    /// </summary>
    public bool ShowSettingsOf(SettingKind? kind)
    {
        if (OpenSettingsEditor() is not { } editor) return false;
        editor.ShowOnly(kind);
        return true;
    }

    /// <summary>
    /// Actions › Make Button, Define Status Bar, Simple Trigger Wizard...: a new setting of <paramref name="kind"/> in the
    /// package editor (into the session's settings), on the editor's <paramref name="tab"/>; nothing is saved until the
    /// editor's Save.
    /// </summary>
    public bool NewSetting(SettingKind kind, EditorTab? tab = null, string? status = null)
    {
        if (OpenSettingsEditor() is not { } editor) return false;
        editor.ShowOnly(null);
        editor.Selected = null;
        editor.Add(kind);
        if (tab is { } t) editor.SelectTab(t);
        editor.StatusText = status ?? $"New {SettingNodeViewModel.KindNameFor(kind)}: fill it in, then Save.";
        return true;
    }

    // ------------------------------------------------------------------ Actions › Record Alias

    /// <summary>
    /// Actions › Record Alias (#RECORD): the first time starts recording the commands sent; the second asks for the alias's
    /// name and saves the commands as its script (cancelling keeps recording).
    /// </summary>
    public async Task RecordAlias()
    {
        if (QuickEngine is not { } engine) return;
        if (!engine.IsRecordingAlias)
        {
            await engine.ExecuteCommandAsync("RECORD", []);
            StatusText = "Recording an alias: send its commands, then choose Record Alias again to save it.";
            return;
        }
        var commands = engine.RecordedAliasCommands;
        if (commands.Count == 0)
        {
            await engine.ExecuteCommandAsync("RECORD", ["off"]);
            StatusText = "Alias recording stopped: no commands were sent.";
            return;
        }
        var name = Dialogs is { } dialogs
            ? (await dialogs.PromptAsync($"Save the alias ({string.Join(';', commands)}) as:", "", password: false))?.Trim()
            : null;
        if (string.IsNullOrEmpty(name))
        {
            StatusText = "Still recording the alias (Record Alias again saves it).";
            return;
        }
        await engine.ExecuteCommandAsync("RECORD", [name]);
        SaveProfile();
        StatusText = $"Alias {name} saved: {string.Join(';', commands)}";
    }

    // ------------------------------------------------------------------ Actions › Speedwalk to Path, Add Tab Word, timers

    /// <summary>
    /// Actions › Speedwalk to Path (Ctrl+S): walks one of the session's paths (#PATH) or directions typed in the dialog,
    /// forwards or back the other way.
    /// </summary>
    public async Task SpeedwalkToPath()
    {
        if (_session?.Profile is not { } profile || Dialogs is not { } dialogs) return;
        var picked = await dialogs.WalkAsync(FastWalkDirections.Paths(profile), AzMud.ZScript.Runtime.DirectionTable.For(profile).Reverse);
        if (picked is not null && FastWalkDirections.Command(profile, picked) is { } command) _session.SubmitInput(command);
    }

    /// <summary>Actions › Add Tab Word: asks for a word and adds it to the tab-completion list (#TAB).</summary>
    public async Task AddTabWord()
    {
        if (QuickEngine is not { } engine || Dialogs is not { } dialogs) return;
        var word = (await dialogs.PromptAsync("Add which word to the tab-completion list?", Input.Text.Trim(), password: false))?.Trim();
        if (string.IsNullOrEmpty(word)) return;
        await engine.ExecuteCommandAsync("TAB", [word]);
        SaveProfile();
        StatusText = $"\"{word}\" added to the tab-completion list.";
    }

    /// <summary>Actions › Sync Timer (#TS): the tick timer starts its count again now.</summary>
    public async Task SyncTickTimer()
    {
        if (QuickEngine is not { } engine) return;
        await engine.ExecuteCommandAsync("TSET", []);
        StatusText = "Tick timer synchronised.";
    }

    /// <summary>Options › Enable Triggers (#IGNORE): whether the session's triggers run.</summary>
    public bool TriggersEnabled
    {
        get => Client?.Client.Triggers.IgnoreTriggers != true;
        set
        {
            if (Client?.Client.Triggers is not { } triggers || triggers.IgnoreTriggers == !value) return;
            triggers.IgnoreTriggers = !value;
            OnPropertyChanged();
            StatusText = value ? "Triggers enabled." : "Triggers disabled (#IGNORE): no trigger runs until they are enabled again.";
        }
    }

    // ------------------------------------------------------------------ Actions › Send File To Server, Execute Script

    /// <summary>Actions › Send File To Server: sends a text file to the MUD as it is, line by line.</summary>
    public async Task SendFileToServer()
    {
        if (Client is not { IsConnected: true } client)
        {
            StatusText = "Connect before sending a file.";
            return;
        }
        var path = await Shell.Windows.PickFileAsync("Send file to the MUD", [new FileFilter("Text files", "*.txt"), new FileFilter("All files", "*")]);
        if (path is null) return;
        string[] lines;
        try { lines = await File.ReadAllLinesAsync(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
            return;
        }
        client.Client.Post(() =>
        {
            foreach (var line in lines) client.Client.SendRaw(line + "\r\n");
        });
        StatusText = $"Sent {Path.GetFileName(path)} ({lines.Length} lines).";
    }

    /// <summary>
    /// Actions › Execute Script: runs a script file in the session (a <c>.lua</c> file as Lua, anything else as zScript,
    /// each line as though typed, as #READ does).
    /// </summary>
    public async Task ExecuteScriptFile()
    {
        if (_session is null)
        {
            StatusText = "Open a session before running a script.";
            return;
        }
        var path = await Shell.Windows.PickFileAsync("Run script",
            [new FileFilter("Scripts", "*.txt", "*.zsc", "*.cmd", "*.lua"), new FileFilter("All files", "*")]);
        if (path is null) return;
        string code;
        try { code = await File.ReadAllTextAsync(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
            return;
        }
        var lua = Path.GetExtension(path).Equals(".lua", StringComparison.OrdinalIgnoreCase);
        _session.RunScript(code, lua ? ScriptLanguage.Lua : ScriptLanguage.ZScript);
        StatusText = $"Ran {Path.GetFileName(path)}.";
    }

    // ------------------------------------------------------------------ Tools › Command History, Status Window, Statistics

    /// <summary>Tools › Command History: picks a command sent before and puts it on the command line.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public async Task ShowCommandHistory()
    {
        if (Dialogs is not { } dialogs) return;
        var items = Input.History.Items.Reverse().Distinct(StringComparer.Ordinal).Take(200).ToList();
        if (items.Count == 0)
        {
            StatusText = "No commands have been sent yet.";
            return;
        }
        var picked = await dialogs.PickAsync("Command history (the latest first):", items.Select(c => new PickItem(c, c)).ToList(), multiple: false);
        if (picked is not [var index] || index < 0 || index >= items.Count) return;
        Input.SetText(items[index]);
        Shell.RequestInputFocus();
    }

    /// <summary>Tools › Status Window (#STWIN's window): opens it where it was.</summary>
    public void ShowStatusWindow() => Layout.Show(Layout.StatusWindow);

    /// <summary>Tools › Room Properties Pane, the map's View › Room Properties Pane: the dockable pane of the current room.</summary>
    public void ShowRoomPane() => Layout.Show(Layout.RoomPane);

    /// <summary>Tools › Statistics: what the session has received and sent, its settings and its buffer, as a report.</summary>
    public async Task ShowStatistics()
    {
        if (Client is not { } client)
        {
            StatusText = "Open a session to see its statistics.";
            return;
        }
        await Shell.Windows.ShowReportAsync(new ReportViewModel($"Statistics — {SessionName}", StatisticsText(client),
            $"{SessionName}-statistics.txt"));
    }

    /// <summary>The Statistics report's text.</summary>
    internal string StatisticsText(AzMud.App.Session.ClientMudSession client)
    {
        var session = client.Client;
        var stats = session.Statistics;
        var profile = client.Profile;
        var ci = CultureInfo.CurrentCulture;
        var sb = new StringBuilder();
        sb.AppendLine(ci, $"Session:        {SessionName}");
        sb.AppendLine(ci, $"MUD:            {profile.Host}:{profile.Port}");
        if (session.ConnectedAt is { } since && client.IsConnected)
        {
            var up = Shell.Time.GetUtcNow() - since;
            sb.AppendLine(ci, $"Connected:      {since.ToLocalTime():g} ({Duration(up)})");
        }
        else sb.AppendLine("Connected:      no");
        sb.AppendLine(ci, $"Connections:    {stats.Connections:N0}");
        sb.AppendLine();
        sb.AppendLine(ci, $"Received:       {Bytes(stats.BytesReceived)} over the connection");
        sb.AppendLine(ci, $"Text received:  {Bytes(stats.TextBytesReceived)}");
        var saving = stats.CompressionSaving > 0 ? $", {stats.CompressionSaving.ToString("P0", ci)} saved" : "";
        sb.AppendLine(ci, $"Compression:    {(session.IsCompressing ? "MCCP on" : "off")}{saving}");
        sb.AppendLine(ci, $"Lines received: {stats.LinesReceived:N0} ({stats.LinesGagged:N0} gagged)");
        sb.AppendLine(ci, $"Sent:           {Bytes(stats.BytesSent)}, {stats.CommandsSent:N0} commands");
        sb.AppendLine();
        sb.AppendLine(ci, $"Scrollback:     {Output.Count:N0} of {Output.Capacity:N0} lines");
        var counts = profile.Root.Descendants().GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => g.Count());
        sb.AppendLine("Settings:");
        foreach (var kind in Enum.GetValues<SettingKind>())
            if (counts.GetValueOrDefault(kind) is > 0 and var n)
                sb.AppendLine(ci, $"  {SettingNodeViewModel.KindNameFor(kind),-16}{n:N0}");
        return sb.ToString();
    }

    private static string Bytes(long n) => n switch
    {
        < 1024 => n.ToString("N0", CultureInfo.CurrentCulture) + " bytes",
        < 1024 * 1024 => (n / 1024.0).ToString("N1", CultureInfo.CurrentCulture) + " KB",
        _ => (n / (1024.0 * 1024)).ToString("N1", CultureInfo.CurrentCulture) + " MB",
    };

    private static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.Seconds}s";

    // ------------------------------------------------------------------ Edit › Spell Check

    /// <summary>
    /// Edit › Spell Check: each misspelt word of the command line in turn, with the dictionary's suggestions to replace it
    /// (or Ignore). Works whether or not checking as you type is on.
    /// </summary>
    public async Task SpellCheckCommandLine()
    {
        if (Dialogs is not { } dialogs) return;
        var spelling = CommandLineSpelling
                       ?? new AzMud.App.Spelling.CommandLineSpelling(() => AzMud.App.Spelling.SpellCheckers.Default) { ProfileSource = () => _session?.Profile };
        var text = Input.Text;
        var misspelt = spelling.Check(text);
        if (misspelt.Count == 0)
        {
            StatusText = text.Trim().Length == 0 ? "The command line is empty." : "No spelling mistakes on the command line.";
            return;
        }
        // From the end, so the earlier words keep their positions as later ones are replaced.
        var changed = 0;
        foreach (var m in misspelt.OrderByDescending(m => m.Start))
        {
            var suggestions = spelling.Suggest(m).Take(12).ToList();
            var items = suggestions.Select(s => new PickItem(s, s)).Append(new PickItem("(Ignore)", "")).ToList();
            var picked = await dialogs.PickAsync($"\"{m.Word}\" is not in the dictionary. Replace it with:", items, multiple: false);
            if (picked is null) break; // cancelled: stop checking
            if (picked is not [var index] || index < 0 || index >= suggestions.Count) continue;
            text = text[..m.Start] + suggestions[index] + text[(m.Start + m.Length)..];
            changed++;
        }
        if (changed > 0) Input.SetText(text);
        StatusText = changed == 0 ? "Spell check finished: nothing changed." : $"Spell check finished: {changed} word{(changed == 1 ? "" : "s")} replaced.";
    }

    // ------------------------------------------------------------------ Layout › Clear window, Save Session Layout

    /// <summary>
    /// Layout › Clear Window: the output scrolls to a blank screen (the text stays in the scrollback; Empty Scrollback
    /// removes it).
    /// </summary>
    public void ClearWindow()
    {
        var rows = Math.Max(1, TerminalRows);
        Output.AppendRange(Enumerable.Range(0, rows).Select(_ => new StyledLine { IsLocal = true }).ToList());
        Output.RequestScrollToEnd();
    }

    /// <summary>Layout › Save Session Layout: the tab's window layout is saved for the session now.</summary>
    public void SaveSessionLayout()
    {
        if (_session?.Profile is null)
        {
            StatusText = "Open a session to save its layout.";
            return;
        }
        SaveLayout(force: true);
        StatusText = "Window layout saved for this session.";
    }
}
