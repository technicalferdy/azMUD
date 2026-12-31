using AzMud.Core.Model;
using AzMud.Import.Session;

namespace AzMud.App.Services;

/// <summary>One entry of cMUD's global session list.</summary>
/// <param name="LastConnected">When cMUD last connected it (Last Connected), if recorded.</param>
/// <param name="TotalSeconds">How long cMUD has had it connected (Total Time).</param>
/// <param name="PromptPassword">cMUD's "Prompt for password" (see <see cref="SessionProtection"/>).</param>
public sealed record CmudSessionEntry(string Name, string Host, int Port, string? Character, string? Password, string? Folder,
    DateTime? LastConnected = null, long TotalSeconds = 0, bool PromptPassword = false)
{
    /// <summary>
    /// The player's own: it has a character or a password, or has been connected. The rest are what cMUD's MUD directory
    /// is made of (<c>muds.db</c>, or a list it was added to): hundreds of MUDs nobody here has played.
    /// </summary>
    public bool IsOwn => Character is { Length: > 0 } || Password is { Length: > 0 } || LastConnected is not null || TotalSeconds > 0 || PromptPassword;
}

/// <summary>
/// Reads cMUD's global session list (<c>sessions.db</c>, in cMUD's data folder) so the sessions dialog can bring the
/// host, port and character of every session over, with its Last Connected and Total Time, through AzMud.Import's
/// <see cref="CmudSessionsDb"/> (cMUD 3.x's <c>chardb</c> + <c>hosts</c> tables; other files heuristically).
/// </summary>
public static class CmudSessionList
{
    /// <summary>The sessions in the file.</summary>
    /// <exception cref="InvalidDataException">The file is not an SQLite 3 database or has no session table.</exception>
    public static IReadOnlyList<CmudSessionEntry> Read(string path) =>
        CmudSessionsDb.Read(path).Select(s => new CmudSessionEntry(s.Name, s.Host, s.Port, s.Character, s.Password, s.Folder, s.LastConnected, s.TotalSeconds,
            s.PromptPassword)).ToList();

    /// <summary>
    /// Adds a profile for every entry whose name is not in <paramref name="library"/> yet (a saved password goes to the
    /// credential store with the profile, through the library's store). Returns the profiles added.
    /// </summary>
    public static IReadOnlyList<Profile> Import(IEnumerable<CmudSessionEntry> entries, ProfileLibrary library)
    {
        var added = new List<Profile>();
        foreach (var e in entries)
        {
            if (library.Find(e.Name) is not null) continue;
            var profile = new Profile { Name = e.Name, Host = e.Host, Port = e.Port, Character = e.Character };
            if (e.Password is { Length: > 0 } pw)
            {
                profile.Password = pw;
                profile.SavePassword = true;
            }
            if (e.Folder is { Length: > 0 } folder) profile.Options["cmud.sessionFolder"] = folder;
            // cMUD's Last Connected and Total Time carry on.
            if (e.LastConnected is { } last) SessionPlayTime.SetLastConnected(profile, new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Local)));
            if (e.TotalSeconds > 0) SessionPlayTime.SetTotal(profile, TimeSpan.FromSeconds(e.TotalSeconds));
            if (e.PromptPassword) SessionProtection.SetEnabled(profile, true);
            added.Add(library.Add(profile));
        }
        return added;
    }
}
