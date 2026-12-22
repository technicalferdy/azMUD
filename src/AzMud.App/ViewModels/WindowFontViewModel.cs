using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels
{
    /// <summary>
    /// A window's font picker (its ▾ menu or right-click › Font…): the fonts on this computer to filter and pick from, the
    /// size, and a preview in the choice. A draft: the window changes only on Save. "Same as the output" keeps the
    /// session's output font, and size 0 its size.
    /// </summary>
    public sealed partial class WindowFontViewModel : ViewModelBase
    {
        private readonly IReadOnlyList<string> _all;

        public WindowFontViewModel(NamedWindowViewModel window)
        {
            Window = window;
            SessionFont = window.Display.OutputFont.Name;
            SessionFontSize = window.Display.OutputFontSize;
            _all = [WindowOptionsViewModel.SameFont, .. WindowOptionsViewModel.SystemFonts()];
            Fonts = _all;
            Font = window.FontName is { Length: > 0 } own ? own : WindowOptionsViewModel.SameFont;
            FontSize = window.FontSize > 0 ? window.FontSize : SessionFontSize;
        }

        public NamedWindowViewModel Window { get; }

        public string Title => $"Font — {Window.Name}";

        public string SessionFont { get; }

        public double SessionFontSize { get; }

        /// <summary>The fonts the filter leaves (the choice "Same as the output" always first).</summary>
        [ObservableProperty] public partial IReadOnlyList<string> Fonts { get; set; }

        /// <summary>Text typed to narrow the list ("mono", "cour").</summary>
        [ObservableProperty] public partial string Filter { get; set; } = "";

        partial void OnFilterChanged(string value)
        {
            var text = value.Trim();
            Fonts = text.Length == 0
                ? _all
                : _all.Where(f => f == WindowOptionsViewModel.SameFont || f.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>The picked font (or "Same as the output").</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PreviewFont))]
        public partial string? Font { get; set; }

        /// <summary>The size in points.</summary>
        [ObservableProperty] public partial double FontSize { get; set; }

        /// <summary>The preview's font: the pick, or the output's.</summary>
        public Avalonia.Media.FontFamily PreviewFont => Font is { Length: > 0 } f && f != WindowOptionsViewModel.SameFont
            ? new Avalonia.Media.FontFamily(f)
            : Window.Display.OutputFont;

        public bool Saved { get; private set; }

        public event EventHandler? CloseRequested;

        /// <summary>Back to the output's font and size.</summary>
        [RelayCommand]
        private void UseOutputFont()
        {
            Filter = "";
            Font = WindowOptionsViewModel.SameFont;
            FontSize = SessionFontSize;
        }

        [RelayCommand]
        private void Save()
        {
            Window.FontName = Font is null || Font == WindowOptionsViewModel.SameFont ? null : Font;
            // The output's size picked again counts as "the output's" (it then follows Preferences).
            Window.FontSize = FontSize > 0 && Math.Abs(FontSize - SessionFontSize) > 0.01 ? Math.Clamp(FontSize, 6, 72) : 0;
            Saved = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void Cancel() => CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
