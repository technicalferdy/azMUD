using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.App.Services;
using Button = Avalonia.Controls.Button;

// Level Up and DSL's world map are shared with the phone app: their files are linked from src/AzMud.Mobile (LevelUp/,
// Maps/WorldMap.cs, Maps/ShatteredMaps.cs, Views/LevelUpView.cs). These stand in for the few phone pieces they use,
// in the desktop's theme.

namespace AzMud.Mobile
{
    /// <summary>The desktop's data folder for the shared code (~/.azMUD: maps/DSLMud.dbm, levelup/).</summary>
    internal static class MobilePaths
    {
        public static string Home => AppPaths.Home;
    }

    /// <summary>The phone theme's brushes, from the desktop theme's resources (they follow its light and dark).</summary>
    internal static class AppTheme
    {
        private static IBrush R(string key, IBrush fallback) =>
            Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

        private static readonly IBrush Grey = new SolidColorBrush(Color.FromArgb(0xB4, 0x8C, 0x8C, 0x8C));

        public static IBrush Accent => R("EditorAccentBrush", Brushes.SteelBlue);
        public static IBrush AccentText => Accent;
        public static IBrush OnAccent => Brushes.White;
        public static IBrush Background => R("DockSurfaceWorkbenchBrush", Brushes.Transparent);
        public static IBrush Bar => R("DockSurfaceHeaderBrush", Brushes.Transparent);
        public static IBrush Panel => R("DockSurfacePanelBrush", Brushes.Transparent);
        public static IBrush Floating => R("DockSurfacePanelBrush", R("DockSurfaceWorkbenchBrush", Brushes.DimGray));
        public static IBrush Border => R("DockBorderStrongBrush", Grey);
        public static IBrush Line => R("DockBorderSubtleBrush", Grey);
        public static IBrush InputBackground => R("InputAreaBackgroundBrush", Brushes.Transparent);
        public static IBrush Key => R("DockTabHoverBackgroundBrush", Brushes.Transparent);
        public static IBrush KeyMain => R("DockTabActiveBackgroundBrush", Brushes.Transparent);
        public static IBrush Text => R("DockTabActiveForegroundBrush", R("DockWindowChromeForegroundBrush", Brushes.Gray));
        public static IBrush Muted => Grey;
        public static IBrush Warning => R("EditorWarningBrush", Brushes.DarkOrange);

        /// <summary>The phone's theme-changed event (the desktop's views are rebuilt as they change instead).</summary>
        public static event Action? Changed { add { } remove { } }
    }
}

namespace AzMud.Mobile.Views
{
    /// <summary>The phone settings page's building blocks Level Up uses (a switch, buttons, captions), for the desktop.</summary>
    internal static class PhoneSettingsEditorView
    {
        internal static Button Switch(bool on, Action toggle)
        {
            var button = new Button
            {
                Width = 48, Height = 32, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            button.Click += (_, _) => toggle();
            SetSwitch(button, on);
            return button;
        }

        internal static void SetSwitch(Button button, bool on) =>
            button.Content = new Border
            {
                Width = 40, Height = 22, CornerRadius = new CornerRadius(11), Background = on ? AppTheme.Accent : AppTheme.Line,
                Child = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = on ? AppTheme.OnAccent : AppTheme.Muted,
                    HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

        internal static Button TextButton(string text, Action act)
        {
            var button = new Button { Content = text, Padding = new Thickness(12, 4), VerticalAlignment = VerticalAlignment.Center };
            button.Click += (_, _) => act();
            return button;
        }

        internal static TextBlock Caption(string text) => new()
        {
            Text = text, FontSize = 11, FontWeight = FontWeight.Bold, LetterSpacing = 1, Foreground = AppTheme.Muted,
        };

        internal static Control Bar(Control left, Control title, Control right)
        {
            var bar = new DockPanel { MinHeight = 40, Margin = new Thickness(6, 2, 10, 2) };
            DockPanel.SetDock(left, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
            bar.Children.Add(left);
            bar.Children.Add(right);
            title.Margin = new Thickness(6, 0);
            bar.Children.Add(title);
            return new Border { Child = bar, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        }

        internal static TextBlock Title(string text) => new()
        {
            Text = text, FontSize = 15, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }
}
