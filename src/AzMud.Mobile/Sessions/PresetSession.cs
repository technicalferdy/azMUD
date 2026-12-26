using AzMud.Core.Model;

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

    private const string LayoutResource = "preset/layout.json";

    public static bool Is(Profile profile) => string.Equals(profile.Name, Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// DSL's vitals as gauges, read straight from the MUD's GMCP <c>char_data</c> (the values DSLPNP's own gauge buttons
    /// use, which only the desktop's button bar draws). A phone shows them as its Vitals row.
    /// </summary>
    private const string Gauges = "HP = char_data.hp / char_data.max_hp\nMP = char_data.mana / char_data.max_mana\nMV = char_data.move / char_data.max_move";

    private const string GaugesOption = "azmud.gmcp.gauges";

    /// <summary>
    /// Gives a saved DSLMUD the GMCP gauges if it has none. True when it changed something (the caller saves it). Its
    /// scripts are the player's to update: a newer PNP is offered on its own screen (<see cref="Views.PnpUpdateFlow"/>).
    /// </summary>
    public static bool Update(Profile profile)
    {
        if (!Is(profile)) return false;
        return profile.Options.TryAdd(GaugesOption, Gauges);
    }

    /// <summary>
    /// A new DSLMUD session: the bundled settings imported into it, saved, with the bundled layout as its starting layout.
    /// If the settings cannot be read the session is still made (empty), so the app always has it.
    /// </summary>
    public static Profile Create(MobileProfileStore store)
    {
        var profile = new Profile { Name = Name, Host = Host, Port = Port };
        if (PnpUpdates.Bundled() is { } pnp)
        {
            // What the PNP gives is remembered, so later updates change its scripts only (PnpMerge).
            PnpMerge.Remember(profile, pnp.Root, pnp.Version);
            Views.SettingsFiles.Merge(pnp.Import, profile);
            // The XML holds no host; the merge only fills blanks, so put the connection back in case it did.
            profile.Host = Host;
            profile.Port = Port;
        }
        Update(profile);
        // On a phone, Chat leaves out the XPs window (the XP script's group tells); press and hold All to bring it back.
        profile.Options["phone.chat.hidden"] = "XPs";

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
