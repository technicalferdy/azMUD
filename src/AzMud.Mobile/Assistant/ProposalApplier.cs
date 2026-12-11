using AzMud.App.Claude;
using AzMud.App.ViewModels;
using AzMud.Core.Model;

namespace AzMud.Mobile.Assistant;

/// <summary>
/// Applies a proposal the user accepted to the session's settings (the touch app has no package editor drafts: the
/// changes are made, and the caller saves): a new setting goes into its class (classes that are missing are made); a
/// change replaces the setting, in its place, and moves it when its class changed; a deletion removes it. A setting that
/// is no longer there (changed or deleted meanwhile) is skipped and named.
/// </summary>
public static class ProposalApplier
{
    public static string Apply(Profile profile, IReadOnlyList<ProposedSetting> settings)
    {
        int added = 0, changed = 0, deleted = 0;
        var missing = new List<string>();
        foreach (var proposed in settings)
        {
            switch (proposed.Action)
            {
                case ProposalAction.Add:
                    EnsureClass(profile, proposed.ClassPath).Add(proposed.Item.Clone(newIds: true));
                    added++;
                    break;
                case ProposalAction.Update:
                {
                    if (Find(profile, proposed.TargetId) is not { Parent: { } parent } live || live.GetType() != proposed.Item.GetType())
                    {
                        missing.Add(ScriptCheck.Describe(proposed.Before ?? proposed.Item));
                        break;
                    }
                    var updated = proposed.Item.Clone(newIds: false);
                    updated.Id = live.Id;
                    // Moved only when the proposal itself moves it: its class may have been renamed or moved just before
                    // (a class change on the same card), and then the setting stays where it now is.
                    var moves = !string.Equals(proposed.ClassPath, proposed.BeforeClassPath ?? proposed.ClassPath, StringComparison.OrdinalIgnoreCase);
                    var target = moves ? EnsureClass(profile, proposed.ClassPath) : parent;
                    var index = ReferenceEquals(target, parent) ? parent.Children.ToList().IndexOf(live) : target.Children.Count;
                    parent.Remove(live);
                    target.Insert(Math.Clamp(index, 0, target.Children.Count), updated);
                    changed++;
                    break;
                }
                case ProposalAction.Delete:
                    if (Find(profile, proposed.TargetId) is { Parent: { } from } gone)
                    {
                        from.Remove(gone);
                        deleted++;
                    }
                    else missing.Add(ScriptCheck.Describe(proposed.Item));
                    break;
            }
        }
        var parts = new List<string>();
        if (added > 0) parts.Add($"{added} added");
        if (changed > 0) parts.Add($"{changed} changed");
        if (deleted > 0) parts.Add($"{deleted} deleted");
        var done = parts.Count == 0 ? "Nothing was applied." : $"Applied and saved: {string.Join(", ", parts)}.";
        return missing.Count == 0 ? done : $"{done} Not found any more (changed or deleted meanwhile): {string.Join(", ", missing)}.";
    }

    private static SettingItem? Find(Profile profile, string? id) =>
        id is null ? null : profile.Root.Descendants().FirstOrDefault(i => i.Id == id);

    /// <summary>The class at <paramref name="path"/> ("a/b"; "" the top level), made where it is missing.</summary>
    private static ClassFolder EnsureClass(Profile profile, string path)
    {
        var folder = profile.Root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            folder = folder.Children.OfType<ClassFolder>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                     ?? folder.Add(new ClassFolder { Name = name });
        }
        return folder;
    }
}
