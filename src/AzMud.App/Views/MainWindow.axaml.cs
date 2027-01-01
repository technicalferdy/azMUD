using Avalonia.VisualTree;
using AzMud.App.Input;
using AzMud.App.Output;
using AzMud.App.Services;
using AzMud.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AzMud.App.Views;

/// <summary>
/// View glue only: key routing to macros and the active session tab, focus management, clipboard/edit actions and the
/// window icon (%iconstate).
/// </summary>
public partial class MainWindow : Window, IEditActions, IClipboardService
{
    private static readonly KeyModifiers Primary = PlatformInfo.IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control;
    private MainWindowViewModel? _subscribed;
    // The badged icons of the picked app icon (AppIcons.Current), by %iconstate; rebuilt when the app icon changes.
    private readonly Dictionary<int, WindowIcon> _stateIcons = new();

    public MainWindow()
    {
        InitializeComponent();
        if (PlatformInfo.IsMacOS) Classes.Add("mac");

        // Tunnel so macros see keys before the command line does (zMUD semantics).
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        // Character mode: what is typed in the output goes to the MUD as it is typed.
        AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
        Opened += (_, _) => FocusTypingTarget();
        Activated += (_, _) => OnMainActivated(); // MainWindow.SessionWindows.cs
        if (PlatformInfo.IsMacOS)
        {
            // The traffic lights in the toolbar's middle, a little in from the edge (AppKit puts them back on layout).
            Opened += (_, _) => PlaceTrafficLights();
            Resized += (_, _) => PlaceTrafficLights();
            Activated += (_, _) => PlaceTrafficLights();
            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty) Dispatcher.UIThread.Post(PlaceTrafficLights, DispatcherPriority.Background);
            };
            TitleBar.PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty) PlaceTrafficLights();
            };
        }
        AttachTabDragging();
        FocusedPaneMenuBar.Attach(this); // macOS: the docked package editor's menus while it has the keyboard
        // The app icon (AppIcon) changed: the badged icons are of the old one.
        AppIcons.Changed += OnAppIconChanged;
        Closed += (_, _) => AppIcons.Changed -= OnAppIconChanged;
        SessionsFlyout.Opening += (_, _) => FillSessionsFlyout();
        // macOS: the client area covers the title bar, so the toolbar and the tab strip's empty space move the window.
        if (PlatformInfo.IsMacOS)
        {
            TitleBar.PointerPressed += OnTitleAreaPressed;
            SessionTabsBar.PointerPressed += OnTitleAreaPressed;
        }
    }

    /// <summary>
    /// A press on an empty part of the title bar or the tab strip (not on a button or a tab) drags the window, as a Mac
    /// title bar does (a trackpad's three-finger drag arrives as the same press and move); a double-click zooms it.
    /// </summary>
    private void OnTitleAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsOnControl(e.Source)) return;
        if (e.ClickCount == 2) Zoom();
        else BeginMoveDrag(e);
        e.Handled = true;
    }

    /// <summary>The press landed on something that handles clicks itself (a button, a tab, a text box).</summary>
    internal static bool IsOnControl(object? source) =>
        source is Avalonia.Visual v && v.GetSelfAndVisualAncestors().Any(a => a is Button or TextBox or ComboBox or MenuItem);

    private MenuFlyout SessionsFlyout => (MenuFlyout)SessionsButton.Flyout!;

    /// <summary>The toolbar's Sessions ▾: the saved sessions (click one to open it), then Reconnect and Disconnect.</summary>
    private void FillSessionsFlyout()
    {
        SessionsFlyout.Items.Clear();
        if (ViewModel is not { } vm) return;
        SessionsFlyout.Items.Add(new MenuItem { Header = "Open Session…", Command = vm.ConnectCommand });
        var profiles = vm.Library.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (profiles.Count > 0) SessionsFlyout.Items.Add(new Separator());
        foreach (var profile in profiles)
            SessionsFlyout.Items.Add(new MenuItem { Header = profile.Name, Command = vm.OpenProfileCommand, CommandParameter = profile });
        SessionsFlyout.Items.Add(new Separator());
        SessionsFlyout.Items.Add(new MenuItem { Header = "Reconnect", Command = vm.ReconnectCommand });
        SessionsFlyout.Items.Add(new MenuItem { Header = "Disconnect", Command = vm.DisconnectCommand });
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is { } old)
        {
            old.ActiveSessionChanged -= OnActiveSessionChanged;
            old.InputFocusRequested -= OnInputFocusRequested;
            old.IconStateChanged -= OnIconStateChanged;
            old.PropertyChanged -= OnWindowPreferenceChanged;
            if (ReferenceEquals(old.Clipboard, this)) old.Clipboard = null;
        }
        _subscribed = ViewModel;
        AttachViews(ViewModel); // MainWindow.SessionWindows.cs
        if (ViewModel is not { } vm) return;
        var menu = MainMenu.BuildWindowMenu(vm, this);
        NativeMenu.SetMenu(this, menu);
        vm.MenuPathRunner = path => MainMenu.ExecutePath(menu, path); // #MENU {File|Exit}
        vm.ActiveSessionChanged += OnActiveSessionChanged;
        vm.InputFocusRequested += OnInputFocusRequested;
        vm.IconStateChanged += OnIconStateChanged;
        vm.PropertyChanged += OnWindowPreferenceChanged;
        vm.Clipboard = this;
        vm.IsAppInFront = () => AppActivation.IsActive;
        ApplyWindowPreferences();
    }

    // ------------------------------------------------------------------ Stay on Top and Transparency

    /// <summary>
    /// Window › Stay on Top: topmost while it is on and azMUD is the active application, so the main window stays above
    /// azMUD's other windows but not above other applications' (as a pinned floating panel, <see cref="ToolHostWindow"/>).
    /// Window › Transparency (<c>%pref(Alpha)</c>): the whole window's opacity (<see cref="WindowOpacity"/>).
    /// </summary>
    private void ApplyWindowPreferences()
    {
        if (ViewModel is not { } vm) return;
        Topmost = vm.IsStayOnTop && AppActivation.IsActive;
        WindowOpacity.Set(this, WindowOpacity.FromAlpha(vm.WindowAlpha));
    }

    private void OnWindowPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.IsStayOnTop) or nameof(MainWindowViewModel.WindowAlpha)) ApplyWindowPreferences();
    }

    private void OnAppActivationChanged(object? sender, EventArgs e)
    {
        ApplyWindowPreferences();
        ViewModel?.OnAppActivated(); // the tabs shown are seen (Activity)
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        AppActivation.Ensure();
        AppActivation.Changed += OnAppActivationChanged;
        ApplyWindowPreferences();
    }

    protected override void OnClosed(EventArgs e)
    {
        AppActivation.Changed -= OnAppActivationChanged;
        CloseSessionWindows(); // they are not owned by this window: the app quits with it
        base.OnClosed(e);
    }

    private void OnActiveSessionChanged(object? sender, EventArgs e)
    {
        BringActiveSessionForward(); // MainWindow.SessionWindows.cs
        FocusTypingTarget();
    }

    private void OnInputFocusRequested(object? sender, EventArgs e) => FocusCommandLine();

    /// <summary>Left inset of the traffic lights in the toolbar (points), as apps with a unified toolbar have them.</summary>
    internal const double TrafficLightsLeft = 20;

    private void PlaceTrafficLights()
    {
        if (TitleBar.IsVisible && TitleBar.Bounds.Height > 0) MacWindows.PlaceTrafficLights(this, TitleBar.Bounds.Height, TrafficLightsLeft);
    }

    internal void FocusCommandLine() => Dispatcher.UIThread.Post(() => ActiveView?.Document?.CommandInput.Focus(), DispatcherPriority.Input);

    /// <summary>The command line, or in character mode the output when it had the keyboard last.</summary>
    private void FocusTypingTarget() => Dispatcher.UIThread.Post(() =>
    {
        // (Not while the package editor, docked here, has the keyboard: a click in it may have just given it.)
        if (!IsKeyOwningPaneFocused(this)) ActiveView?.Document?.FocusTypingTarget();
    }, DispatcherPriority.Input);

    /// <summary>The active session's view (in this window or in the session's own), or null before it is made.</summary>
    public SessionView? ActiveView => ViewOf(ViewModel?.Active);

    /// <summary>The views of all sessions, in tab order (tests, screenshot tour).</summary>
    public IEnumerable<SessionView> SessionViews => (ViewModel?.Sessions ?? []).Select(ViewOf).OfType<SessionView>();

    /// <summary>Focuses <paramref name="session"/>'s typing target (its window was activated).</summary>
    internal void FocusSessionTypingTarget(SessionViewModel session) =>
        Dispatcher.UIThread.Post(() => ViewOf(session)?.Document?.FocusTypingTarget(), DispatcherPriority.Input);

    /// <summary>The active tab's map panel when it is shown, docked or floating (tests, screenshot tour).</summary>
    public MapPanel? MapPanel => ActiveView?.MapPanel;

    /// <summary>The status bar (of the tab this window shows).</summary>
    public SessionStatusBar WindowStatusBar => StatusBar;

    /// <summary>The session tab strip.</summary>
    public ItemsControl SessionTabStrip => SessionTabs;

    /// <summary>Focus is in the command line or the output (not the find box, a named window or the map).</summary>
    private static bool IsCommandLineOrOutputFocused(SessionView view)
    {
        var focused = TopLevel.GetTopLevel(view)?.FocusManager?.GetFocusedElement() as Avalonia.Visual;
        if (focused is null) return true;
        return ReferenceEquals(focused, view.CommandInput) || view.CommandInput.IsVisualAncestorOf(focused)
               || ReferenceEquals(focused, view.Output) || view.Output.IsVisualAncestorOf(focused);
    }

    /// <summary>Focus (in <paramref name="window"/>) is in a tool that handles its own keys (the map, the debugger's controls).</summary>
    private static bool IsToolWithKeysFocused(TopLevel window)
    {
        var focused = window.FocusManager?.GetFocusedElement() as Avalonia.Visual;
        return focused is not null && focused.GetSelfAndVisualAncestors().Any(v => v is Views.MapPanel or DebuggerView);
    }

    /// <summary>Focus (in <paramref name="window"/>) is in a text box of its own (a search box, the map's fields).</summary>
    private static bool IsTextBoxFocused(TopLevel window) => window.FocusManager?.GetFocusedElement() is TextBox;

    /// <summary>
    /// Focus (in <paramref name="window"/>) is in a pane that has all its keys to itself, as a window of its own would: the
    /// package editor, docked here or floating (its shortcuts, its tree's keys, its scripts' typing). Neither the macros
    /// nor the command line get them.
    /// </summary>
    internal static bool IsKeyOwningPaneFocused(TopLevel window) =>
        window.FocusManager?.GetFocusedElement() is Avalonia.Visual focused && focused.FindAncestorOfType<SettingsEditorView>(includeSelf: true) is not null;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Unsaved package-editor edits: ask first (Save / Discard / Cancel), then close again.
        if (ViewModel is { QuitConfirmed: false, HasUnsavedEdits: true } vm)
        {
            e.Cancel = true;
            _ = CloseAfterAskingAsync(vm);
            return;
        }
        base.OnClosing(e);
        // Before the floating windows close with this one: every tab saves its layout as it is now.
        if (!e.Cancel) ViewModel?.PrepareForShutdown();
    }

    private async Task CloseAfterAskingAsync(MainWindowViewModel vm)
    {
        try
        {
            if (!await vm.ResolveUnsavedEditsAsync()) return;
            vm.QuitConfirmed = true;
            Close();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("closing the window", ex);
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // Keys typed here go to the tab this window shows.
        if (ViewModel is { } vm && !ReferenceEquals(vm.Active, vm.MainTab)) vm.Activate(vm.MainTab);
        RouteKey(e, this, floating: false);
    }

    /// <summary>A key typed in a session's own window: it reaches that session's macros and command line.</summary>
    internal void RouteSessionKey(KeyEventArgs e, SessionWindow window)
    {
        if (ViewModel is not { } vm) return;
        if (!ReferenceEquals(vm.Active, window.Session)) vm.Activate(window.Session);
        RouteKey(e, window, floating: false);
    }

    /// <summary>Text typed in a session's own window (character mode sends it to the MUD at once).</summary>
    internal void RouteSessionText(TextInputEventArgs e, SessionWindow window)
    {
        if (ViewModel is { } vm && !ReferenceEquals(vm.Active, window.Session)) vm.Activate(window.Session);
        OnPreviewTextInput(window, e);
    }

    /// <summary>Character mode: text typed while the output has the keyboard goes to the MUD at once (control characters are sent by their keys).</summary>
    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Handled || ViewModel is not { } vm || ActiveView is not { Document: { IsCharTyping: true } }) return;
        var text = new string((e.Text ?? "").Where(c => !char.IsControl(c)).ToArray());
        if (text.Length > 0) vm.Active.SendKeys(text);
        e.Handled = true;
    }

    /// <summary>
    /// A key typed in a floating dock window (a floating map or capture window): it reaches the macros and the command
    /// line as in the main window, unless a text box or a tool with its own keys (the map) has the focus there. Typing
    /// moves the focus to the main window's command line and the key goes on to it.
    /// </summary>
    internal void RouteFloatingKey(KeyEventArgs e, TopLevel floating) => RouteKey(e, floating, floating: true);

    /// <summary>Text typed in a floating dock window outside its own text boxes goes to the command line.</summary>
    internal void RouteFloatingText(TextInputEventArgs e, TopLevel floating)
    {
        if (e.Handled || string.IsNullOrEmpty(e.Text) || IsTextBoxFocused(floating) || IsKeyOwningPaneFocused(floating) || ActiveView is not { Document: not null } view) return;
        ForwardToCommandLine(view, new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = e.Text });
        e.Handled = true;
    }

    /// <summary>Activates the session's window (this one or its own), focuses the command line and gives it the event (a key or typed text).</summary>
    private static void ForwardToCommandLine(SessionView view, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(view) is Window { IsActive: false } window) window.Activate();
        view.CommandInput.Focus();
        view.CommandInput.RaiseEvent(e);
    }

    private void RouteKey(KeyEventArgs e, TopLevel source, bool floating)
    {
        if (ViewModel is not { } vm || ActiveView is not { Document: not null } view) return;
        // The package editor's keys are its own (it handles them as they reach it), wherever it is docked.
        if (IsKeyOwningPaneFocused(source)) return;
        var session = vm.Active;
        // A floating window's own text boxes (the map's search) keep their keys, and so does a text box docked in this
        // window that isn't the session's (the Claude chat box, a tool's search): ⌘C/⌘A/⌘V are its own there.
        if (floating && IsTextBoxFocused(source)) return;
        if (!floating && OtherTextFocused(source, view) is not null) return;

        // cMUD's character mode: Shift+Tab moves between the output and the command line; while the output has the
        // keyboard, keys go to the MUD as they are pressed.
        if (!floating && session.CharMode)
        {
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift && IsCommandLineOrOutputFocused(view))
            {
                view.Document.ToggleCharTyping();
                e.Handled = true;
                return;
            }
            if (view.Document.IsCharTyping)
            {
                switch (session.RouteCharacterKey(e.Key, e.KeyModifiers, KeyNames.FromKeyEvent(e)))
                {
                    case CharacterKeyRoute.Handled:
                        e.Handled = true;
                        return;
                    case CharacterKeyRoute.Text:
                        return; // its text follows as text input (OnPreviewTextInput)
                }
            }
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // zMUD/cMUD: while scrolled back, ESC first returns to the latest output (closing the split view) and
            // does nothing else.
            if (view.Output.Main.IsScrolledBack && (floating || IsCommandLineOrOutputFocused(view)))
            {
                view.Output.ScrollToEnd();
                e.Handled = true;
                return;
            }
            // Otherwise it aborts running scripts (cMUD); the key still reaches the command line, which clears its text.
            vm.AbortScripts();
        }

        // Ctrl+` switches the command line between zScript and Lua (cMUD).
        if (e.Key is Key.OemTilde or Key.Oem8 && e.KeyModifiers == KeyModifiers.Control)
        {
            session.ToggleLuaModeCommand.Execute(null);
            view.CommandInput.Focus();
            e.Handled = true;
            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab: the next / previous session tab.
        if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.Control)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.PreviousSessionCommand.Execute(null);
            else vm.NextSessionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // The find bar handles its own keys.
        if (!floating && view.FindTextBox.IsFocused) return;

        // Copy from the output when the command line has no selection of its own.
        if (!floating && e.Key == Key.C && e.KeyModifiers == Primary && view.CopyFromOutput)
        {
            _ = view.Output.CopySelectionAsync();
            e.Handled = true;
            return;
        }

        if (KeyNames.FromKeyEvent(e) is { } keyName && session.MacroHandler.HandleKey(keyName))
        {
            e.Handled = true;
            return;
        }

        // cMUD's "Ctrl-Alt-key sends Ctrl-key" (CtrlAlt; ⌃⌥ on a Mac): the control code goes to the MUD at once.
        if (session.SendCtrlAltKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        // cMUD's command-line keys (a macro on the key, handled above, wins): F1 = help on the command line's word,
        // Ctrl+R = toggle parsing, Ctrl+K = check syntax.
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
        {
            session.ShowHelpForCommandLine();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control)
        {
            session.ToggleParsing();
            e.Handled = true;
            return;
        }
        // Ctrl+K: check the command line's syntax (cMUD); the caret goes to the first problem.
        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
        {
            if (session.CheckCommandLineSyntax() is { } offset)
            {
                view.CommandInput.Focus();
                view.CommandInput.CaretIndex = Math.Clamp(offset, 0, view.CommandInput.Text?.Length ?? 0);
            }
            e.Handled = true;
            return;
        }

        // A docked map (or the debugger) has keyboard focus: let it handle its keys (levels, zoom, panning).
        if (IsToolWithKeysFocused(source)) return;

        // Ctrl+Z (cMUD's Freeze) on every system, the Control key on a Mac too: ends the split, or else holds the output
        // still. It is not Undo in the command line, on Windows and Linux either (as in cMUD).
        if (e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control)
        {
            if (view.Output.IsScrolledBack)
            {
                session.SetFrozen(false);
                view.Output.ScrollToEnd();
            }
            else session.SetFrozen(true);
            e.Handled = true;
            return;
        }

        // Ctrl+S (cMUD): the fast walk window, with the Control key on a Mac too (⌘S is the menu's).
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
        {
            if (vm.SpeedwalkToPathCommand.CanExecute(null)) vm.SpeedwalkToPathCommand.Execute(null);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.PageUp when e.KeyModifiers == KeyModifiers.None:
                view.Output.PageUp();
                e.Handled = true;
                return;
            case Key.PageDown when e.KeyModifiers == KeyModifiers.None:
                view.Output.PageDown();
                e.Handled = true;
                return;
            case Key.End when e.KeyModifiers == Primary:
                view.Output.ScrollToEnd();
                e.Handled = true;
                return;
            // cMUD's Ctrl-Up and Ctrl-Down (⌘ too on macOS): the output by one line while nothing is typed. With text typed
            // the command line searches the history by it (CommandTextBox).
            case Key.Up or Key.Down when (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == Primary)
                                          && string.IsNullOrEmpty(view.CommandInput.Text) && (floating || IsCommandLineOrOutputFocused(view)):
                view.Output.ScrollLines(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
                return;
            case Key.Home when e.KeyModifiers == Primary:
                view.Output.ScrollToHome();
                e.Handled = true;
                return;
        }

        // Typing anywhere in the window goes to the command line.
        if (!KeyNames.IsEditingKey(e.Key) || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) != 0) return;
        if (floating)
        {
            // From a floating window: the command line gets this key too (Enter sends, Backspace deletes; the text follows
            // as a TextInput event, see RouteFloatingText).
            ForwardToCommandLine(view, new KeyEventArgs
            {
                RoutedEvent = KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers, PhysicalKey = e.PhysicalKey, KeySymbol = e.KeySymbol,
                KeyDeviceType = e.KeyDeviceType,
            });
            e.Handled = true;
        }
        // A capture window's own command line keeps what is typed in it.
        else if (!view.CommandInput.IsFocused && source.FocusManager?.GetFocusedElement() is not AzMud.App.Controls.CommandTextBox) view.CommandInput.Focus();
    }

    // ------------------------------------------------------------------ edit actions

    /// <summary>
    /// The text control that has the keyboard when it isn't the session's own (its command line or find bar): a text box
    /// or a selectable text docked in a tool (the Claude chat), in this window or a floating one. Edit › Cut, Copy, Paste
    /// and Select All act on it then, not on the output and the command line.
    /// </summary>
    private Control? OtherTextFocused(TopLevel? source = null, SessionView? view = null)
    {
        view ??= ActiveView;
        source ??= ActiveTopLevel();
        if (source?.FocusManager?.GetFocusedElement() is not Control focused) return null;
        if (view?.Document is not null && (ReferenceEquals(focused, view.CommandInput) || ReferenceEquals(focused, view.FindTextBox))) return null;
        return focused switch
        {
            TextBox => focused,
            SelectableTextBlock => focused,
            _ => focused.FindAncestorOfType<AvaloniaEdit.TextEditor>(includeSelf: true),
        };
    }

    /// <summary>The azMUD window that is active (this one, a session's own window, or a floating one), else this.</summary>
    private TopLevel ActiveTopLevel() =>
        (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.Windows.FirstOrDefault(w => w.IsActive) ?? this;

    public void Cut()
    {
        switch (OtherTextFocused())
        {
            case TextBox box: box.Cut(); return;
            case AvaloniaEdit.TextEditor editor: editor.Cut(); return;
            case not null: return;
        }
        ActiveView?.Document?.CommandInput.Cut();
    }

    public async Task CopyAsync()
    {
        switch (OtherTextFocused())
        {
            case TextBox box: box.Copy(); return;
            case SelectableTextBlock text: text.Copy(); return;
            case AvaloniaEdit.TextEditor editor: editor.Copy(); return;
        }
        if (ActiveView is not { Document: not null } view) return;
        if (view.CopyFromOutput) await view.Output.CopySelectionAsync();
        else if (!string.IsNullOrEmpty(view.CommandInput.SelectedText)) view.CommandInput.Copy();
    }

    public async Task CopyAsync(OutputCopyFormat format)
    {
        if (ActiveView is { Document: not null } view) await view.Output.CopySelectionAsync(format);
    }

    public async Task CopyWithTimestampsAsync()
    {
        if (ActiveView is { Document: not null } view) await view.Output.CopySelectionWithTimestampsAsync();
    }

    public void Paste()
    {
        switch (OtherTextFocused())
        {
            case TextBox box: box.Paste(); return;
            case AvaloniaEdit.TextEditor editor: editor.Paste(); return;
            case not null: return;
        }
        if (ActiveView is not { Document: not null } view) return;
        // Character mode (cMUD: "added a Paste option"): the clipboard's text goes to the MUD as if typed.
        if (view.Document.IsCharTyping && ViewModel is { } vm)
        {
            _ = PasteKeysAsync(vm.Active);
            return;
        }
        view.CommandInput.Focus();
        view.CommandInput.Paste();
    }

    /// <summary>Edit › Paste without Colour Codes: as <see cref="Paste"/>, but the command line gets the text as it is.</summary>
    public void PastePlain()
    {
        if (OtherTextFocused() is not null || ActiveView is not { Document: not null } view || view.Document.IsCharTyping)
        {
            Paste(); // other text boxes and character mode have no colour codes to leave out
            return;
        }
        view.CommandInput.Focus();
        view.CommandInput.PastePlain();
    }

    private async Task PasteKeysAsync(SessionViewModel session)
    {
        if (Clipboard is not { } clipboard) return;
        try
        {
            if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) session.SendPastedKeys(text);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            session.StatusText = "Could not read the clipboard.";
        }
    }

    public void SelectAll()
    {
        switch (OtherTextFocused())
        {
            case TextBox box: box.SelectAll(); return;
            case SelectableTextBlock text: text.SelectAll(); return;
            case AvaloniaEdit.TextEditor editor: editor.SelectAll(); return;
        }
        if (ActiveView is not { Document: not null } view) return;
        if (view.CommandInput.IsFocused && !string.IsNullOrEmpty(view.CommandInput.Text)) view.CommandInput.SelectAll();
        else view.Output.SelectAll();
    }

    public void Clear()
    {
        if (ActiveView is not { Document: not null } view) return;
        var input = view.CommandInput;
        // cMUD's Edit › Clear: the selected text goes; without a selection the whole command line.
        if (!string.IsNullOrEmpty(input.SelectedText)) input.SelectedText = "";
        else input.Clear();
        input.Focus();
    }

    public void ScrollOutput(int rowsUp) => ActiveView?.Output.ScrollLines(rowsUp);

    public void Minimize() => WindowState = WindowState.Minimized;

    public void Zoom() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ------------------------------------------------------------------ %clip

    /// <summary>
    /// %clip: the clipboard text. The Avalonia clipboard is asynchronous; scripts need the value now, so the UI thread
    /// runs a nested dispatcher frame until it arrives (at most a second).
    /// </summary>
    public string? GetText()
    {
        if (Clipboard is not { } clipboard) return null;
        var task = clipboard.TryGetTextAsync();
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            void Stop() => Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.Send);
            _ = task.ContinueWith(_ => Stop(), TaskScheduler.Default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            timeout.Token.Register(Stop);
            Dispatcher.UIThread.PushFrame(frame);
        }
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    public void SetText(string text) => _ = Clipboard?.SetTextAsync(text);

    // ------------------------------------------------------------------ %iconstate

    /// <summary>
    /// The window icon shows the active tab's %iconstate, or with <c>Activity</c> its activity, as a coloured badge (2 green,
    /// 3 red, 4 yellow); the Dock icon's badge counts the sessions with new text.
    /// </summary>
    private void OnIconStateChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm) return;
        DockBadge.Set(vm.DockBadgeText);
        var state = vm.Active.EffectiveIconState;
        if (state is < 2 or > 4)
        {
            ClearValue(IconProperty); // the app icon, from App.axaml's Window style
            return;
        }
        if (!_stateIcons.TryGetValue(state, out var icon))
        {
            icon = BadgeIcon(SessionViewModel.BrushForIconState(state));
            if (icon is null) return;
            _stateIcons[state] = icon;
        }
        Icon = icon;
    }

    private void OnAppIconChanged(object? sender, EventArgs e)
    {
        _stateIcons.Clear();
        OnIconStateChanged(this, EventArgs.Empty);
    }

    private static WindowIcon? BadgeIcon(IBrush badge)
    {
        try
        {
            using var source = AppIcons.Picture(AppIcons.Current);
            if (source is null) return null;
            var size = source.PixelSize;
            using var target = new RenderTargetBitmap(size);
            using (var ctx = target.CreateDrawingContext())
            {
                ctx.DrawImage(source, new Rect(0, 0, size.Width, size.Height));
                var r = size.Width * 0.22;
                ctx.DrawEllipse(badge, new Pen(Brushes.White, size.Width * 0.03), new Point(size.Width - r - 4, size.Height - r - 4), r, r);
            }
            var memory = new MemoryStream();
            target.Save(memory, PngBitmapEncoderOptions.Default);
            memory.Position = 0;
            return new WindowIcon(memory);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FileNotFoundException)
        {
            return null;
        }
    }
}
