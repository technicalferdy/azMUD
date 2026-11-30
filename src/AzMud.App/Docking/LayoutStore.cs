using AzMud.App.Services;
using AzMud.Core.Model;

namespace AzMud.App.Docking;

/// <summary>
/// Reads and writes the session layouts (a file per session; tests use <see cref="MemoryLayoutStore"/>), the layouts saved
/// under a name for a session (Layout › Save Layout As…, Load Layout…) and the application-wide default layout that sessions
/// without a layout of their own start with (Layout › Save Layout as Default).
/// </summary>
public interface ILayoutStore
{
    /// <summary>The saved layout of <paramref name="profile"/>'s session, or null when there is none (or it cannot be read).</summary>
    LayoutState? Load(Profile profile);

    void Save(Profile profile, LayoutState layout);

    /// <summary>The names of the layouts saved for the session, in order.</summary>
    IReadOnlyList<string> NamedLayouts(Profile profile) => [];

    /// <summary>The session's layout called <paramref name="name"/> (any case), or null.</summary>
    LayoutState? LoadNamed(Profile profile, string name) => null;

    /// <summary>Saves the session's layout under a name (replacing one of that name).</summary>
    void SaveNamed(Profile profile, string name, LayoutState layout) { }

    /// <summary>Deletes a named layout of the session; false when there is none.</summary>
    bool DeleteNamed(Profile profile, string name) => false;

    /// <summary>The application-wide default layout, or null (azMUD's built-in layout is used).</summary>
    LayoutState? LoadDefault() => null;

    /// <summary>Saves the application-wide default layout; null removes it (back to azMUD's built-in layout).</summary>
    void SaveDefault(LayoutState? layout) { }
}

/// <summary>
/// The session's <c>layout.json</c> (<see cref="AppPaths.SessionLayoutFile"/>), its named layouts in
/// <c>sessions/&lt;session&gt;/layouts/&lt;name&gt;.json</c> and the default layout in <c>layouts/default.json</c> of the azMUD folder.
/// </summary>
public sealed class FileLayoutStore : ILayoutStore
{
    /// <summary>The folder of a session's named layouts.</summary>
    public static string NamedFolder(Profile profile) => Path.Combine(SessionFolders.PathsFor(profile).Directory, "layouts");

    /// <summary>The application-wide default layout file.</summary>
    public static string DefaultFile => Path.Combine(AppPaths.ConfigDirectory, "layouts", "default.json");

    public IReadOnlyList<string> NamedLayouts(Profile profile)
    {
        var folder = NamedFolder(profile);
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.json").Select(f => ReadName(f) ?? Path.GetFileNameWithoutExtension(f))
                    .Order(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public LayoutState? LoadNamed(Profile profile, string name) => Read(NamedFile(profile, name));

    public void SaveNamed(Profile profile, string name, LayoutState layout)
    {
        layout.Name = name.Trim();
        Write(NamedFile(profile, name), layout);
    }

    public bool DeleteNamed(Profile profile, string name)
    {
        var path = NamedFile(profile, name);
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public LayoutState? LoadDefault() => Read(DefaultFile);

    public void SaveDefault(LayoutState? layout)
    {
        if (layout is not null)
        {
            Write(DefaultFile, layout);
            return;
        }
        try { File.Delete(DefaultFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string NamedFile(Profile profile, string name) => AppPaths.ExistingEntry(NamedFolder(profile), AppPaths.SafeName(name.Trim()) + ".json");

    private static string? ReadName(string path) => Read(path)?.Name;

    private static LayoutState? Read(string path)
    {
        try
        {
            return File.Exists(path) ? LayoutSerializer.Deserialize(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not read the layout {path}: {ex.Message}");
            return null;
        }
    }

    private static void Write(string path, LayoutState layout)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AppPaths.WriteAllTextAtomic(path, LayoutSerializer.Serialize(layout));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not save the layout {path}: {ex.Message}");
        }
    }

    public LayoutState? Load(Profile profile)
    {
        var path = AppPaths.SessionLayoutFile(profile);
        try
        {
            return File.Exists(path) ? LayoutSerializer.Deserialize(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not read the layout {path}: {ex.Message}");
            return null;
        }
    }

    public void Save(Profile profile, LayoutState layout)
    {
        var path = AppPaths.SessionLayoutFile(profile);
        try
        {
            AppPaths.WriteAllTextAtomic(path, LayoutSerializer.Serialize(layout));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not save the layout {path}: {ex.Message}");
        }
    }
}

/// <summary>Layouts kept in memory (tests), by profile name.</summary>
public sealed class MemoryLayoutStore : ILayoutStore
{
    private readonly Dictionary<string, string> _saved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The saved JSON by profile name.</summary>
    public IReadOnlyDictionary<string, string> Saved => _saved;

    public LayoutState? Load(Profile profile) =>
        _saved.TryGetValue(profile.Name, out var json) ? LayoutSerializer.Deserialize(json) : null;

    public void Save(Profile profile, LayoutState layout) => _saved[profile.Name] = LayoutSerializer.Serialize(layout);

    private readonly Dictionary<(string Profile, string Name), string> _named = new();
    private string? _default;

    /// <summary>The application-wide default layout's JSON, or null.</summary>
    public string? DefaultJson => _default;

    public IReadOnlyList<string> NamedLayouts(Profile profile) =>
        _named.Keys.Where(k => string.Equals(k.Profile, profile.Name, StringComparison.OrdinalIgnoreCase)).Select(k => k.Name)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();

    public LayoutState? LoadNamed(Profile profile, string name) =>
        _named.FirstOrDefault(kv => string.Equals(kv.Key.Profile, profile.Name, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(kv.Key.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)).Value is { } json
            ? LayoutSerializer.Deserialize(json) : null;

    public void SaveNamed(Profile profile, string name, LayoutState layout)
    {
        DeleteNamed(profile, name);
        layout.Name = name.Trim();
        _named[(profile.Name, name.Trim())] = LayoutSerializer.Serialize(layout);
    }

    public bool DeleteNamed(Profile profile, string name)
    {
        var key = _named.Keys.FirstOrDefault(k => string.Equals(k.Profile, profile.Name, StringComparison.OrdinalIgnoreCase)
                                                   && string.Equals(k.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        return key.Name is not null && _named.Remove(key);
    }

    public LayoutState? LoadDefault() => _default is null ? null : LayoutSerializer.Deserialize(_default);

    public void SaveDefault(LayoutState? layout) => _default = layout is null ? null : LayoutSerializer.Serialize(layout);
}
