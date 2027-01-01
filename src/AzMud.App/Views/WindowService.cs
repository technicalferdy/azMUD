using AzMud.App.Services;
using AzMud.App.ViewModels;
using AzMud.Core.Scripting;
using Profile = AzMud.Core.Model.Profile;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using AvaloniaApplication = Avalonia.Application;

namespace AzMud.App.Views;

/// <summary><see cref="IWindowService"/> and the script dialogs for the desktop: dialogs are owned by the main window.</summary>
public sealed partial class WindowService(Window owner, ProfileLibrary library) : IWindowService, IScriptDialogService
{
    private readonly Dictionary<object, Window> _open = new();

    /// <summary>
    /// The owner of dialogs and pickers: the active session's own window while it is torn off (the dialog belongs to that
    /// session and opens over it), else the main window. Windows that stay open (Help, the Syntax and Compatibility
    /// Report) are the main window's.
    /// </summary>
    private Window Owner => (owner as MainWindow)?.ActiveSessionWindow ?? owner;

    public async Task<Profile?> ShowSessionsAsync() => (await ChooseSessionAsync())?.Profile;

    /// <summary>The sessions list: the session to open (connected or offline), or null.</summary>
    public async Task<SessionChoice?> ChooseSessionAsync()
    {
        var current = (owner.DataContext as MainWindowViewModel)?.Session?.Profile;
        var shell = owner.DataContext as MainWindowViewModel;
        var vm = new SessionsViewModel(library, current)
        {
            DefaultPackages = shell?.Prefs.Get("DefPackages", null).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [],
        };
        if (shell is not null)
        {
            // cMUD's folders and Show All, kept in the preferences.
            vm.LoadFolders(shell.Preferences.SessionFolders, shell.Preferences.SessionsShowAll);
            vm.SaveFolders = (folders, showAll) =>
            {
                shell.Preferences.SessionFolders = [.. folders];
                shell.Preferences.SessionsShowAll = showAll;
                shell.SavePreferences();
            };
        }
        var dialog = new SessionsWindow { DataContext = vm };
        // "Prompt for password": Touch ID or the Mac's password, else the session's password in a popup over the list.
        vm.Unlock = (profile, access) => SessionProtection.UnlockAsync(profile, library.EnsurePassword(profile), access, shell?.SystemAuthenticator,
            caption => ScriptDialogs.CreatePrompt(caption, null, password: true).ShowDialog<string?>(dialog));
        vm.PickFile = async (title, filters) =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
        vm.Ask = (question, buttons) =>
            ScriptDialogs.CreateYesNo(question, buttons.Select((b, i) => new DialogButton(b, IsDefault: i == 0)).ToList()).ShowDialog<int?>(dialog);
        vm.CloseRequested += profile => dialog.Close(profile);
        dialog.Closing += (_, e) =>
        {
            // The window's close button with unsaved edits: ask Save / Discard / Cancel first.
            if (vm.CanCloseNow) return;
            e.Cancel = true;
            vm.CloseCommand.Execute(null);
        };
        var chosen = await dialog.ShowDialog<Profile?>(Owner);
        return chosen is null ? null : vm.Choice ?? new SessionChoice(chosen);
    }

    public void ShowHelp(HelpViewModel help) => ShowTool(help, () => new HelpWindow { DataContext = help });

    public async Task ShowReportAsync(ReportViewModel report)
    {
        var dialog = new ReportWindow { DataContext = report };
        report.SetClipboard = text => _ = dialog.Clipboard?.SetTextAsync(text);
        report.PickSaveFile = async (title, suggested, filters) =>
        {
            var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggested,
                ShowOverwritePrompt = true,
                FileTypeChoices = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return file?.TryGetLocalPath();
        };
        report.CloseRequested += (_, _) => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public void ShowScriptCheck(ScriptCheckViewModel report) =>
        ShowTool(typeof(ScriptCheckViewModel), () =>
        {
            var w = new ScriptCheckWindow { DataContext = report };
            report.SetClipboard = text => _ = w.Clipboard?.SetTextAsync(text);
            report.PickSaveFile = async (title, suggested, filters) =>
            {
                var file = await w.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = title,
                    SuggestedFileName = suggested,
                    ShowOverwritePrompt = true,
                    FileTypeChoices = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
                });
                return file?.TryGetLocalPath();
            };
            return w;
        });

    public Task<string?> PickColorAsync(ColorPickerViewModel picker) => PickColorAsync(picker, Owner);

    /// <summary>The colour picker over <paramref name="over"/> (the package editor's own window, for its scripts).</summary>
    public static async Task<string?> PickColorAsync(ColorPickerViewModel picker, Window over) =>
        await new ColorPickerWindow { DataContext = picker }.ShowDialog<string?>(over);

    public async Task ShowDefineMacroAsync(DefineMacroViewModel macro)
    {
        var dialog = new DefineMacroWindow { DataContext = macro };
        await dialog.ShowDialog(Owner);
    }

    public async Task ShowWindowFontAsync(WindowFontViewModel font)
    {
        var dialog = new WindowFontWindow(font);
        font.CloseRequested += (_, _) => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public async Task ShowWindowOptionsAsync(WindowOptionsViewModel options)
    {
        var dialog = new WindowOptionsWindow { DataContext = options };
        options.CloseRequested += (_, _) => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public async Task ShowCommandEditorAsync(CommandEditorViewModel editor)
    {
        var dialog = new CommandEditorWindow { DataContext = editor };
        await dialog.ShowDialog(Owner);
    }

    public async Task ShowExportSettingsAsync(ExportSettingsViewModel export)
    {
        var dialog = new ExportSettingsWindow { DataContext = export };
        export.PickSaveFile = async (title, suggested, filters) =>
        {
            var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggested,
                ShowOverwritePrompt = true,
                FileTypeChoices = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return file?.TryGetLocalPath();
        };
        export.CloseRequested += (_, _) => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public async Task ShowPreferencesAsync(PreferencesViewModel preferences)
    {
        var dialog = new PreferencesWindow { DataContext = preferences };
        preferences.CloseRequested += _ => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public Task<string?> PickAppIconAsync(string current)
    {
        // Over the window in front: the Preferences window, when its App icon row asks.
        var front = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible);
        return AppIconPickerWindow.ChooseAsync(front ?? Owner, current);
    }

    public async Task<string?> PickFileAsync(string title, IReadOnlyList<FileFilter> filters)
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, IReadOnlyList<FileFilter> filters)
    {
        var file = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            ShowOverwritePrompt = true,
            FileTypeChoices = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Room Properties: an owned window, not modal (as cMUD's), so that rooms can be picked on the map while it is open.</summary>
    public void ShowRoomProperties(RoomPropertiesViewModel room)
    {
        var window = new RoomPropertiesWindow { DataContext = room };
        room.CloseRequested += window.Close;
        room.ActivateRequested += window.Activate;
        window.Closed += (_, _) => room.WindowClosed();
        window.Show(MapperOwner());
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    ok,
                },
            },
        };
        ok.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public Task<string?> PromptAsync(string caption, string? defaultValue, bool password) =>
        ScriptDialog<string?>(ScriptDialogs.CreatePrompt(caption, defaultValue, password));

    public Task<IReadOnlyList<int>?> PickAsync(string? caption, IReadOnlyList<PickItem> items, bool multiple) =>
        ScriptDialog<IReadOnlyList<int>?>(ScriptDialogs.CreatePick(caption, items, multiple));

    public Task<int?> YesNoAsync(string question, IReadOnlyList<DialogButton> buttons) =>
        ScriptDialog<int?>(ScriptDialogs.CreateYesNo(question, buttons));

    /// <summary>Shows a script dialog, modal to the main window; the script awaits the answer.</summary>
    private Task<T> ScriptDialog<T>(Window dialog) => dialog.ShowDialog<T>(Owner);

    public void OpenUri(Uri uri) => _ = Owner.Launcher.LaunchUriAsync(uri);

    /// <summary>
    /// File › Print. macOS: the system print dialog, a sheet on the main window (<see cref="MacWindows.PrintHtml"/>).
    /// Elsewhere, or when AppKit could not lay the page out: the page is written to a temporary file and opened in the
    /// default browser, whose Print prints it (Avalonia has no printing of its own).
    /// </summary>
    public async Task<string> PrintHtmlAsync(string html, string title, AzMud.Core.Text.RgbColor? pageBackground)
    {
        var background = pageBackground is { } bg ? (bg.R / 255.0, bg.G / 255.0, bg.B / 255.0) : ((double, double, double)?)null;
        if (MacWindows.PrintHtml(Owner, html, title, background)) return "The print dialog is open.";
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "azMUD-print")).FullName;
            var name = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ' ' ? '-' : c));
            var path = Path.Combine(folder, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.html");
            await File.WriteAllTextAsync(path, html, new System.Text.UTF8Encoding(false));
            if (!await Owner.Launcher.LaunchUriAsync(new Uri(path))) return $"Could not open {path} to print it.";
            return "Opened in the browser: print it from there.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not print: {ex.Message}";
        }
    }

    public void Quit()
    {
        if (AvaloniaApplication.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// <summary>Shows a modeless tool window for <paramref name="key"/>, re-activating it if already open.</summary>
    public void ShowMcpEditor(McpEditorViewModel editor)
    {
        var window = new McpEditorWindow { DataContext = editor };
        window.Show(owner);
    }

    public void ShowLogViewer(LogViewerViewModel log)
    {
        var window = new LogViewerWindow { DataContext = log };
        window.Show(owner);
    }

    public async Task ShowSoundListAsync(SoundListViewModel sounds)
    {
        var dialog = new SoundListWindow { DataContext = sounds };
        sounds.CloseRequested += () => dialog.Close();
        await dialog.ShowDialog(Owner);
    }

    public bool ToggleToolWindow(object key, string title, Func<object> content, Action? closed = null)
    {
        if (_open.TryGetValue(key, out var existing))
        {
            existing.Close();
            return false;
        }
        ShowTool(key, () =>
        {
            var window = new Window
            {
                Title = title, Content = content(), Width = 380, Height = 700, MinWidth = 300, MinHeight = 360,
                Icon = owner.Icon,
            };
            if (closed is not null) window.Closed += (_, _) => closed();
            StayWithGame(window, "tool", 380);
            return window;
        });
        return true;
    }

    public bool ShowFastWalk(object key, string title, Func<IReadOnlyList<WalkPath>> paths, Func<string, string> reverse, Action<string> walk,
        Action closed, bool toggle)
    {
        if (_open.TryGetValue(key, out var existing) && (toggle || existing.IsActive))
        {
            existing.Close();
            return false;
        }
        ShowTool(key, () =>
        {
            var window = ScriptDialogs.CreateWalk(paths, reverse, directions =>
            {
                walk(directions);
                // The keyboard goes back to the game; the window stays where it is, in front.
                Owner.Activate();
                (owner as MainWindow)?.FocusCommandLine();
            });
            window.Title = title;
            window.Icon = owner.Icon;
            window.Closed += (_, _) => closed();
            StayWithGame(window, "fastwalk", window.Width);
            return window;
        });
        return true;
    }

    /// <summary>Where the windows that stay with the game were left, until azMUD quits.</summary>
    private readonly Dictionary<string, PixelPoint> _places = new();

    /// <summary>
    /// A window used while playing (Level Up, Fast Walk): in front of azMUD's own windows when they are clicked, not of other
    /// applications (as a floating panel's Stay on Top), at the right of the main window the first time, then where it
    /// was left. The main window stays usable, and keys typed here outside a text box reach the macros and the command line.
    /// </summary>
    private void StayWithGame(Window window, string place, double width)
    {
        void Follow(object? sender, EventArgs e) => window.Topmost = AppActivation.IsActive;
        window.Topmost = true;
        AppActivation.Changed += Follow;
        window.Closing += (_, _) => _places[place] = window.Position;
        window.Closed += (_, _) => AppActivation.Changed -= Follow;

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        var scale = owner.DesktopScaling;
        var step = _open.Count * 36; // beside what is open already, not exactly over it
        window.Position = _places.TryGetValue(place, out var left) && owner.Screens.ScreenFromPoint(left) is not null
            ? left
            : new PixelPoint(owner.Position.X + (int)(Math.Max(0, owner.Bounds.Width - width - 24 - step) * scale), owner.Position.Y + (int)((110 + step) * scale));

        if (owner is not MainWindow main) return;
        // After the window's own controls (a button's Enter, a list's arrows): what they leave.
        window.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) => main.RouteFloatingKey(e, window), Avalonia.Interactivity.RoutingStrategies.Bubble);
        window.AddHandler(Avalonia.Input.InputElement.TextInputEvent, (_, e) => main.RouteFloatingText(e, window), Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    private void ShowTool(object key, Func<Window> create)
    {
        if (_open.TryGetValue(key, out var existing))
        {
            if (!existing.IsVisible) existing.Show();
            existing.Activate();
            return;
        }
        var window = create();
        _open[key] = window;
        window.Closed += (_, _) => _open.Remove(key);
        window.Show();
    }
}
