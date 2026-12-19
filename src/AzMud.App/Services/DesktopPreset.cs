using AzMud.Core.Model;
using AzMud.Import;
using AzMud.Mobile.Maps;

namespace AzMud.App.Services;

/// <summary>
/// The DSLMUD session this build ships with, as the phone app does (src/AzMud.Mobile/Sessions/PresetSession.cs): DSL's
/// connection (dsl.dsl-mud.org, port 443), its cMUD settings (DSLPNP.xml), the desktop window layout it was set up with,
/// and DSL's world map (~/.azMUD/maps/DSLMud.dbm) as its map. The files are compiled in only when they are on the build
/// machine (src/AzMud.Mobile/Presets, kept out of git). The session is made once, at a start where no session connects to
/// DSL yet; after that it is the player's like any other. A session of their own for DSL keeps its settings; if it has no
/// map, DSL's is attached.
/// No name or password is in it: the login is the player's.
/// </summary>
internal static class DesktopPreset
{
    public const string Name = "DSLMUD";
    public const string Host = "dsl.dsl-mud.org";
    public const int Port = 443;

    private const string SettingsResource = "preset/DSLPNP.xml";
    private const string LayoutResource = "preset/layout.desktop.json";

    /// <summary>Makes the DSLMUD session if this build carries it and no session connects to DSL. Never throws.</summary>
    public static void Ensure(ProfileLibrary library)
    {
        try
        {
            var assembly = typeof(DesktopPreset).Assembly;
            if (assembly.GetManifestResourceInfo(SettingsResource) is null) return;
            var dsl = library.Profiles.Where(p => string.Equals(p.Host?.Trim(), Host, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.Name, Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (dsl.Count > 0)
            {
                // The player's own DSL sessions keep their settings; one with no map (or whose map file is gone) gets DSL's.
                AttachMap(library, dsl);
                return;
            }
            var profile = Create();
            library.Add(profile);
            WriteLayout(profile);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not make the {Name} session: {ex.Message}");
        }
    }

    /// <summary>DSL's world map as the map of DSL sessions that have none (or whose map file is missing).</summary>
    private static void AttachMap(ProfileLibrary library, IEnumerable<Profile> sessions)
    {
        var needing = sessions.Where(p => p.MapFile is not { Length: > 0 } file || !File.Exists(file)).ToList();
        if (needing.Count == 0) return;
        WorldMap.InstallBundled();
        if (!File.Exists(WorldMap.FilePath)) return;
        foreach (var profile in needing)
        {
            profile.MapFile = WorldMap.FilePath;
            library.Save(profile);
        }
    }

    /// <summary>A new DSLMUD profile: the bundled settings imported into it, connected to DSL, with DSL's map.</summary>
    private static Profile Create()
    {
        var profile = new Profile { Name = Name, Host = Host, Port = Port };
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "azMUD-preset-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // The importer reads files (and tells the format from the extension): write the bundled XML out first.
            var path = Path.Combine(folder, "DSLPNP.xml");
            using (var source = Open(SettingsResource))
            using (var target = File.Create(path))
                source.CopyTo(target);
            CmudImportService.Merge(SettingsImporter.Import(path), profile);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // The XML holds no host; the merge only fills blanks, so put the connection back in case it did.
        profile.Host = Host;
        profile.Port = Port;
        // DSL's world map, shipped with the build (Level Up finds its way with it too).
        WorldMap.InstallBundled();
        if (File.Exists(WorldMap.FilePath)) profile.MapFile = WorldMap.FilePath;
        return profile;
    }

    /// <summary>The bundled desktop layout as the session's starting layout (sessions/DSLMUD/layout.json).</summary>
    private static void WriteLayout(Profile profile)
    {
        if (typeof(DesktopPreset).Assembly.GetManifestResourceInfo(LayoutResource) is null) return;
        var file = AppPaths.SessionLayoutFile(profile);
        if (File.Exists(file)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var layout = Open(LayoutResource);
        using var target = File.Create(file);
        layout.CopyTo(target);
    }

    private static Stream Open(string resource) =>
        typeof(DesktopPreset).Assembly.GetManifestResourceStream(resource)
        ?? throw new FileNotFoundException($"The app is missing its bundled {resource}.");
}
