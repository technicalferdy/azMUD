using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AzMud.Core.Model;
using AzMud.Import.Native;

namespace AzMud.Mobile.Sessions;

/// <summary>What a PNP update does to a session (or would do): the scripts by name, as the update screen lists them.</summary>
internal sealed record PnpChanges(
    IReadOnlyList<string> Updated, IReadOnlyList<string> Added, IReadOnlyList<string> Retired, IReadOnlyList<string> Kept)
{
    public bool Any => Updated.Count + Added.Count + Retired.Count > 0;
}

/// <summary>
/// Brings a session's PNP scripts (DSLPNP.xml) up to a newer PNP and touches nothing else. The session remembers what the
/// PNP gave it, a fingerprint for each setting (<see cref="BaselineOption"/>), so a setting is known to be the PNP's only
/// while it is exactly as the PNP made it:
/// <list type="bullet">
/// <item>still the PNP's: it becomes the new version (keeping whether it is on), or goes when the new PNP has retired it;</item>
/// <item>changed by the player, or theirs under the same name: left as it is;</item>
/// <item>a PNP setting or class the player deleted: stays deleted;</item>
/// <item>new in the PNP: added.</item>
/// </list>
/// Variables are never removed, and one whose value is no longer the PNP's holds the player's data and stays.
/// Used on the thread the session's scripts run on (the UI thread).
/// </summary>
internal static class PnpMerge
{
    /// <summary><see cref="Profile.Options"/> key: what the PNP last gave the session.</summary>
    public const string BaselineOption = "preset.pnp.baseline";

    /// <summary><see cref="Profile.Options"/> key: the PNP version last put in.</summary>
    public const string VersionOption = "preset.pnp.version";

    /// <summary>A setting of a tree: its place and name (hashed), its content (hashed), and the setting.</summary>
    private readonly record struct Entry(string Key, string Content, SettingItem Item);

    // ------------------------------------------------------------------ fingerprints

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 6);

    private static string NameOf(SettingItem item) =>
        item.Name is { Length: > 0 } name ? "name:" + name.ToLowerInvariant() : item switch
        {
            Trigger t => "pattern:" + t.Pattern,
            Alarm a => "time:" + a.TimeSpec,
            EventSetting e => "event:" + e.EventName.ToLowerInvariant(),
            Button b => "caption:" + b.Caption,
            MenuItem m => "caption:" + m.Caption,
            ScriptedSetting x => "script:" + x.Script,
            _ => "",
        };

    /// <summary>Every saved setting under <paramref name="root"/>, by key. Two of one name in a class are told apart by their order.</summary>
    private static Dictionary<string, Entry> Read(ClassFolder root)
    {
        // The content is what the profile's file would hold: an import, a session just loaded and a running one read the same.
        var contents = Contents(root);
        var entries = new Dictionary<string, Entry>();
        void Walk(ClassFolder folder, string path)
        {
            var seen = new Dictionary<string, int>();
            foreach (var item in folder.Children)
            {
                if (item.Transient || !contents.TryGetValue(item.Id, out var content)) continue;
                var own = path + "\n" + item.Kind + "\n" + NameOf(item);
                var number = seen[own] = seen.GetValueOrDefault(own) + 1;
                var key = Hash(number == 1 ? own : own + "\n#" + number);
                entries.TryAdd(key, new Entry(key, content, item));
                if (item is ClassFolder cls && number == 1) Walk(cls, path + "/" + cls.Name.ToLowerInvariant());
            }
        }
        Walk(root, "");
        return entries;
    }

    /// <summary>Each setting's content by its id: its saved JSON without its id, its children and whether it is on.</summary>
    private static Dictionary<string, string> Contents(ClassFolder root)
    {
        var holder = new Profile { Name = "pnp" };
        // A copy (ids kept): adding the settings themselves to another profile would take them out of this one.
        foreach (var item in ((ClassFolder)root.Clone(newIds: false)).Children.ToList()) holder.Root.Add(item);
        using var json = JsonDocument.Parse(NativeProfileSerializer.Serialize(holder));
        var contents = new Dictionary<string, string>();
        void Walk(JsonElement setting)
        {
            var text = new StringBuilder();
            string? id = null;
            foreach (var property in setting.EnumerateObject())
                switch (property.Name)
                {
                    case "id": id = property.Value.GetString(); break;
                    case "children":
                        foreach (var child in property.Value.EnumerateArray()) Walk(child);
                        break;
                    case "enabled" or "comment": break;
                    default: text.Append(property.Name).Append('=').Append(property.Value.GetRawText()).Append('\n'); break;
                }
            if (id is not null) contents[id] = Hash(text.ToString());
        }
        Walk(json.RootElement.GetProperty("root"));
        return contents;
    }

    /// <summary>One fingerprint for a whole PNP: two files with the same settings have the same one, however they are written.</summary>
    public static string Fingerprint(ClassFolder pnp) =>
        Hash(string.Join('\n', Read(pnp).Values.Select(e => e.Key + e.Content + (e.Item.Enabled ? "+" : "-")).Order(StringComparer.Ordinal)));

    // ------------------------------------------------------------------ what the PNP gave the session

    /// <summary>What a PNP gives: each setting's content and whether it is on, by key.</summary>
    internal sealed class Baseline
    {
        private readonly Dictionary<string, (string Content, bool On)> _given = [];

        public int Count => _given.Count;

        public static Baseline Of(ClassFolder pnp)
        {
            var baseline = new Baseline();
            foreach (var e in Read(pnp).Values) baseline._given[e.Key] = (e.Content, e.Item.Enabled);
            return baseline;
        }

        public (string Content, bool On)? this[string key] => _given.TryGetValue(key, out var given) ? given : null;

        /// <summary>How many of the session's settings are exactly this PNP's.</summary>
        internal int Matches(IEnumerable<(string Key, string Content)> settings) =>
            settings.Count(s => _given.TryGetValue(s.Key, out var given) && given.Content == s.Content);

        public override string ToString()
        {
            var text = new StringBuilder(_given.Count * 25);
            foreach (var (key, (content, on)) in _given) text.Append(key).Append(content).Append(on ? '+' : '-');
            return text.ToString();
        }

        public static Baseline? Parse(string? text)
        {
            if (text is not { Length: > 0 } || text.Length % 25 != 0) return null;
            var baseline = new Baseline();
            for (var i = 0; i < text.Length; i += 25)
                baseline._given[text.Substring(i, 12)] = (text.Substring(i + 12, 12), text[i + 24] == '+');
            return baseline;
        }
    }

    /// <summary>
    /// What the PNP gave <paramref name="profile"/>: its own record, else (a session from before there was one) the released
    /// PNP it matches best (Sessions/pnp-released.txt), else null: then nothing in it is known to be the PNP's.
    /// </summary>
    private static Baseline? BaselineOf(Profile profile, Dictionary<string, Entry> settings)
    {
        if (Baseline.Parse(profile.Options.GetValueOrDefault(BaselineOption)) is { } own) return own;
        var mine = settings.Values.Select(e => (e.Key, e.Content)).ToList();
        return Released().Select(b => (Baseline: b, Matches: b.Matches(mine))).Where(b => b.Matches > 0)
            .OrderByDescending(b => b.Matches).Select(b => b.Baseline).FirstOrDefault();
    }

    private static List<Baseline> Released()
    {
        using var stream = typeof(PnpMerge).Assembly.GetManifestResourceStream("preset/pnp-released.txt");
        if (stream is null) return [];
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Baseline.Parse(l.Trim())).OfType<Baseline>().ToList();
    }

    /// <summary>The PNP has just been put whole into a new session: remembers what it gave.</summary>
    public static void Remember(Profile profile, ClassFolder pnp, string version)
    {
        profile.Options[BaselineOption] = Baseline.Of(pnp).ToString();
        profile.Options[VersionOption] = version;
    }

    // ------------------------------------------------------------------ the update

    /// <summary>What <see cref="Apply"/> would do, changing nothing.</summary>
    public static PnpChanges Preview(Profile profile, ClassFolder pnp) => Run(profile, pnp, apply: false);

    /// <summary>Updates the session's PNP settings to <paramref name="pnp"/> (which it may take settings from).</summary>
    public static PnpChanges Apply(Profile profile, ClassFolder pnp, string version)
    {
        var record = Baseline.Of(pnp).ToString();
        var changes = Run(profile, pnp, apply: true);
        profile.Options[BaselineOption] = record;
        profile.Options[VersionOption] = version;
        return changes;
    }

    private static PnpChanges Run(Profile profile, ClassFolder pnp, bool apply)
    {
        var mine = Read(profile.Root);
        var next = Read(pnp);
        var given = BaselineOf(profile, mine);
        List<string> updated = [], added = [], retired = [], kept = [];

        // Exactly as the PNP gave it: the PNP's still, not the player's.
        bool IsPnps(Entry own) => given?[own.Key] is { } was && was.Content == own.Content;

        void Merge(ClassFolder? into, ClassFolder from, string path)
        {
            var seen = new Dictionary<string, int>();
            SettingItem? after = null;
            foreach (var item in from.Children.ToList())
            {
                var name = path + "\n" + item.Kind + "\n" + NameOf(item);
                var number = seen[name] = seen.GetValueOrDefault(name) + 1;
                var key = Hash(number == 1 ? name : name + "\n#" + number);
                if (!next.TryGetValue(key, out var fresh) || !ReferenceEquals(fresh.Item, item)) continue;
                var was = given?[key];
                if (mine.TryGetValue(key, out var own))
                {
                    after = own.Item;
                    if (IsPnps(own))
                    {
                        // On or off: the player's choice stays; the PNP's own changes with it.
                        var on = was!.Value.On == own.Item.Enabled ? item.Enabled : own.Item.Enabled;
                        if (own.Content != fresh.Content || on != own.Item.Enabled)
                        {
                            updated.Add(Label(item));
                            if (apply)
                            {
                                own.Item.CopyFrom(item);
                                own.Item.Enabled = on;
                            }
                        }
                    }
                    // Theirs, and the PNP has something else by that name. (A variable's value is their data: not worth a word.)
                    else if (own.Content != fresh.Content && item is not Variable and not ClassFolder && was?.Content != fresh.Content)
                        kept.Add(Label(item));
                    if (item is ClassFolder cls && own.Item is ClassFolder ownClass && number == 1)
                        Merge(ownClass, cls, path + "/" + cls.Name.ToLowerInvariant());
                    continue;
                }
                // Not in the session: the player deleted it (the PNP had given it), or it is new.
                if (was is not null) continue;
                if (item is ClassFolder folder) added.AddRange(folder.Descendants().Where(d => d is not ClassFolder).Select(Label));
                else added.Add(Label(item));
                if (!apply || into is null) continue;
                var copy = item.Clone();
                var at = after is null ? into.Children.Count : into.Children.ToList().IndexOf(after) + 1;
                into.Insert(at, copy);
                after = copy;
            }
        }
        Merge(profile.Root, pnp, "");

        // Retired: in the last PNP, not in this one, and never changed by the player. Classes stay (they may hold the player's).
        foreach (var own in mine.Values.Where(e => e.Item is not ClassFolder and not Variable && !next.ContainsKey(e.Key) && IsPnps(e)).ToList())
        {
            retired.Add(Label(own.Item));
            if (apply) own.Item.Parent?.Remove(own.Item);
        }
        return new PnpChanges(updated, added, retired, kept);
    }

    /// <summary>"alias travel", "trigger ^You are hungry": how the update screen names a setting.</summary>
    private static string Label(SettingItem item)
    {
        var name = item.Name is { Length: > 0 } own ? own : item switch
        {
            Trigger t => t.Pattern,
            Alarm a => a.TimeSpec,
            EventSetting e => e.EventName,
            Button b => b.Caption,
            MenuItem m => m.Caption,
            _ => "",
        };
        if (name.Length > 48) name = name[..47] + "…";
        return (item.Kind.ToString().ToLowerInvariant() + " " + name).Trim();
    }
}
