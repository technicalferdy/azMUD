using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Controls;
using AzMud.Core.Text;

namespace AzMud.Mobile.Views;

/// <summary>
/// A session's output: the last <see cref="MaxLines"/> lines, each a <see cref="StyledTextBlock"/> (ANSI colours,
/// attributes and tappable MXP links), with the current prompt as the last line. Follows new output while scrolled to
/// the bottom; scrolling up stops that until the user scrolls back down.
/// </summary>
/// <remarks>
/// A first, simple version: the desktop app's MudTextView (one control drawing the whole scrollback, selection, find,
/// split view) is the model for a later one.
/// </remarks>
internal sealed class OutputView : UserControl
{
    public const int MaxLines = 5000;

    public static readonly FontFamily Mono = new("Menlo, Consolas, DejaVu Sans Mono, monospace");

    public const double DefaultTextSize = 14;

    private static readonly IBrush DefaultForeground = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0));

    private readonly ObservableCollection<StyledLine> _lines = [];
    private readonly ScrollViewer _scroll;
    private readonly ItemsControl _itemsControl;
    private double _textSize = DefaultTextSize;
    private FontFamily _font = Mono;
    private bool _wordWrap = true;
    private int _wrapColumn;
    private StyledLine? _prompt;
    private bool _follow = true, _scrollQueued;

    public OutputView(ICommand linkCommand)
    {
        var items = _itemsControl = new ItemsControl
        {
            ItemsSource = _lines,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<StyledLine>((line, _) => new StyledTextBlock
            {
                Line = line,
                LinkCommand = linkCommand,
                FontFamily = _font,
                FontSize = _textSize,
                Foreground = DefaultForeground,
                TextWrapping = _wordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                // A wrap column: lines wrap at that many characters (about 0.6 em each in a monospaced font).
                MaxWidth = _wordWrap && _wrapColumn > 0 ? _wrapColumn * _textSize * 0.6 + 2 : double.PositiveInfinity,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                // An empty line still takes a line's height.
                MinHeight = _textSize * 1.2,
            }),
            Padding = new Thickness(8, 4),
        };
        _scroll = new ScrollViewer { Content = items, Background = Brushes.Black };
        _scroll.ScrollChanged += (_, e) =>
        {
            // Only the user's scrolling changes whether new output is followed, not the output growing.
            if (e.OffsetDelta.Y < 0) _follow = false;
            else if (e.OffsetDelta.Y > 0 && IsAtBottom) _follow = true;
        };
        Content = _scroll;
    }

    /// <summary>The output's text size (Prefs, Larger/Smaller Text).</summary>
    public double TextSize
    {
        get => _textSize;
        set
        {
            value = Math.Clamp(value, 8, 32);
            if (value == _textSize) return;
            _textSize = value;
            Relayout();
        }
    }

    /// <summary>The output's font (Prefs).</summary>
    public FontFamily Font
    {
        get => _font;
        set
        {
            if (value.Equals(_font)) return;
            _font = value;
            Relayout();
        }
    }

    /// <summary>
    /// Word wrap (Prefs, #WRAP): on, lines wrap at the window's width, or at <paramref name="column"/> characters when it
    /// is above 0; off, long lines run on and the output scrolls sideways.
    /// </summary>
    public void SetWordWrap(bool enabled, int column)
    {
        if (enabled == _wordWrap && column == _wrapColumn) return;
        _wordWrap = enabled;
        _wrapColumn = Math.Max(0, column);
        _scroll.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Relayout();
    }

    // The lines are laid out again with the new settings.
    private void Relayout()
    {
        _itemsControl.ItemsSource = null;
        _itemsControl.ItemsSource = _lines;
        ScrollToEnd();
    }

    private bool IsAtBottom => _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - 8;

    public void AddLine(StyledLine line)
    {
        RemovePrompt();
        _lines.Add(line);
        if (_lines.Count > MaxLines + 250)
            while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        QueueScroll();
    }

    /// <summary>Shows <paramref name="prompt"/> as the current partial line, or removes it (null).</summary>
    public void SetPrompt(StyledLine? prompt)
    {
        RemovePrompt();
        if (prompt is null) return;
        _prompt = prompt;
        _lines.Add(prompt);
        QueueScroll();
    }

    public void Clear()
    {
        _lines.Clear();
        _prompt = null;
    }

    /// <summary>Shows the newest output and follows it again.</summary>
    public void ScrollToEnd()
    {
        _follow = true;
        QueueScroll();
    }

    private void RemovePrompt()
    {
        if (_prompt is null) return;
        if (_lines.Count > 0 && ReferenceEquals(_lines[^1], _prompt)) _lines.RemoveAt(_lines.Count - 1);
        else _lines.Remove(_prompt);
        _prompt = null;
    }

    // One scroll per batch of lines, after layout has measured them.
    private void QueueScroll()
    {
        if (!_follow || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollQueued = false;
            if (_follow) _scroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
}
