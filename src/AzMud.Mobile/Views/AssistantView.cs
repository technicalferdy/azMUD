using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Claude;
using AzMud.App.ViewModels;
using AzMud.Mobile.Assistant;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The settings assistant: a chat with Claude about the session's settings. Claude reads them (and the recent output),
/// checks and tests what it writes in a sandbox, and proposes changes on a card; Apply makes them in the session. It uses
/// the user's own Anthropic API key (set up here the first time). Phone and tablet alike.
/// </summary>
internal sealed class AssistantView : UserControl
{
    /// <summary>What the view needs from the session (all called on the UI thread).</summary>
    internal sealed record Host(
        Func<ClaudeContextSnapshot> TakeSnapshot,
        Func<ClaudeSimulator> CreateSimulator,
        Func<IReadOnlyList<ClassInfo>> TakeClasses,
        Func<IReadOnlyList<ClassChange>, IReadOnlyList<ProposedSetting>, string> Apply);

    private readonly Host _host;
    private readonly Action? _close;
    private AssistantConversation _conversation = new();
    private CancellationTokenSource? _running;

    private readonly StackPanel _messages = new() { Spacing = 10, Margin = new Thickness(12) };
    private readonly ScrollViewer _scroller;
    private readonly TextBox _input;
    private readonly Button _send;
    private readonly TextBlock _progress = new() { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 14, 6), IsVisible = false };
    private readonly Panel _body = new();
    private readonly Control _chat;
    private readonly Control _closeButton;
    private readonly Button _floatButton;
    private Action? _float;

    public AssistantView(Host host, Action? close)
    {
        _host = host;
        _close = close;
        _closeButton = PhoneSettingsEditorView.IconButton(Icons.ChevronLeft, "Back", () => _close?.Invoke());
        _closeButton.IsVisible = false;
        _floatButton = PhoneSettingsEditorView.IconButton(Icons.Windows, "Float in its own window", () => _float?.Invoke());
        _floatButton.IsVisible = false;
        var bar = PhoneSettingsEditorView.Bar(
            _closeButton,
            PhoneSettingsEditorView.Title("Assistant"),
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children =
                {
                    _floatButton,
                    PhoneSettingsEditorView.TextButton("New", NewConversation),
                    PhoneSettingsEditorView.IconButton(Icons.Settings, "Assistant settings", () => ShowSetup(cancellable: true)),
                },
            });
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);

        _scroller = new ScrollViewer { Content = _messages, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _input = new TextBox
        {
            Watermark = "Ask about your settings…", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120,
            MinHeight = 44, FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _send = new Button
        {
            Content = "Send", Height = 44, MinWidth = 72, Margin = new Thickness(8, 0, 0, 0), CornerRadius = new CornerRadius(10),
            Background = AppTheme.Accent, Foreground = AppTheme.OnAccent, FontWeight = FontWeight.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _send.Click += (_, _) => SendOrStop();
        var inputRow = new DockPanel { Margin = new Thickness(10, 6, 10, 10) };
        DockPanel.SetDock(_send, Avalonia.Controls.Dock.Right);
        inputRow.Children.Add(_send);
        inputRow.Children.Add(_input);
        var bottom = new StackPanel { Children = { _progress, inputRow } };
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        _chat = new DockPanel { Children = { bottom, _scroller } };

        Content = new DockPanel
        {
            Background = AppTheme.Background,
            Children = { bar, _body },
        };
        if (AssistantSettings.ApiKey is null) ShowSetup(cancellable: false);
        else ShowChat();
    }

    /// <summary>Shows Back (a full-screen view; a floating window has its own close button).</summary>
    public void SetBackVisible(bool visible) => _closeButton.IsVisible = visible;

    /// <summary>Docked: a button to float it again (null: floating, no button).</summary>
    public void SetFloatAction(Action? floatAgain)
    {
        _float = floatAgain;
        _floatButton.IsVisible = floatAgain is not null;
    }

    private void ShowChat()
    {
        _body.Children.Clear();
        _body.Children.Add(_chat);
        if (_messages.Children.Count == 0) AddNote(
            "Ask me to write or fix your settings: \"make a trigger that says 'heal me' in group chat when my HP is low\", " +
            "\"why doesn't my 'fm' alias work?\". I read your settings and the recent output, test what I write in a " +
            "sandbox, and show you the changes before anything is applied.");
    }

    // ------------------------------------------------------------------ setup: the API key and the model

    private void ShowSetup(bool cancellable)
    {
        if (_running is not null) return;
        var key = new TextBox { PasswordChar = '•', Watermark = "sk-ant-…", Text = AssistantSettings.ApiKey ?? "", FontSize = 15, MinHeight = 44 };
        var models = new ComboBox { ItemsSource = AssistantSettings.Models.Select(m => m.Name).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        models.SelectedIndex = Math.Max(0, AssistantSettings.Models.ToList().FindIndex(m => m.Id == AssistantSettings.Model));
        var error = new TextBlock { Foreground = AppTheme.Danger, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var save = PhoneSettingsEditorView.TextButton("Save", () =>
        {
            var text = (key.Text ?? "").Trim();
            if (!text.StartsWith("sk-", StringComparison.Ordinal))
            {
                error.Text = "That doesn't look like an Anthropic API key (they start with sk-ant-).";
                error.IsVisible = true;
                return;
            }
            AssistantSettings.ApiKey = text;
            AssistantSettings.Model = AssistantSettings.Models[Math.Max(0, models.SelectedIndex)].Id;
            ShowChat();
        });
        save.Background = AppTheme.Accent;
        save.Foreground = AppTheme.OnAccent;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save } };
        if (cancellable && AssistantSettings.ApiKey is not null) buttons.Children.Add(PhoneSettingsEditorView.TextButton("Cancel", ShowChat));
        if (AssistantSettings.ApiKey is not null)
            buttons.Children.Add(PhoneSettingsEditorView.TextButton("Remove key", () =>
            {
                AssistantSettings.ApiKey = null;
                key.Text = "";
                ShowSetup(cancellable: false);
            }));
        var panel = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(16),
            Children =
            {
                Paragraph("The assistant uses Claude through Anthropic's API, with your own API key. Its use is billed to " +
                          "your Anthropic account (separately from a Claude subscription): a typical question costs a few cents."),
                Paragraph("Get a key at console.anthropic.com › API Keys. It stays on this device and is sent only to Anthropic."),
                PhoneSettingsEditorView.Caption("API KEY"),
                key,
                PhoneSettingsEditorView.Caption("MODEL"),
                models,
                error,
                buttons,
            },
        };
        _body.Children.Clear();
        _body.Children.Add(new ScrollViewer { Content = panel });
    }

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = AppTheme.Text };

    // ------------------------------------------------------------------ the conversation

    private void NewConversation()
    {
        _running?.Cancel();
        _conversation = new AssistantConversation();
        _messages.Children.Clear();
        ShowChat();
    }

    private void SendOrStop()
    {
        if (_running is not null)
        {
            _running.Cancel();
            return;
        }
        var text = (_input.Text ?? "").Trim();
        if (text.Length == 0) return;
        if (AssistantSettings.ApiKey is not { } apiKey)
        {
            ShowSetup(cancellable: false);
            return;
        }
        _input.Text = "";
        AddBubble(text, mine: true);
        _ = RunAsync(text, apiKey, AssistantSettings.Model);
    }

    private async Task RunAsync(string text, string apiKey, string model)
    {
        var run = _running = new CancellationTokenSource();
        SetRunning(true);
        try
        {
            // The settings as they are now (UI thread); the turn itself runs in the background.
            var snapshot = _host.TakeSnapshot();
            var simulator = _host.CreateSimulator();
            var classTools = new ClassTools(_host.TakeClasses());
            var conversation = _conversation;
            var reply = await Task.Run(() => ClaudeApi.RunTurnAsync(conversation, text, snapshot, simulator, classTools, apiKey, model,
                p => Dispatcher.UIThread.Post(() => _progress.Text = p), run.Token));
            if (!ReferenceEquals(conversation, _conversation)) return; // New was pressed meanwhile
            if (reply.Text.Length > 0) AddBubble(reply.Text, mine: false);
            if (reply.Proposal is not null || reply.ClassChanges is { Count: > 0 })
                AddProposal(reply.ClassChanges ?? Array.Empty<ClassChange>(), reply.Proposal);
        }
        catch (OperationCanceledException)
        {
            AddNote("Stopped.");
        }
        catch (AssistantException ex)
        {
            AddNote(ex.Message, error: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AddNote($"Something went wrong: {ex.Message}", error: true);
        }
        finally
        {
            if (ReferenceEquals(_running, run)) _running = null;
            run.Dispose();
            SetRunning(false);
        }
    }

    private void SetRunning(bool running)
    {
        _send.Content = running ? "Stop" : "Send";
        _progress.IsVisible = running;
        if (!running) _progress.Text = "";
    }

    // ------------------------------------------------------------------ the transcript

    private void AddBubble(string text, bool mine)
    {
        var bubble = new Border
        {
            Background = mine ? AppTheme.KeyMain : AppTheme.Panel,
            BorderBrush = mine ? AppTheme.Accent : AppTheme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            Margin = mine ? new Thickness(40, 0, 0, 0) : new Thickness(0, 0, 20, 0),
            Child = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 15, Foreground = AppTheme.Text },
        };
        _messages.Children.Add(bubble);
        ScrollToEnd();
    }

    private void AddNote(string text, bool error = false)
    {
        _messages.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(4, 0),
            Foreground = error ? AppTheme.Danger : AppTheme.Muted,
        });
        ScrollToEnd();
    }

    /// <summary>The proposal: each change with its explanation, and Apply or Dismiss.</summary>
    private void AddProposal(IReadOnlyList<ClassChange> classChanges, ProposalResult? proposal)
    {
        var settings = proposal?.Settings ?? Array.Empty<ProposedSetting>();
        var list = new StackPanel { Spacing = 8 };
        list.Children.Add(PhoneSettingsEditorView.Caption("PROPOSED CHANGES"));
        if (proposal?.Summary is { Length: > 0 } summary)
            list.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = AppTheme.Text });
        foreach (var change in classChanges)
        {
            var item = new StackPanel { Spacing = 2 };
            item.Children.Add(new TextBlock
            {
                Text = change.Describe(), FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap,
                Foreground = change.Kind == ClassChangeKind.Delete ? AppTheme.Danger : AppTheme.AccentText,
            });
            if (change.Explanation.Length > 0)
                item.Children.Add(new TextBlock { Text = change.Explanation, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = AppTheme.Muted });
            list.Children.Add(item);
        }
        foreach (var setting in settings)
        {
            var verb = setting.Action switch
            {
                ProposalAction.Update => "Change",
                ProposalAction.Delete => "Delete",
                _ => "Add",
            };
            var where = setting.ClassPath.Length > 0 ? $" in {setting.ClassPath}" : "";
            var item = new StackPanel { Spacing = 2 };
            item.Children.Add(new TextBlock
            {
                Text = $"{verb} {ScriptCheck.Describe(setting.Item)}{where}", FontWeight = FontWeight.SemiBold, FontSize = 14,
                TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.AccentText,
            });
            if (setting.Action != ProposalAction.Delete && setting.Item is AzMud.Core.Model.ScriptedSetting { Script.Length: > 0 } scripted)
                item.Children.Add(new SelectableTextBlock
                {
                    Text = scripted.Script, FontFamily = new FontFamily("monospace"), FontSize = 13, TextWrapping = TextWrapping.Wrap,
                    Foreground = AppTheme.OutputText, Margin = new Thickness(0, 2),
                });
            if (setting.Source.Explanation.Length > 0)
                item.Children.Add(new TextBlock { Text = setting.Source.Explanation, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = AppTheme.Muted });
            foreach (var warning in setting.Warnings)
                item.Children.Add(new TextBlock { Text = "⚠ " + warning, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = AppTheme.Warning });
            list.Children.Add(item);
        }
        var card = new Border
        {
            Background = AppTheme.Panel, BorderBrush = AppTheme.Accent, BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = list,
        };
        Button? apply = null;
        Button? dismiss = null;
        apply = PhoneSettingsEditorView.TextButton("Apply", () =>
        {
            var result = _host.Apply(classChanges, settings);
            apply!.IsEnabled = dismiss!.IsEnabled = false;
            list.Children.Add(new TextBlock { Text = result, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = AppTheme.Text });
        });
        apply.Background = AppTheme.Accent;
        apply.Foreground = AppTheme.OnAccent;
        dismiss = PhoneSettingsEditorView.TextButton("Dismiss", () =>
        {
            apply.IsEnabled = dismiss!.IsEnabled = false;
            list.Children.Add(new TextBlock { Text = "Dismissed: nothing changed.", FontSize = 13, Foreground = AppTheme.Muted });
        });
        list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { apply, dismiss } });
        _messages.Children.Add(card);
        ScrollToEnd();
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => _scroller.ScrollToEnd(), DispatcherPriority.Background);
}
