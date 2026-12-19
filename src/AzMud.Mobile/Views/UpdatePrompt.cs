using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The update card over the app (Android): "azMUD 0.1.2 is available", the release's notes, and Update / Later.
/// Update downloads the APK with a progress bar and hands it to Android's installer; the first time, Android's "install
/// unknown apps" switch for azMUD has to be turned on, and the card says so and opens it. Checking by hand
/// (More › Check for Updates) also says when the app is up to date, or why it could not check.
/// </summary>
internal sealed class UpdatePrompt
{
    private readonly Panel _layer;
    private CancellationTokenSource? _work;
    private bool _checkedOnStart;

    /// <param name="layer">The panel over the whole app the card is shown in.</param>
    public UpdatePrompt(Panel layer)
    {
        _layer = layer;
        // A Galaxy Watch saying its version (once it connects): offer its update if there is one.
        WatchFeed.WearVersionKnown += _ => CheckWatch(asked: false);
    }

    /// <summary>
    /// Looks for a newer Galaxy Watch app (when a watch has said its version) and offers it: Update tells the watch to
    /// download and install it, which asks there before installing.
    /// </summary>
    private async void CheckWatch(bool asked)
    {
        if (AppUpdates.Platform is null || WatchFeed.WearVersion is not { } watch) return;
        AppUpdate? update;
        try
        {
            update = await AppUpdates.CheckWatchAsync(watch);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            return;
        }
        if (update is null)
        {
            if (asked) Show(Card("azMUD is up to date", $"Version {AppUpdates.Platform.InstalledVersion} is the newest, and the watch has {watch}.", [("OK", true, Close)]));
            return;
        }
        var notes = update.Notes.Length > 0 ? update.Notes : "No notes for this release.";
        Show(Card($"Galaxy Watch app {update.Version} is available", $"The watch has {watch}. Update sends it to the watch, which asks before installing.",
            [("Later", false, Close), ("Update Watch", true, () =>
            {
                WatchFeed.OfferWearUpdate(update.Version.ToString(), update.ApkUrl);
                Show(Card("Sent to the watch", "Look at the watch: it downloads the update and asks to install it.", [("OK", true, Close)]));
            })], notes: notes));
    }

    /// <summary>Looks for a newer release: quietly at start (once), or saying what it found when asked.</summary>
    public async void Check(bool asked)
    {
        if (AppUpdates.Platform is null) return;
        if (!asked)
        {
            if (_checkedOnStart) return;
            _checkedOnStart = true;
        }
        if (asked) Show(Card("Checking for updates…", "", [], progress: null, busy: true));
        AppUpdate? update;
        try
        {
            update = await AppUpdates.CheckAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            if (asked) Show(Card("Couldn't check for updates", "GitHub could not be reached: " + ex.Message, [("OK", true, Close)]));
            return;
        }
        if (update is null)
        {
            // The phone is up to date: the Galaxy Watch app may not be.
            if (WatchFeed.WearVersion is not null)
            {
                CheckWatch(asked);
                return;
            }
            if (asked) Show(Card("azMUD is up to date", $"Version {AppUpdates.Platform.InstalledVersion} is the newest.", [("OK", true, Close)]));
            return;
        }
        Offer(update);
    }

    private void Offer(AppUpdate update)
    {
        var notes = update.Notes.Length > 0 ? update.Notes : "No notes for this release.";
        var size = update.ApkSize > 0 ? $" ({update.ApkSize / 1024.0 / 1024.0:0} MB)" : "";
        Show(Card($"azMUD {update.Version} is available", $"You have {AppUpdates.Platform?.InstalledVersion}. {update.Title}{size}",
            [("Later", false, Close), ("Update", true, () => Download(update))], notes: notes));
    }

    private async void Download(AppUpdate update)
    {
        var installer = AppUpdates.Platform;
        if (installer is null) return;
        // Android has to let azMUD install apps first: its switch, once.
        if (!installer.CanInstallPackages)
        {
            Show(Card("Allow azMUD to install updates",
                "Android asks once: turn on \"Allow from this source\" for azMUD, come back, and tap Update again.",
                [("Cancel", false, Close), ("Open Settings", false, installer.OpenInstallPermission), ("Update", true, () => Download(update))]));
            return;
        }
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, Foreground = AppTheme.Accent, Background = AppTheme.Track, MinWidth = 0 };
        Show(Card($"Downloading azMUD {update.Version}…", update.ApkName, [("Cancel", false, () => { work.Cancel(); Close(); })], progress: bar));
        try
        {
            var file = await AppUpdates.DownloadAsync(update, new Progress<double>(p => Dispatcher.UIThread.Post(() => bar.Value = p)), work.Token);
            if (work.IsCancellationRequested) return;
            Close();
            installer.Install(file);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Show(Card("The download failed", ex.Message, [("Close", false, Close), ("Try Again", true, () => Download(update))]));
        }
    }

    private void Show(Control card)
    {
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0x08, 0x06, 0x04)) };
        _layer.Children.Clear();
        _layer.Children.Add(shade);
        _layer.Children.Add(card);
        _layer.IsVisible = true;
    }

    private void Close()
    {
        _layer.IsVisible = false;
        _layer.Children.Clear();
    }

    private static Control Card(string title, string detail, (string Label, bool Main, Action Act)[] buttons,
        ProgressBar? progress = null, bool busy = false, string? notes = null)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Classes = { "title" } });
        if (detail.Length > 0) body.Children.Add(new TextBlock { Text = detail, FontSize = 14, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap });
        if (busy) body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Foreground = AppTheme.Accent, Background = AppTheme.Track, MinWidth = 0 });
        if (progress is not null) body.Children.Add(progress);
        if (notes is not null)
            body.Children.Add(new Border
            {
                MaxHeight = 320, CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Line,
                BorderThickness = new Thickness(1), Padding = new Thickness(12, 8),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = new TextBlock { Text = notes, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Text },
                },
            });
        if (buttons.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (label, main, act) in buttons)
            {
                var button = new Button
                {
                    Content = label, Height = 42, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(10), FontWeight = main ? FontWeight.Bold : FontWeight.Normal,
                    Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
                    BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1), VerticalContentAlignment = VerticalAlignment.Center,
                };
                button.Click += (_, _) => act();
                row.Children.Add(button);
            }
            body.Children.Add(row);
        }
        return new Border
        {
            Child = body, MaxWidth = 520, Margin = new Thickness(16), Padding = new Thickness(18),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(16), Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 16 40 0 #B0000000"),
        };
    }
}
