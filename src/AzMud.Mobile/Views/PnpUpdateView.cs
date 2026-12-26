using AzMud.Core.Model;
using AzMud.Import.Native;
using AzMud.Mobile.Sessions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>What <see cref="PnpUpdateFlow"/> needs from the app it runs in (the phone and tablet app, the desktop).</summary>
internal sealed class PnpUpdateHost
{
    /// <summary>The DSLMUD session's profile (the open session's, when it is open), or null when there is none.</summary>
    public required Func<Profile?> Session { get; init; }

    /// <summary>The session's own folder, for the copy kept from before an update.</summary>
    public required Func<Profile, string> Folder { get; init; }

    public required Action<Profile> Save { get; init; }

    /// <summary>The settings changed: an open session's scripts take the new ones.</summary>
    public required Action<Profile> SettingsChanged { get; init; }

    /// <summary>Shows the PNP screen with this in it, in place of what it had.</summary>
    public required Action<PnpUpdateView> Show { get; init; }

    public required Action Close { get; init; }
}

/// <summary>
/// The PNP update: looks for a newer PNP (<see cref="PnpUpdates"/>), and shows its own screen, apart from the app's update:
/// "There is a PNP Update available", what it changes, and Update PNP / Later. Nothing changes until Update PNP; the
/// session is copied first, and only scripts that are still the PNP's change (<see cref="PnpMerge"/>).
/// </summary>
internal sealed class PnpUpdateFlow(PnpUpdateHost host)
{
    /// <summary>Copies kept from before an update.</summary>
    private const int CopiesKept = 3;

    private bool _busy;

    public DateTime LastCheck { get; private set; }

    /// <summary>Looks for a newer PNP: quietly, or saying what it found when asked.</summary>
    public async void Check(bool asked)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            LastCheck = DateTime.UtcNow;
            if (host.Session() is not { } profile)
            {
                if (asked) Say("No PNP here", "The PNP belongs to the DSLMUD session, and there is no session of that name.");
                return;
            }
            if (asked) host.Show(new PnpUpdateView("Checking for PNP updates…", busy: true));
            var (newest, problem) = await PnpUpdates.FindAsync();
            var have = profile.Options.GetValueOrDefault(PnpMerge.VersionOption) ?? "";
            if (newest is null || have.Length > 0 && string.CompareOrdinal(newest.Version, have) <= 0)
            {
                if (!asked) return;
                if (problem is not null) Say("Couldn't check for PNP updates", $"The PNP online could not be read: {problem}. Your scripts have not been changed.");
                else UpToDate(have);
                return;
            }
            // Worked out on a copy, away from the screen: the session may be running.
            var copy = NativeProfileSerializer.Serialize(profile);
            var changes = await Task.Run(() => PnpMerge.Preview(NativeProfileSerializer.Deserialize(copy), newest.Root));
            if (!changes.Any)
            {
                // The same scripts under a newer date: nothing to ask about.
                PnpMerge.Apply(profile, newest.Root, newest.Version);
                host.Save(profile);
                if (asked) UpToDate(newest.Version);
                return;
            }
            Offer(profile, newest, have, changes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: the PNP update check failed: {ex}");
            if (asked) Say("Couldn't check for PNP updates", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private void Offer(Profile profile, PnpPackage pnp, string have, PnpChanges changes)
    {
        var from = have.Length > 0 ? $"You have {Shown(have)}. " : "";
        host.Show(new PnpUpdateView("There is a PNP Update available",
            $"New DSL scripts for your DSLMUD session, from {Shown(pnp.Version)}. {from}Nothing changes until you choose Update PNP.",
            changes, "Your own scripts, anything you changed, your data and your window layout are not touched.",
            [("Later", false, host.Close), ("Update PNP", true, () => Update(profile, pnp))]));
    }

    private void Update(Profile profile, PnpPackage pnp)
    {
        try
        {
            // The session may have been reset, or opened from another copy, while the screen was up.
            var session = host.Session() ?? profile;
            Keep(session);
            var changes = PnpMerge.Apply(session, pnp.Root, pnp.Version);
            host.Save(session);
            host.SettingsChanged(session);
            var parts = new List<string>();
            if (changes.Updated.Count > 0) parts.Add($"{changes.Updated.Count} updated");
            if (changes.Added.Count > 0) parts.Add($"{changes.Added.Count} new");
            if (changes.Retired.Count > 0) parts.Add($"{changes.Retired.Count} retired");
            if (changes.Kept.Count > 0) parts.Add($"{changes.Kept.Count} of yours kept");
            Say("PNP updated", $"{string.Join(", ", parts)}. A copy of the session from before is in its backups folder.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: the PNP update failed: {ex}");
            Say("The PNP was not updated", ex.Message);
        }
    }

    /// <summary>The session as it is now, in its backups folder. An update does not go on without it.</summary>
    private void Keep(Profile profile)
    {
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder(profile), "backups")).FullName;
        File.WriteAllText(Path.Combine(folder, $"before-pnp-{DateTime.Now:yyyy-MM-dd-HHmmss}.azmud.json"), NativeProfileSerializer.Serialize(profile));
        foreach (var old in Directory.EnumerateFiles(folder, "before-pnp-*.azmud.json").OrderDescending(StringComparer.Ordinal).Skip(CopiesKept).ToList())
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void UpToDate(string version) => Say("Your PNP is up to date", version.Length > 0 ? $"You have the newest scripts, from {Shown(version)}." : "You have the newest scripts.");

    private void Say(string title, string text) => host.Show(new PnpUpdateView(title, text, buttons: [("OK", true, host.Close)]));

    /// <summary>"2026-12-26.1430" as "26 December 2026".</summary>
    private static string Shown(string version) =>
        DateTime.TryParseExact(version.Split('.')[0], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : version.Length > 0 ? version : "an unknown date";
}

/// <summary>The PNP screen: a title, what there is to say, what an update changes by name, and its buttons along the bottom.</summary>
internal sealed class PnpUpdateView : UserControl
{
    /// <summary>Names listed under each heading; the rest are counted.</summary>
    private const int Listed = 40;

    public PnpUpdateView(string title, string text = "", PnpChanges? changes = null, string? promise = null,
        (string Label, bool Main, Action Act)[]? buttons = null, bool busy = false)
    {
        var body = new StackPanel { Spacing = 14, MaxWidth = 620 };
        body.Children.Add(new PathIcon { Data = Icons.Scroll, Width = 40, Height = 40, Foreground = AppTheme.AccentText, HorizontalAlignment = HorizontalAlignment.Left });
        body.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = AppTheme.Text, TextWrapping = TextWrapping.Wrap, Classes = { "title" } });
        if (text.Length > 0) body.Children.Add(new TextBlock { Text = text, FontSize = 15, Foreground = AppTheme.Text, TextWrapping = TextWrapping.Wrap });
        if (busy) body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Foreground = AppTheme.Accent, MinWidth = 0 });
        if (promise is not null)
            body.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Background = AppTheme.KeyMain,
                Child = new TextBlock { Text = promise, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Text, TextWrapping = TextWrapping.Wrap },
            });
        if (changes is not null)
        {
            Section(body, "Yours, left as they are", changes.Kept);
            Section(body, "Updated", changes.Updated);
            Section(body, "New", changes.Added);
            Section(body, "Retired from the PNP", changes.Retired);
        }

        var layout = new DockPanel { LastChildFill = true };
        if (buttons is { Length: > 0 })
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', buttons.Select(b => b.Main ? "2*" : "*"))), ColumnSpacing = 10, MaxWidth = 620 };
            foreach (var ((label, main, act), index) in buttons.Select((b, i) => (b, i)))
            {
                var button = new Button
                {
                    Content = label, MinHeight = 48, CornerRadius = new CornerRadius(12), FontSize = 16, FontWeight = main ? FontWeight.Bold : FontWeight.Normal,
                    Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
                    BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                };
                button.Click += (_, _) => act();
                Grid.SetColumn(button, index);
                row.Children.Add(button);
            }
            var foot = new Border { Child = row, Padding = new Thickness(20, 12, 20, 20), Background = AppTheme.Bar, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            DockPanel.SetDock(foot, Avalonia.Controls.Dock.Bottom);
            layout.Children.Add(foot);
        }
        layout.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body, Padding = new Thickness(20, 28, 20, 20) });
        // Over the whole app: nothing under it is tapped through it.
        Content = new Border { Background = AppTheme.Background, Child = layout };
    }

    private static void Section(StackPanel body, string heading, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        var list = string.Join("\n", names.Take(Listed));
        if (names.Count > Listed) list += $"\nand {names.Count - Listed} more";
        body.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = $"{heading} ({names.Count})", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.AccentText },
                new TextBlock { Text = list, FontSize = 13.5, LineHeight = 20, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap },
            },
        });
    }
}
