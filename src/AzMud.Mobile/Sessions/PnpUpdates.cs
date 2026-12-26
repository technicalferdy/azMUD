using System.Text;
using System.Text.RegularExpressions;
using AzMud.Core.Model;
using AzMud.Import;

namespace AzMud.Mobile.Sessions;

/// <summary>A PNP read and ready to use: its settings, and its version ("2026-12-26.1430", or "" for a file without one).</summary>
internal sealed record PnpPackage(SettingsImportResult Import, string Version)
{
    public ClassFolder Root => Import.Profile.Root;
}

/// <summary>
/// The newest DSLPNP (DSL's scripts for the DSLMUD session): the published copy on Google Drive, or the one this build
/// ships with when that is newer or Drive can't be reached. New scripts reach players without a new azMUD: the file on
/// Drive is replaced (Manage versions, so its address stays), stamped by build/pnp-stamp.sh.
/// </summary>
internal static partial class PnpUpdates
{
    /// <summary>
    /// The published DSLPNP.xml. "confirm=t" is what the button on Drive's own "can't scan this file for viruses" page
    /// sends: without it that page comes instead of the file. AZMUD_PNP_URL uses another address (tests).
    /// </summary>
    private static string Address => Environment.GetEnvironmentVariable("AZMUD_PNP_URL") is { Length: > 0 } other ? other
        : "https://drive.usercontent.google.com/download?id=1fce6VMEzyMCBSjPZnUUqhXS7wnYxywn7&export=download&confirm=t";

    private const string Resource = "preset/DSLPNP.xml";

    /// <summary>More than this is not our file.</summary>
    private const int LargestFile = 8 * 1024 * 1024;

    /// <summary>A PNP has far more settings than this: less is a file cut short, or another one.</summary>
    private const int FewestSettings = 1000;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    [GeneratedRegex(@"<!--\s*pnp-version:\s*([0-9][0-9.\-]*)\s*-->")]
    private static partial Regex VersionMark();

    /// <summary>
    /// The newest PNP, and why Drive's could not be looked at (null: it was). The package is null only when there is none
    /// at all. Versions are dates, so they sort as text.
    /// </summary>
    public static async Task<(PnpPackage? Newest, string? Problem)> FindAsync()
    {
        var bundled = await Task.Run(Bundled).ConfigureAwait(false);
        PnpPackage? published = null;
        string? problem = null;
        try
        {
            var bytes = await DownloadAsync().ConfigureAwait(false);
            published = await Task.Run(() => Read(bytes)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex is TaskCanceledException ? "it took too long to answer" : ex.Message;
        }
        var newest = published is null ? bundled : bundled is null || string.CompareOrdinal(published.Version, bundled.Version) >= 0 ? published : bundled;
        return (newest, problem);
    }

    /// <summary>The PNP this build ships with, or null.</summary>
    public static PnpPackage? Bundled()
    {
        try
        {
            using var stream = typeof(PnpUpdates).Assembly.GetManifestResourceStream(Resource);
            if (stream is null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Read(buffer.ToArray());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not read the bundled PNP: {ex.Message}");
            return null;
        }
    }

    private static async Task<byte[]> DownloadAsync()
    {
        using var response = await Http.GetAsync(Address, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > LargestFile) throw new InvalidDataException("the file there is too large to be the PNP");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>Reads a PNP file, and makes sure it is one, whole (a web page, or half a file, is refused).</summary>
    private static PnpPackage Read(byte[] bytes)
    {
        var start = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        if (!start.Contains("<cmud", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("the file there is not a PNP");
        var version = VersionMark().Match(start) is { Success: true } mark ? mark.Groups[1].Value : "";
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "azMUD-pnp-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // The importer reads files (and tells the format from the extension).
            var path = Path.Combine(folder, "DSLPNP.xml");
            File.WriteAllBytes(path, bytes);
            var import = SettingsImporter.Import(path);
            var root = import.Profile.Root;
            var classes = root.Descendants().OfType<ClassFolder>().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (root.Descendants().Count() < FewestSettings || !classes.Contains("Travel") || !classes.Contains("Captures"))
                throw new InvalidDataException("the file there is not a complete PNP");
            return new PnpPackage(import, version);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
