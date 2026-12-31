using AzMud.Core.Model;
using AzMud.Import.Native;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// Saves sessions as the desktop app does: one folder per session, <c>&lt;data&gt;/sessions/&lt;name&gt;/</c>, with the
/// profile (connection and the whole settings tree) in <c>session.azmud.json</c>, AzMud.Import's native format. A session
/// folder can be copied between the iPad and the desktop app.
/// </summary>
/// <remarks>Passwords are not saved (there is no Keychain support yet). The UI thread only.</remarks>
public sealed class MobileProfileStore(string dataRoot)
{
    public const string ProfileFileName = "session.azmud.json";

    public string DataRoot { get; } = dataRoot;

    public string SessionsDirectory => Path.Combine(DataRoot, "sessions");

    /// <summary>The app's theme (one line: its id), for every session.</summary>
    public string ThemeFile => Path.Combine(DataRoot, "theme.txt");

    /// <summary>The session folder of <paramref name="profile"/>: Lua scripts, zScript data and the saved profile.</summary>
    public string FolderOf(Profile profile) => Path.Combine(SessionsDirectory, SafeName(profile.Name));

    /// <summary>The iPad's layout of the session (the desktop app's <c>layout.json</c> is left as it is).</summary>
    public string LayoutFile(Profile profile) => Path.Combine(FolderOf(profile), "layout.ipad.json");

    /// <summary>The phone's layout of the session (its pages and pinned panes), kept apart from the tablet's.</summary>
    public string PhoneLayoutFile(Profile profile) => Path.Combine(FolderOf(profile), "layout.phone.json");

    /// <summary>The desktop app's layout of the session, when its folder came from the desktop: the iPad starts from it.</summary>
    public string DesktopLayoutFile(Profile profile) => Path.Combine(FolderOf(profile), "layout.json");

    /// <summary>The session's named layouts (Windows › Save Layout As…), as the desktop: <c>layouts/&lt;name&gt;.json</c>.</summary>
    public string NamedLayoutsFolder(Profile profile) => Path.Combine(FolderOf(profile), "layouts");

    public string NamedLayoutFile(Profile profile, string name) => Path.Combine(NamedLayoutsFolder(profile), SafeName(name.Trim()) + ".json");

    /// <summary>The layout sessions start with when they have none of their own (Windows › Save as Default Layout).</summary>
    public string DefaultLayoutFile => Path.Combine(DataRoot, "layouts", "default.json");

    /// <summary>The phone's default layout (Save as Default Layout on a phone).</summary>
    public string DefaultPhoneLayoutFile => Path.Combine(DataRoot, "layouts", "default.phone.json");

    public bool IsSaved(Profile profile) => File.Exists(Path.Combine(FolderOf(profile), ProfileFileName));

    /// <summary>A session name no saved session has yet (<c>Name</c>, <c>Name (2)</c>…).</summary>
    public string UniqueName(string wanted)
    {
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? wanted : $"{wanted} ({n})";
            if (!File.Exists(Path.Combine(SessionsDirectory, SafeName(name), ProfileFileName))) return name;
        }
    }

    /// <summary>Every saved session; files that cannot be read are skipped (and reported to the trace log).</summary>
    public List<Profile> LoadAll()
    {
        var profiles = new List<Profile>();
        if (!Directory.Exists(SessionsDirectory)) return profiles;
        foreach (var folder in Directory.EnumerateDirectories(SessionsDirectory).Order(StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.Combine(folder, ProfileFileName);
            if (!File.Exists(file)) continue;
            try
            {
                profiles.Add(NativeProfileSerializer.Deserialize(File.ReadAllText(file)));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"azMUD: could not read {file}: {ex.Message}");
            }
        }
        return profiles;
    }

    private readonly object _saving = new();

    /// <summary>Writes the profile (through a temporary file, so a failed write never leaves half a file).</summary>
    public void Save(Profile profile)
    {
        var folder = Directory.CreateDirectory(FolderOf(profile)).FullName;
        var path = Path.Combine(folder, ProfileFileName);
        var temp = path + ".tmp";
        // One at a time: the screen and the script thread both save.
        lock (_saving)
        {
            File.WriteAllText(temp, NativeProfileSerializer.Serialize(profile));
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>Removes the saved profile; the session folder's scripts, data and logs stay.</summary>
    public void Delete(Profile profile)
    {
        var path = Path.Combine(FolderOf(profile), ProfileFileName);
        if (File.Exists(path)) File.Delete(path);
    }

    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c is ':' or '/' or '\\' ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Session" : safe;
    }
}
