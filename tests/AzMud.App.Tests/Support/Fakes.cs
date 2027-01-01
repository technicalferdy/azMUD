using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.App.ViewModels;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Core.Text;
using Avalonia.Threading;

namespace AzMud.App.Tests.Support;

public sealed class MemoryProfileStore : IProfileStore
{
    public List<Profile> Saved { get; } = new();

    public IReadOnlyList<Profile> LoadAll() => [];

    public void Save(Profile profile) => Saved.Add(profile);

    public void Delete(Profile profile) { }
}

public sealed class MemoryPreferencesStore : IPreferencesStore
{
    public AppPreferences Current { get; set; } = new() { ShowSessionsOnStartup = false };

    public AppPreferences Load() => Current.Clone();

    public void Save(AppPreferences preferences) => Current = preferences.Clone();
}

public sealed class FakeWindowService : IWindowService, IScriptDialogService, IMapperDialogs, IAutoLogDialogs
{
    /// <summary>How often the sessions list was shown.</summary>
    public int SessionsShown { get; private set; }

    /// <summary>What the sessions list answers, in order (the profile to connect to); empty = closed without connecting.</summary>
    public Queue<Profile?> SessionsAnswers { get; } = new();

    /// <summary>The AutoLog wizards shown.</summary>
    public List<AutoLogWizardViewModel> AutoLogWizards { get; } = new();

    /// <summary>What the AutoLog wizard answers, in order (after <see cref="EditAutoLogWizard"/>); empty = Not now.</summary>
    public Queue<AutoLogChoice> AutoLogAnswers { get; } = new();

    /// <summary>Edits the wizard's fields before it is answered ("the user types").</summary>
    public Action<AutoLogWizardViewModel>? EditAutoLogWizard { get; set; }

    public Task<AutoLogChoice> ShowAutoLogWizardAsync(AutoLogWizardViewModel wizard)
    {
        AutoLogWizards.Add(wizard);
        EditAutoLogWizard?.Invoke(wizard);
        var choice = AutoLogAnswers.Count > 0 ? AutoLogAnswers.Dequeue() : AutoLogChoice.NotNow;
        switch (choice)
        {
            case AutoLogChoice.Create: wizard.CreateCommand.Execute(null); break;
            case AutoLogChoice.Never: wizard.NeverCommand.Execute(null); break;
            default: wizard.NotNowCommand.Execute(null); break;
        }
        return Task.FromResult(wizard.Choice);
    }

    /// <summary>Answers for the mapper's text prompts (label text, door name, zone name), in order; empty = cancel.</summary>
    public Queue<string?> TextAnswers { get; } = new();

    /// <summary>The mapper's text prompts: (title, caption, initial text).</summary>
    public List<(string Title, string Caption, string? Initial)> TextPrompts { get; } = new();

    /// <summary>Fills in the Zone Properties dialog before OK ("the user types").</summary>
    public Action<ZonePropertiesViewModel>? EditZoneDialog { get; set; }

    public Task<string?> PromptTextAsync(string title, string caption, string? initial)
    {
        TextPrompts.Add((title, caption, initial));
        return Task.FromResult(TextAnswers.Count > 0 ? TextAnswers.Dequeue() : null);
    }

    public Task<bool> ShowZonePropertiesAsync(ZonePropertiesViewModel zone)
    {
        EditZoneDialog?.Invoke(zone);
        zone.OkCommand.Execute(null);
        return Task.FromResult(zone.Accepted);
    }

    /// <summary>Fills in the Move dialog before OK; null = Cancel.</summary>
    public Action<MoveRoomsViewModel>? EditMoveRooms { get; set; }

    /// <summary>The Move dialogs shown.</summary>
    public List<MoveRoomsViewModel> MoveDialogs { get; } = new();

    public Task<bool> ShowMoveRoomsAsync(MoveRoomsViewModel move)
    {
        MoveDialogs.Add(move);
        if (EditMoveRooms is null)
        {
            move.CancelCommand.Execute(null);
            return Task.FromResult(false);
        }
        EditMoveRooms(move);
        move.OkCommand.Execute(null);
        return Task.FromResult(move.Accepted);
    }

    /// <summary>The Map Preferences windows shown; <see cref="EditMapPreferences"/> "types" before OK (null = Cancel).</summary>
    public List<MapPreferencesViewModel> MapPreferencesDialogs { get; } = new();

    public Action<MapPreferencesViewModel>? EditMapPreferences { get; set; }

    public Task<bool> ShowMapPreferencesAsync(MapPreferencesViewModel preferences)
    {
        MapPreferencesDialogs.Add(preferences);
        if (EditMapPreferences is null)
        {
            preferences.CancelCommand.Execute(null);
            return Task.FromResult(false);
        }
        EditMapPreferences(preferences);
        preferences.OkCommand.Execute(null);
        return Task.FromResult(preferences.Accepted);
    }

    /// <summary>The Portals dialogs shown; <see cref="EditPortals"/> edits before OK (null = Cancel).</summary>
    public List<PortalsViewModel> PortalDialogs { get; } = new();

    public Action<PortalsViewModel>? EditPortals { get; set; }

    public Task<bool> ShowPortalsAsync(PortalsViewModel portals)
    {
        PortalDialogs.Add(portals);
        if (EditPortals is null)
        {
            portals.CancelCommand.Execute(null);
            return Task.FromResult(false);
        }
        EditPortals(portals);
        portals.OkCommand.Execute(null);
        return Task.FromResult(portals.Accepted);
    }

    /// <summary>The Link Kinds dialogs shown; <see cref="EditLinkKinds"/> edits before OK (null = Cancel).</summary>
    public List<LinkKindsViewModel> LinkKindDialogs { get; } = new();

    public Action<LinkKindsViewModel>? EditLinkKinds { get; set; }

    public Task<bool> ShowLinkKindsAsync(LinkKindsViewModel kinds)
    {
        LinkKindDialogs.Add(kinds);
        if (EditLinkKinds is null)
        {
            kinds.CancelCommand.Execute(null);
            return Task.FromResult(false);
        }
        EditLinkKinds(kinds);
        kinds.OkCommand.Execute(null);
        return Task.FromResult(kinds.Accepted);
    }

    /// <summary>The Room Types dialogs shown; <see cref="EditRoomKinds"/> edits before OK (null = Cancel).</summary>
    public List<RoomKindsViewModel> RoomKindDialogs { get; } = new();

    public Action<RoomKindsViewModel>? EditRoomKinds { get; set; }

    public Task<bool> ShowRoomKindsAsync(RoomKindsViewModel kinds)
    {
        RoomKindDialogs.Add(kinds);
        if (EditRoomKinds is null)
        {
            kinds.CancelCommand.Execute(null);
            return Task.FromResult(false);
        }
        EditRoomKinds(kinds);
        kinds.OkCommand.Execute(null);
        return Task.FromResult(kinds.Accepted);
    }

    /// <summary>The spreadsheet views shown; <see cref="UseRoomList"/> works with one before it closes.</summary>
    public List<RoomListViewModel> RoomLists { get; } = new();

    public Func<RoomListViewModel, Task>? UseRoomList { get; set; }

    public async Task ShowRoomListAsync(RoomListViewModel rooms)
    {
        RoomLists.Add(rooms);
        if (UseRoomList is { } use) await use(rooms);
    }

    /// <summary>The configuration wizards shown; <see cref="UseConfigWizard"/> works the wizard (null: it is cancelled).</summary>
    public List<MapperConfigWizardViewModel> ConfigWizards { get; } = new();

    public Func<MapperConfigWizardViewModel, Task>? UseConfigWizard { get; set; }

    public async Task ShowMapperConfigWizardAsync(MapperConfigWizardViewModel wizard)
    {
        ConfigWizards.Add(wizard);
        if (UseConfigWizard is { } use) await use(wizard);
        else wizard.CancelCommand.Execute(null);
    }

    /// <summary>Answers for the mapper's pick lists (an index), in order; empty = cancel. <see cref="Picks"/> records them.</summary>
    public Queue<int?> PickAnswers { get; } = new();

    public List<(string Title, IReadOnlyList<string> Choices)> Picks { get; } = new();

    public Task<int?> PickAsync(string title, string caption, IReadOnlyList<string> choices)
    {
        Picks.Add((title, choices));
        return Task.FromResult(PickAnswers.Count > 0 ? PickAnswers.Dequeue() : null);
    }

    /// <summary>Answers for the mapper's confirmations, in order; empty = cancel. <see cref="Confirmations"/> records the questions.</summary>
    public Queue<bool> ConfirmAnswers { get; } = new();

    public List<string> Confirmations { get; } = new();

    public Task<bool> ConfirmAsync(string title, string question, string confirm)
    {
        Confirmations.Add(question);
        return Task.FromResult(ConfirmAnswers.Count > 0 && ConfirmAnswers.Dequeue());
    }

    /// <summary>Answers for script dialogs, in order (a string, a list of indexes, an int, or null = cancel).</summary>
    public Queue<object?> DialogAnswers { get; } = new();

    /// <summary>The dialogs scripts opened: (kind, caption, details).</summary>
    public List<(string Kind, string? Caption, string Details)> Dialogs { get; } = new();

    public List<Uri> OpenedUris { get; } = new();

    public List<string> SavePrompts { get; } = new();

    public Task<string?> PromptAsync(string caption, string? defaultValue, bool password)
    {
        Dialogs.Add(("prompt", caption, defaultValue ?? ""));
        return Task.FromResult(DialogAnswers.Count > 0 ? DialogAnswers.Dequeue() as string : null);
    }

    public Task<IReadOnlyList<int>?> PickAsync(string? caption, IReadOnlyList<PickItem> items, bool multiple)
    {
        Dialogs.Add(("pick", caption, string.Join("|", items.Select(i => i.Caption))));
        return Task.FromResult(DialogAnswers.Count > 0 ? DialogAnswers.Dequeue() as IReadOnlyList<int> : null);
    }

    /// <summary>Fast Walk: walks every queued answer, and stays open (true).</summary>
    public bool ShowFastWalk(object key, string title, Func<IReadOnlyList<WalkPath>> paths, Func<string, string> reverse, Action<string> walk,
        Action closed, bool toggle)
    {
        Dialogs.Add(("walk", title, string.Join("|", paths().Select(p => p.Name + "=" + p.Directions + "/" + reverse(p.Directions)))));
        while (DialogAnswers.Count > 0)
            if (DialogAnswers.Dequeue() is string directions) walk(directions);
        return true;
    }

    public Task<int?> YesNoAsync(string question, IReadOnlyList<DialogButton> buttons)
    {
        Dialogs.Add(("yesno", question, string.Join("|", buttons.Select(b => b.Caption))));
        return Task.FromResult(DialogAnswers.Count > 0 ? DialogAnswers.Dequeue() as int? : null);
    }

    public string? PickResult { get; set; }
    public string? SaveResult { get; set; }
    /// <summary>The Room Properties windows shown (one per opening; a window asked for again while open is reused).</summary>
    public List<RoomPropertiesViewModel> RoomDialogs { get; } = new();

    /// <summary>Leaves a Room Properties window open after <see cref="EditRoomDialog"/> (false: it is closed, as by the user).</summary>
    public bool KeepRoomDialogOpen { get; set; }

    /// <summary>"The user types" into a Room Properties window when it opens (its changes are written as they are made).</summary>
    public Action<RoomPropertiesViewModel>? EditRoomDialog { get; set; }

    public Task<Profile?> ShowSessionsAsync()
    {
        SessionsShown++;
        return Task.FromResult(SessionsAnswers.Count > 0 ? SessionsAnswers.Dequeue() : null);
    }
    /// <summary>The Preferences windows shown.</summary>
    public List<PreferencesViewModel> PreferencesShown { get; } = new();

    /// <summary>"The user edits" the Preferences window, then clicks OK; null leaves it open (nothing is applied).</summary>
    public Action<PreferencesViewModel>? EditPreferences { get; set; }

    public Task ShowPreferencesAsync(PreferencesViewModel preferences)
    {
        PreferencesShown.Add(preferences);
        if (EditPreferences is { } edit)
        {
            edit(preferences);
            preferences.OkCommand.Execute(null);
        }
        return Task.CompletedTask;
    }
    public Task<string?> PickFileAsync(string title, IReadOnlyList<FileFilter> filters) => Task.FromResult(PickResult);

    public Task<string?> PickSaveFileAsync(string title, string suggestedName, IReadOnlyList<FileFilter> filters)
    {
        SavePrompts.Add(suggestedName);
        return Task.FromResult(SaveResult);
    }

    public void ShowRoomProperties(RoomPropertiesViewModel room)
    {
        RoomDialogs.Add(room);
        var closed = false;
        void Close()
        {
            if (closed) return;
            closed = true;
            room.WindowClosed();
        }
        room.CloseRequested += Close; // what the window does
        EditRoomDialog?.Invoke(room);
        if (!KeepRoomDialogOpen) Close();
    }

    public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
    public void OpenUri(Uri uri) => OpenedUris.Add(uri);
    public void Quit() { }

    /// <summary>What File › Print sent to the print dialog: the page, its title and the page colour (colour printing).</summary>
    public List<(string Html, string Title, AzMud.Core.Text.RgbColor? Background)> Prints { get; } = new();

    public Task<string> PrintHtmlAsync(string html, string title, AzMud.Core.Text.RgbColor? pageBackground)
    {
        Prints.Add((html, title, pageBackground));
        return Task.FromResult("The print dialog is open.");
    }

    public List<SettingsEditorViewModel> SettingsEditors { get; } = new();
    public List<HelpViewModel> HelpShown { get; } = new();

    public void ShowSettingsEditor(SettingsEditorViewModel editor) => SettingsEditors.Add(editor);

    public void ShowHelp(HelpViewModel help) => HelpShown.Add(help);

    /// <summary>The Syntax and Compatibility Reports shown (Tools › Check Scripts).</summary>
    public List<ScriptCheckViewModel> ScriptChecks { get; } = new();

    public void ShowScriptCheck(ScriptCheckViewModel report) => ScriptChecks.Add(report);

    /// <summary>The Export Settings dialogs shown; <see cref="ExportPath"/> answers their file picker (null: cancel).</summary>
    public List<ExportSettingsViewModel> Exports { get; } = new();

    public string? ExportPath { get; set; }

    public Task ShowExportSettingsAsync(ExportSettingsViewModel export)
    {
        Exports.Add(export);
        export.PickSaveFile = (_, _, _) => Task.FromResult(ExportPath);
        return ExportPath is null ? Task.CompletedTask : export.ExportCommand.ExecuteAsync(null);
    }

    /// <summary>The Define Macro dialogs shown; <see cref="EditDefineMacro"/> "presses the key and types" before they return.</summary>
    public List<DefineMacroViewModel> DefineMacros { get; } = new();

    public Action<DefineMacroViewModel>? EditDefineMacro { get; set; }

    /// <summary>The colour pickers shown; <see cref="EditColorPicker"/> picks a colour and presses Insert or Cancel.</summary>
    public List<ColorPickerViewModel> ColorPickers { get; } = new();

    public Action<ColorPickerViewModel>? EditColorPicker { get; set; }

    public Task<string?> PickColorAsync(ColorPickerViewModel picker)
    {
        ColorPickers.Add(picker);
        EditColorPicker?.Invoke(picker);
        return Task.FromResult(picker.Result);
    }

    public Task ShowDefineMacroAsync(DefineMacroViewModel macro)
    {
        DefineMacros.Add(macro);
        EditDefineMacro?.Invoke(macro);
        return Task.CompletedTask;
    }

    /// <summary>The Window Options dialogs shown; <see cref="EditWindowOptions"/> changes them and presses Save or Cancel.</summary>
    public List<WindowOptionsViewModel> WindowOptions { get; } = new();

    public Action<WindowOptionsViewModel>? EditWindowOptions { get; set; }

    public Task ShowWindowOptionsAsync(WindowOptionsViewModel options)
    {
        WindowOptions.Add(options);
        EditWindowOptions?.Invoke(options);
        return Task.CompletedTask;
    }

    /// <summary>The command editors shown; <see cref="EditCommandEditor"/> edits the text and presses Send or Cancel.</summary>
    public List<CommandEditorViewModel> CommandEditors { get; } = new();

    public Action<CommandEditorViewModel>? EditCommandEditor { get; set; }

    public Task ShowCommandEditorAsync(CommandEditorViewModel editor)
    {
        CommandEditors.Add(editor);
        EditCommandEditor?.Invoke(editor);
        return Task.CompletedTask;
    }

    /// <summary>The MCP simpleedit editors shown.</summary>
    public List<McpEditorViewModel> McpEditors { get; } = new();

    public void ShowMcpEditor(McpEditorViewModel editor) => McpEditors.Add(editor);

    /// <summary>The reports shown (the Compatibility Report after an import).</summary>
    public List<ReportViewModel> Reports { get; } = new();

    public Task ShowReportAsync(ReportViewModel report)
    {
        Reports.Add(report);
        return Task.CompletedTask;
    }
}

/// <summary>An <see cref="AzMud.App.Sound.ISoundPlayer"/> that records what it plays; the test ends each playback.</summary>
public sealed class FakeSoundPlayer : AzMud.App.Sound.ISoundPlayer
{
    public List<FakePlayback> Played { get; } = new();
    public int Beeps { get; private set; }
    public bool IsAvailable => true;

    /// <summary>Playbacks that have not finished or been stopped.</summary>
    public IEnumerable<FakePlayback> Playing => Played.Where(p => !p.Completion.IsCompleted);

    public AzMud.App.Sound.ISoundPlayback? Play(string path, int volume)
    {
        var p = new FakePlayback(path, volume);
        lock (Played) Played.Add(p);
        return p;
    }

    public void Beep() => Beeps++;

    /// <summary>The numbers of #BEEP n (Windows event sounds).</summary>
    public List<int> EventBeeps { get; } = new();

    public void Beep(int sound) => EventBeeps.Add(sound);
}

public sealed class FakePlayback(string path, int volume) : AzMud.App.Sound.ISoundPlayback
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Path { get; } = path;
    public int Volume { get; } = volume;
    public bool Stopped { get; private set; }
    public bool Paused { get; private set; }
    public Task Completion => _done.Task;

    /// <summary>The file played to its end.</summary>
    public void Finish() => _done.TrySetResult();

    public void Stop()
    {
        Stopped = true;
        _done.TrySetResult();
    }

    public void Pause() => Paused = true;
    public void Resume() => Paused = false;
    public void Dispose() { }
}

/// <summary>An HTTP handler that answers from a dictionary of URL → bytes (404 otherwise) and records the requests.</summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    public Dictionary<string, byte[]> Responses { get; } = new();
    public List<string> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Requests) Requests.Add(url);
        return Task.FromResult(Responses.TryGetValue(url, out var body)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
            : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}

/// <summary>An in-memory clipboard for %clip.</summary>
public sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; set; }
    public string? GetText() => Text;
    public void SetText(string text) => Text = text;
}

/// <summary>An <see cref="IMudSession"/> whose events the test raises (from any thread).</summary>
public sealed class FakeMudSession(Profile profile) : IMudSession
{
    public Profile Profile { get; } = profile;
    public bool IsConnected { get; set; }
    public List<string> Submitted { get; } = new();

    public event EventHandler<StyledLine>? LineAdded;
    public event EventHandler<StyledLine?>? PromptUpdated;
    public event EventHandler? OutputCleared;
    public event EventHandler? Connected;
    public event EventHandler<string?>? Disconnected;
    public event EventHandler<bool>? EchoModeChanged;
    public event EventHandler<string>? StatusChanged;

    public void RaiseLine(string text) => LineAdded?.Invoke(this, new StyledLine(text));
    public void RaisePrompt(string? text) => PromptUpdated?.Invoke(this, text is null ? null : new StyledLine(text));
    public void RaiseCleared() => OutputCleared?.Invoke(this, EventArgs.Empty);
    public void RaiseConnected() => Connected?.Invoke(this, EventArgs.Empty);
    public void RaiseDisconnected(string? reason) => Disconnected?.Invoke(this, reason);
    public void RaiseEcho(bool password) => EchoModeChanged?.Invoke(this, password);
    public void RaiseStatus(string text) => StatusChanged?.Invoke(this, text);

    public void Connect(string host, int port) { }
    public void Disconnect() { }
    public void SubmitInput(string text) => Submitted.Add(text);
    public void RunScript(string code, ScriptLanguage language) { }
    public void SetWindowSize(int columns, int rows) { }
    public void NotifySettingsChanged(SettingItem? item = null) { }
    public void Dispose() { }
}

public sealed class FakeSessionFactory(Func<Profile, IMudSession> create) : ISessionFactory
{
    public IMudSession Create(Profile profile) => create(profile);
}

/// <summary>A temporary directory, deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azmud-app-tests-" + Guid.NewGuid().ToString("N"));

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public static class Ui
{
    /// <summary>Pumps the UI thread until <paramref name="condition"/> holds (fails after <paramref name="timeoutMs"/>).</summary>
    public static async Task WaitUntil(Func<bool> condition, int timeoutMs = 10_000, string? what = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) Assert.Fail($"Timed out waiting for {what ?? "condition"}.");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
    }

    /// <summary>Runs all queued UI jobs (including Background ones).</summary>
    public static void Drain()
    {
        for (var i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A main view model with in-memory stores (profiles, preferences, layouts: <paramref name="layouts"/> or a new one).</summary>
    public static MainWindowViewModel CreateMainViewModel(ISessionFactory factory, FakeWindowService? windows = null,
        MemoryPreferencesStore? preferences = null, MemoryProfileStore? store = null, AzMud.App.Docking.ILayoutStore? layouts = null) =>
        new(new ProfileLibrary(store ?? new MemoryProfileStore()), factory, windows ?? new FakeWindowService(),
            new UnavailableImportService(), preferences ?? new MemoryPreferencesStore())
        {
            Layouts = layouts ?? new AzMud.App.Docking.MemoryLayoutStore(),
        };
}

/// <summary>Keeps headless renders when AZMUD_TEST_SHOTS is set (a folder).</summary>
public static class TestShots
{
    public static void Save(Avalonia.Media.Imaging.WriteableBitmap frame, string name)
    {
        if (Environment.GetEnvironmentVariable("AZMUD_TEST_SHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        frame.Save(System.IO.Path.Combine(dir, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
