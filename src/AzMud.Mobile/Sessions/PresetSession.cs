using AzMud.Core.Model;
using AzMud.Import;
using AzMud.Mobile.Views;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// The session this build ships with: DSLMUD (dsl.dsl-mud.org, port 443), its cMUD settings (Presets/DSLMUD/DSLPNP.xml)
/// and its desktop window layout (Presets/DSLMUD/layout.json), both compiled into the app when they are on the build
/// machine (they are kept out of git). It is created the first time
/// the app starts and saved like any other session, so changes made on the device are kept. When <see cref="Only"/> is
/// set it is the only session the start screen shows: no test worlds and no New Session form.
/// </summary>
internal static class PresetSession
{
    /// <summary>Show only this session (false gives back the test worlds and the New Session form).</summary>
    public static readonly bool Only = true;

    public const string Name = "DSLMUD";
    public const string Host = "dsl.dsl-mud.org";
    public const int Port = 443;

    private const string SettingsResource = "preset/DSLPNP.xml";
    private const string LayoutResource = "preset/layout.json";

    public static bool Is(Profile profile) => string.Equals(profile.Name, Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// DSL's vitals as gauges, read straight from the MUD's GMCP <c>char_data</c> (the values DSLPNP's own gauge buttons
    /// use, which only the desktop's button bar draws). A phone shows them as its Vitals row.
    /// </summary>
    private const string Gauges = "HP = char_data.hp / char_data.max_hp\nMP = char_data.mana / char_data.max_mana\nMV = char_data.move / char_data.max_move";

    private const string GaugesOption = "azmud.gmcp.gauges";

    private const string CapturesClass = "Captures";
    private const string CapturesVersionOption = "preset.captures";

    /// <summary>
    /// Brings a saved DSLMUD up to what this version of the app gives it: the GMCP gauges and, when the app's DSLPNP has
    /// changed, its settings (see <see cref="UpdateCaptures"/>). True when it changed something (the caller saves it).
    /// </summary>
    public static bool Update(Profile profile)
    {
        if (!Is(profile)) return false;
        var changed = false;
        if (!profile.Options.ContainsKey(GaugesOption))
        {
            profile.Options[GaugesOption] = Gauges;
            changed = true;
        }
        // The travel scripts (travel, setaffiliation, portals, continents, door marking): added once per bundle.
        return UpdateCaptures(profile) | PresetTravel.Apply(profile) | changed;
    }

    /// <summary>
    /// When the app's DSLPNP has changed since it was last done (a fingerprint of it is kept in the session), brings its
    /// settings into the session without a Reset Session: the Captures class is replaced whole, and everything else is
    /// merged (<see cref="MergeClass"/>): what the app has replaces the session's setting of the same name, what it lacks
    /// is added, and settings the app does not have are left as they are.
    /// </summary>
    private static bool UpdateCaptures(Profile profile)
    {
        string fingerprint;
        try
        {
            using var stream = Open(SettingsResource);
            fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))[..16];
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FileNotFoundException) { return false; }
        if (profile.Options.GetValueOrDefault(CapturesVersionOption) == fingerprint) return false;

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "azMUD-preset-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(folder, "DSLPNP.xml");
            using (var source = Open(SettingsResource))
            using (var target = File.Create(path))
                source.CopyTo(target);
            var preset = SettingsImporter.Import(path).Profile.Root;
            var builtIn = FindClass(preset, CapturesClass);
            if (builtIn is null) return false;
            builtIn.Parent?.Remove(builtIn);
            MergeClass(profile.Root, preset);
            var own = FindClass(profile.Root, CapturesClass);
            if (own?.Parent is { } parent)
            {
                var index = parent.Children.ToList().IndexOf(own);
                parent.Remove(own);
                parent.Insert(Math.Max(0, index), builtIn);
            }
            else
            {
                // No Captures class of its own (deleted): back in the same place as the app's (the first window).
                var home = profile.Root.Children.OfType<ClassFolder>().FirstOrDefault() ?? profile.Root;
                home.Add(builtIn);
            }
            profile.Options[CapturesVersionOption] = fingerprint;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not update the {Name} captures: {ex.Message}");
            return false;
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Merges the app's class <paramref name="from"/> into the session's <paramref name="into"/>. A class is matched by
    /// name and merged in turn (keeping whether the session has it on); a setting is matched by its kind and name (for one
    /// without a name: a trigger's pattern, an alarm's time, an event's name, a button's or menu item's caption, else its
    /// script) and replaced by the app's, in the same place. Variables the session already has keep their values (they
    /// hold its data: @Character, lists...). Anything new is added; anything the app does not have stays.
    /// </summary>
    private static void MergeClass(ClassFolder into, ClassFolder from)
    {
        // What this merge put here: two of the app's settings with one key (two triggers on one pattern) both stay.
        var placed = new HashSet<SettingItem>();
        foreach (var item in from.Children.ToList())
        {
            if (item is ClassFolder cls)
            {
                var ownClass = into.Children.OfType<ClassFolder>()
                    .FirstOrDefault(c => string.Equals(c.Name, cls.Name, StringComparison.OrdinalIgnoreCase));
                if (ownClass is null) into.Add(item);
                else MergeClass(ownClass, cls);
                continue;
            }
            var key = MergeKey(item);
            var own = into.Children.FirstOrDefault(c => c is not ClassFolder && !placed.Contains(c) && c.Kind == item.Kind && MergeKey(c) == key);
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

    private static string MergeKey(SettingItem item) =>
        item.Name is { Length: > 0 } name ? "name:" + name.ToLowerInvariant() : item switch
        {
            Trigger t => "pattern:" + t.Pattern,
            Alarm a => "time:" + a.TimeSpec,
            EventSetting e => "event:" + e.EventName.ToLowerInvariant(),
            AzMud.Core.Model.Button b => "caption:" + b.Caption,
            AzMud.Core.Model.MenuItem m => "caption:" + m.Caption,
            ScriptedSetting x => "script:" + x.Script,
            _ => "",
        };

    private static ClassFolder? FindClass(ClassFolder root, string name) =>
        root.Descendants().OfType<ClassFolder>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A new DSLMUD session: the bundled settings imported into it, saved, with the bundled layout as its starting layout.
    /// If the settings cannot be read the session is still made (empty), so the app always has it.
    /// </summary>
    public static Profile Create(MobileProfileStore store)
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
            SettingsFiles.Merge(SettingsImporter.Import(path), profile);
            // The XML holds no host; the merge only fills blanks, so put the connection back in case it did.
            profile.Host = Host;
            profile.Port = Port;
            Update(profile);
            // On a phone, Chat leaves out the XPs window (the XP script's group tells); press and hold All to bring it back.
            profile.Options["phone.chat.hidden"] = "XPs";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not load the {Name} settings: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        try
        {
            store.Save(profile);
            // The desktop's layout.json is where a session starts from when it has no iPad layout of its own yet. Layouts
            // already there are the player's (the session's file was lost or unreadable) and stay; Reset Session removes them first.
            if (!File.Exists(store.DesktopLayoutFile(profile)))
            {
                using var layout = Open(LayoutResource);
                using var file = File.Create(store.DesktopLayoutFile(profile));
                layout.CopyTo(file);
            }
            // On a phone it starts from the app's phone layout (Layouts/layout.phone.json) instead.
            if (!File.Exists(store.PhoneLayoutFile(profile)) && Docking.BuiltInLayouts.Phone() is { } phone) File.WriteAllText(store.PhoneLayoutFile(profile), phone);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not save the {Name} session: {ex.Message}");
        }
        return profile;
    }

    /// <summary>Removes the session's saved profile and layouts (its logs and Lua scripts stay), ready to be made again.</summary>
    public static void Remove(MobileProfileStore store, Profile profile)
    {
        foreach (var file in new[] { store.LayoutFile(profile), store.PhoneLayoutFile(profile), store.DesktopLayoutFile(profile) })
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try { store.Delete(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Stream Open(string resource) =>
        typeof(PresetSession).Assembly.GetManifestResourceStream(resource)
        ?? throw new FileNotFoundException($"The app is missing its bundled {resource}.");
}
