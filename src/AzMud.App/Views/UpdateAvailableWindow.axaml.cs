using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace AzMud.App.Views;

/// <summary>
/// Update Available (the <c>AutoUpdate</c> preference's "tell me", and Help › Check for Updates…): a newer release, with
/// its notes. Update Now closes with true (the app downloads it and restarts to install it); Later, Escape or the close
/// button with false. Release Page opens the release on GitHub.
/// </summary>
public partial class UpdateAvailableWindow : Window
{
    public UpdateAvailableWindow() : this("azMUD", "", null)
    {
    }

    public UpdateAvailableWindow(string version, string notes, Uri? page)
    {
        InitializeComponent();
        Heading.Text = $"azMUD {version} is available";
        Notes.Text = Readable(notes);
        UpdateButton.Click += (_, _) => Close(true);
        LaterButton.Click += (_, _) => Close(false);
        PageButton.IsVisible = page is not null;
        PageButton.Click += (_, _) =>
        {
            if (page is not null) _ = Launcher.LaunchUriAsync(page);
        };
        Opened += (_, _) => UpdateButton.Focus();
    }

    /// <summary>Asks over <paramref name="owner"/>; true for Update Now.</summary>
    public static async Task<bool> AskAsync(Window owner, string version, string notes, Uri? page) =>
        await new UpdateAvailableWindow(version, notes, page).ShowDialog<bool?>(owner) == true;

    /// <summary>A release's notes (Markdown) as plain text: headings, bold and code marks dropped, bullets kept.</summary>
    internal static string Readable(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "No notes were published with this release.";
        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        text = Regex.Replace(text, @"^#{1,6}\s*", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"\*\*(.+?)\*\*", "$1");
        text = Regex.Replace(text, @"`([^`]+)`", "$1");
        text = Regex.Replace(text, @"^(\s*)[-*]\s+", "$1• ", RegexOptions.Multiline);
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }
}
