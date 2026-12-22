using AzMud.Core.Model;
using AzMud.Import.Native;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// The travel scripts that ship with DSLMUD (Presets/DSLMUD/travel.azmud.json, not in git): Main/Travel (travel,
/// setaffiliation, sethome, healer, mapsync and the clans' portal rooms), Main/Continents and Main/System/Automapper
/// (door marking, undo, the walk tracking travel uses). Merged into the DSLMUD session on every platform when the bundled
/// file is new to it (a fingerprint is kept in the session): the scripts become the bundled ones, settings it lacks are
/// added, and variables keep the session's own values, so a player's affiliation and home survive an update.
/// </summary>
internal static class PresetTravel
{
    private const string Resource = "preset/travel.azmud.json";
    private const string VersionOption = "preset.travel";

    /// <summary>Brings the travel scripts into <paramref name="profile"/> if the bundle has changed; true when it changed it.</summary>
    public static bool Apply(Profile profile)
    {
        try
        {
            using var stream = typeof(PresetTravel).Assembly.GetManifestResourceStream(Resource);
            if (stream is null) return false;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray()))[..16];
            if (profile.Options.GetValueOrDefault(VersionOption) == fingerprint) return false;
            buffer.Position = 0;
            var bundled = NativeProfileSerializer.Deserialize(buffer);
            Merge(profile.Root, bundled.Root);
            profile.Options[VersionOption] = fingerprint;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not add the travel scripts: {ex.Message}");
            return false;
        }
    }

    /// <summary>Classes are matched by name and merged; a setting replaces the session's of the same key, except variables (kept).</summary>
    private static void Merge(ClassFolder into, ClassFolder from)
    {
        var placed = new HashSet<SettingItem>();
        foreach (var item in from.Children.ToList())
        {
            if (item is ClassFolder cls)
            {
                var ownClass = into.Children.OfType<ClassFolder>().FirstOrDefault(c => string.Equals(c.Name, cls.Name, StringComparison.OrdinalIgnoreCase));
                if (ownClass is null) into.Add(item);
                else Merge(ownClass, cls);
                continue;
            }
            var key = Key(item);
            var own = into.Children.FirstOrDefault(c => c is not ClassFolder && !placed.Contains(c) && c.Kind == item.Kind && Key(c) == key);
            if (own is null) placed.Add(into.Add(item));
            else if (own is not Variable)
            {
                var index = into.Children.ToList().IndexOf(own);
                into.Remove(own);
                into.Insert(index, item);
                placed.Add(item);
            }
            else placed.Add(own);
        }
    }

    private static string Key(SettingItem item) =>
        item.Name is { Length: > 0 } name ? "name:" + name.ToLowerInvariant() : item switch
        {
            Trigger t => "pattern:" + t.Pattern,
            Alarm a => "time:" + a.TimeSpec,
            EventSetting e => "event:" + e.EventName.ToLowerInvariant(),
            ScriptedSetting x => "script:" + x.Script,
            _ => "",
        };
}
