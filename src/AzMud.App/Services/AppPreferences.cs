using System.Text.Json;
using System.Text.Json.Serialization;

namespace AzMud.App.Services;

/// <summary>
/// The application-wide preferences (per user): the "All sessions" values of the preferences registry
/// (<see cref="AzMud.App.Preferences.PreferenceCatalog"/>). The typed properties are the preferences azMUD had before the
/// registry, kept under their names so older files load unchanged; every other preference is in <see cref="Values"/>,
/// keyed by its registry id. Per-session values are in the profile (<c>Profile.Options</c>).
/// </summary>
public sealed class AppPreferences
{
    /// <summary>Preferences file format version; <see cref="JsonPreferencesStore"/> migrates older files.</summary>
    public const int CurrentVersion = 5;

    private Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public int Version { get; set; } = CurrentVersion;

    /// <summary>"Dark" (default: most MUDs assume a black background), "Light", or "System" (follow the OS).</summary>
    public string Theme { get; set; } = "Dark";

    public string FontFamily { get; set; } = PlatformInfo.DefaultMonospaceFont;
    public double FontSize { get; set; } = PlatformInfo.DefaultFontSize;
    public int ScrollbackLines { get; set; } = 20_000;
    public int HistorySize { get; set; } = 500;

    /// <summary>
    /// cMUD's behaviour (<c>AutoClear</c> off, the default): after Enter the command stays in the box, selected, so Enter
    /// sends it again and typing replaces it. Off: Enter clears the command line.
    /// </summary>
    public bool KeepInputSelected { get; set; } = true;

    /// <summary>Show the live bottom of the output in a pane while scrolled back.</summary>
    public bool SplitScrollback { get; set; } = true;

    /// <summary>
    /// Jump to the bottom of the output (ending the split) when a command is sent. Off, as in cMUD: the split stays until
    /// Ctrl+Z, or until the output is scrolled back down.
    /// </summary>
    public bool ScrollToEndOnInput { get; set; }

    /// <summary>
    /// No longer used (October 2026): the hint for typed text expanding an undefined <c>@variable</c>. Text sent to the
    /// MUD now keeps such an <c>@name</c>, as cMUD does. Kept so older preference files load.
    /// </summary>
    public bool WarnUndefinedVariables { get; set; }

    /// <summary>The package editor's "Hide wizard by default": the Script Text tab comes first, not the Pattern Wizard.</summary>
    public bool HideScriptWizard { get; set; }

    /// <summary>How the package editor's tree is sorted: "Name" (the default), "Priority", or "None" (the settings' own order).</summary>
    public string PackageEditorSort { get; set; } = "Name";

    /// <summary>Numeric keypad walks (KEY_PAD8 = north...) unless a macro overrides the key.</summary>
    public bool KeypadNavigation { get; set; } = true;

    /// <summary>
    /// Version 2's wrap column (0 = the window width). Version 3 keeps the column in the <c>WrapCol</c> and
    /// <c>AutoWrap</c> preferences (<see cref="Values"/>); this is read once when an older file is migrated.
    /// </summary>
    public int WrapColumn { get; set; }

    /// <summary>Show the sessions list when no session is open: at startup and when the last session tab is closed.</summary>
    public bool ShowSessionsOnStartup { get; set; } = true;

    /// <summary>
    /// The map panel was last shown (Tools › AutoMapper): a session without a saved layout starts with the map docked at the
    /// right. Each session's layout file remembers the rest.
    /// </summary>
    public bool MapperDocked { get; set; }

    /// <summary>No longer used (the dock layout keeps the map's size); kept so older preference files round-trip.</summary>
    public double MapperPanelWidth { get; set; } = 380;

    /// <summary>
    /// The session tabs open when azMUD last quit, in order (for the <c>RestoreSessions</c> preference): each the
    /// session's name, with <c>\toffline</c> after it when it was not connected.
    /// </summary>
    public List<string> OpenSessions { get; set; } = [];

    /// <summary>The index in <see cref="OpenSessions"/> of the tab that was active.</summary>
    public int ActiveSession { get; set; }

    /// <summary>The sessions list's folders (<see cref="SessionListFolders"/> paths), so an empty one is kept too.</summary>
    public List<string> SessionFolders { get; set; } = [];

    /// <summary>The sessions list's View › Show All: every session, whatever folder it is in.</summary>
    public bool SessionsShowAll { get; set; }

    /// <summary>The registry's other application-wide values, by preference id (case-insensitive), canonical strings.</summary>
    public Dictionary<string, string> Values
    {
        get => _values;
        set => _values = new Dictionary<string, string>(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public AppPreferences Clone()
    {
        var copy = (AppPreferences)MemberwiseClone();
        copy._values = new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
        copy.OpenSessions = [.. OpenSessions];
        copy.SessionFolders = [.. SessionFolders];
        return copy;
    }
}

public interface IPreferencesStore
{
    AppPreferences Load();
    void Save(AppPreferences preferences);
}

public sealed class JsonPreferencesStore(string path) : IPreferencesStore
{
    public JsonPreferencesStore() : this(AppPaths.PreferencesFile) { }

    public AppPreferences Load()
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var preferences = JsonSerializer.Deserialize(json, PreferencesJsonContext.Default.AppPreferences) ?? new AppPreferences();
                // Files without a version predate it; a missing "Version" deserializes to the new default, so check the text.
                if (!json.Contains("\"Version\"", StringComparison.Ordinal)) preferences.Version = 1;
                return Migrate(preferences);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not read preferences: {ex.Message}");
        }
        return new AppPreferences();
    }

    /// <summary>Brings preferences saved by an older version up to date.</summary>
    internal static AppPreferences Migrate(AppPreferences preferences)
    {
        // v1 wrote every default, including KeepInputSelected = true, so the new default would never apply.
        if (preferences.Version < 2) preferences.KeepInputSelected = false;
        // v3: the wrap column becomes cMUD's AutoWrap (wrap at the window width) and WrapCol (the column otherwise).
        if (preferences.Version < 3 && preferences.WrapColumn > 0)
        {
            preferences.Values.TryAdd("AutoWrap", "0");
            preferences.Values.TryAdd("WrapCol", preferences.WrapColumn.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        // v4: the user asked for cMUD's behaviour, the command kept and selected after Enter, as the default. Files wrote
        // every value, so the old default (cleared) is in them: switch it once.
        if (preferences.Version < 4) preferences.KeepInputSelected = true;
        // v5: sending a command no longer ends the split (cMUD's behaviour, Ctrl+Z does); the old default is in every file too.
        if (preferences.Version < 5) preferences.ScrollToEndOnInput = false;
        preferences.Version = AppPreferences.CurrentVersion;
        return preferences;
    }

    public void Save(AppPreferences preferences) =>
        AppPaths.WriteAllTextAtomic(path, JsonSerializer.Serialize(preferences, PreferencesJsonContext.Default.AppPreferences));
}

/// <summary>Source-generated serializer metadata for the preferences file (the published app is trimmed; reflection-based System.Text.Json is off).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(AppPreferences))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;
