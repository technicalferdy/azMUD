using AzMud.Core.Scripting;
using AzMud.ZScript.Runtime;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// What a script asks (#PROMPT, #PICK, #YESNO and their functions), as the desktop app's ScriptDialogs: a card at the top
/// of the session, clear of the keyboard, with the output under it still there to read and scroll (scripts often list the
/// choices there first). One at a time: a question asked while another is up waits for it.
/// </summary>
/// <param name="layer">Where the card goes, over the session.</param>
/// <param name="typed">After a typed answer: the focus goes back to the command line, so the keyboard stays up for the next.</param>
/// <param name="hideKeyboard">Puts the keyboard away, for a question that is tapped: it would cover a long list.</param>
internal sealed class ScriptQuestions(Panel layer, Action typed, Action hideKeyboard)
{
    private readonly Queue<Func<Control>> _waiting = new();
    private Control? _shown;

    /// <summary>A question is up: the command line leaves the focus to it.</summary>
    public bool Asking => _shown is not null;

    /// <summary>The text entered, or null when cancelled.</summary>
    public Task<string?> TextAsync(string caption, string? value, bool password) => Ask<string?>(typing: true, answer =>
    {
        var box = new TextBox { Text = value ?? "", PasswordChar = password ? '•' : '\0', MinHeight = 44, FontSize = 16, VerticalContentAlignment = VerticalAlignment.Center };
        TextInputOptions.SetReturnKeyType(box, TextInputReturnKeyType.Done);
        if (password) TextInputOptions.SetIsSensitive(box, true);
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Return) { e.Handled = true; answer(box.Text ?? ""); }
            else if (e.Key == Key.Escape) { e.Handled = true; answer(null); }
        };
        // Once it is on the screen; what is there already is selected, so typing replaces it.
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
        return Card(caption, box, Row(AnswerKey("Cancel", false, () => answer(null)), AnswerKey("OK", true, () => answer(box.Text ?? ""))));
    });

    /// <summary>The indexes picked, or null when cancelled. A single pick is one tap; several are ticked, then OK.</summary>
    public Task<IReadOnlyList<int>?> PickAsync(string? caption, IReadOnlyList<PickItem> items, bool multiple) => Ask<IReadOnlyList<int>?>(typing: false, answer =>
    {
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 10, 0) };
        var ticks = new List<CheckBox>();
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            if (multiple)
            {
                var tick = new CheckBox { Content = Words(items[i].Caption), IsChecked = items[i].Selected, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
                ticks.Add(tick);
                list.Children.Add(tick);
            }
            else
            {
                var item = AnswerKey(items[i].Caption, items[i].Selected, () => answer([index]));
                item.HorizontalContentAlignment = HorizontalAlignment.Left;
                list.Children.Add(item);
            }
        }
        var cancel = AnswerKey("Cancel", false, () => answer(null));
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list };
        return Card(caption is { Length: > 0 } ? caption : "Pick", scroll, multiple
            ? Row(cancel, AnswerKey("OK", true, () => answer(ticks.Select((t, i) => (t, i)).Where(x => x.t.IsChecked == true).Select(x => x.i).ToList())))
            : Row(cancel));
    });

    /// <summary>The index of the button tapped, or null when the question was put away.</summary>
    public Task<int?> ButtonsAsync(string question, IReadOnlyList<DialogButton> buttons) => Ask<int?>(typing: false, answer =>
    {
        if (buttons.Count == 0) buttons = [new DialogButton("Yes", true), new DialogButton("No")];
        var any = buttons.Any(b => b.IsDefault);
        var keys = buttons.Select((b, i) => AnswerKey(b.Caption, b.IsDefault || !any && i == 0, () => answer(i))).ToArray();
        // Two or three short ones side by side; more, or long ones, under each other.
        if (keys.Length <= 3 && buttons.All(b => b.Caption.Length <= 14)) return Card(question, null, Row(keys));
        var column = new StackPanel { Spacing = 6 };
        column.Children.AddRange(keys);
        return Card(question, new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = column }, null);
    });

    private Task<T> Ask<T>(bool typing, Func<Action<T>, Control> build)
    {
        var done = new TaskCompletionSource<T>();
        Control? card = null;
        _waiting.Enqueue(() =>
        {
            // After the command that asked is through: it gives the command line the focus.
            if (!typing) Dispatcher.UIThread.Post(hideKeyboard, DispatcherPriority.Background);
            return card = build(result =>
            {
                if (!ReferenceEquals(_shown, card)) return; // answered already (a double tap)
                layer.Children.Remove(card!);
                _shown = null;
                if (typing) typed();
                // The script goes on, often straight to its next question; else one that waited comes up.
                done.TrySetResult(result);
                Next();
            });
        });
        Next();
        return done.Task;
    }

    private void Next()
    {
        if (_shown is not null || !_waiting.TryDequeue(out var next)) return;
        _shown = next();
        layer.Children.Add(_shown);
    }

    private Border Card(string question, Control? body, Control? buttons)
    {
        // The question and the buttons keep their height; a long list scrolls between them.
        var content = new DockPanel { LastChildFill = body is not null };
        var title = Words(question);
        title.FontWeight = FontWeight.SemiBold;
        DockPanel.SetDock(title, Avalonia.Controls.Dock.Top);
        content.Children.Add(title);
        if (buttons is not null)
        {
            buttons.Margin = new Thickness(0, 12, 0, 0);
            DockPanel.SetDock(buttons, body is null ? Avalonia.Controls.Dock.Top : Avalonia.Controls.Dock.Bottom);
            content.Children.Add(buttons);
        }
        if (body is not null)
        {
            body.Margin = new Thickness(0, 12, 0, 0);
            content.Children.Add(body);
        }
        var card = new Border
        {
            Background = AppTheme.Panel, BorderBrush = AppTheme.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14), Margin = new Thickness(10), MaxWidth = 460, BoxShadow = BoxShadows.Parse("0 8 24 0 #80000000"),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top, Child = content,
        };
        return card;
    }

    private static TextBlock Words(string text) => new() { Text = DisplayText.StripAnsi(text), FontSize = 16, Foreground = AppTheme.Text, TextWrapping = TextWrapping.Wrap };

    private static Button AnswerKey(string label, bool main, Action act)
    {
        var words = Words(label);
        words.Foreground = main ? AppTheme.OnAccent : AppTheme.Text;
        var button = new Button
        {
            Content = words, MinHeight = 44, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6),
            Background = main ? AppTheme.Accent : AppTheme.Key, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, words.Text);
        button.Click += (_, _) => act();
        return button;
    }

    private static UniformGrid Row(params Button[] keys)
    {
        var row = new UniformGrid { Rows = 1, ColumnSpacing = 8 };
        row.Children.AddRange(keys);
        return row;
    }
}
