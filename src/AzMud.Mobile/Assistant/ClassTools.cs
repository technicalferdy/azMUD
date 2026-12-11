using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AzMud.App.Claude;
using AzMud.Core.Model;

namespace AzMud.Mobile.Assistant;

/// <summary>A class as the assistant sees it: its path, whether it is on, and what is in it.</summary>
public sealed record ClassInfo(string Path, bool Enabled, int Settings, int SubClasses, bool IsPackage);

public enum ClassChangeKind { Add, Rename, Move, Enable, Disable, Delete }

/// <summary>One class change Claude proposed (checked): <see cref="Path"/> is the class as it is now (for Add: the new one).</summary>
public sealed record ClassChange(ClassChangeKind Kind, string Path, string? NewName, string? To, string Explanation, int Contents)
{
    /// <summary>For the card: what the change does.</summary>
    public string Describe() => Kind switch
    {
        ClassChangeKind.Add => $"Add the class {Path}",
        ClassChangeKind.Rename => $"Rename the class {Path} to {NewName}",
        ClassChangeKind.Move => $"Move the class {Path} {(string.IsNullOrEmpty(To) ? "to the top level" : "into " + To)}",
        ClassChangeKind.Enable => $"Turn on the class {Path}",
        ClassChangeKind.Disable => $"Turn off the class {Path}",
        _ => Contents > 0 ? $"Delete the class {Path} and the {Contents} settings in it" : $"Delete the class {Path} (empty)",
    };
}

/// <summary>
/// The touch app's own assistant tools for classes, beside azMUD's shared ones: <c>get_classes</c> (each class, on or off,
/// and what it holds) and <c>propose_class_changes</c> (add, rename, move, turn on or off, delete), which goes on the same
/// card as <c>propose_settings</c> and is applied with it. Answered here, off the UI thread, from a list taken when the
/// turn started.
/// </summary>
public sealed class ClassTools(IReadOnlyList<ClassInfo> classes)
{
    public const string GetClasses = "get_classes";
    public const string ProposeClassChanges = "propose_class_changes";

    public static bool Handles(string tool) => tool is GetClasses or ProposeClassChanges;

    /// <summary>The last valid class proposal of the turn (null until one).</summary>
    public IReadOnlyList<ClassChange>? Proposal { get; private set; }

    public static JsonArray Definitions() =>
    [
        new JsonObject
        {
            ["name"] = GetClasses,
            ["description"] = "Every class (folder) of the session: its path, whether it is on (a class that is off stops all its " +
                              "settings from running), how many settings and sub-classes it holds, and whether it is a package.",
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["under"] = new JsonObject { ["type"] = "string", ["description"] = "only this class path and its sub-classes" } },
            },
        },
        new JsonObject
        {
            ["name"] = ProposeClassChanges,
            ["description"] = "Propose changes to classes (folders), for the user to review and apply: add a class, rename one, move " +
                              "one into another (or to the top level), turn one on or off, or delete one. All the changes in one call. " +
                              "They are shown on the same card as propose_settings and applied before its settings, so a setting " +
                              "may go into a class added or renamed here (use the new path). To put settings into a class, use " +
                              "propose_settings with \"class\". Deleting a class that holds settings needs with_contents true.",
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["summary"] = new JsonObject { ["type"] = "string", ["description"] = "one line for the user" },
                    ["changes"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("add", "rename", "move", "enable", "disable", "delete") },
                                ["class"] = new JsonObject { ["type"] = "string", ["description"] = "the class path (Combat/Healing); for add, the new class" },
                                ["new_name"] = new JsonObject { ["type"] = "string", ["description"] = "rename: the new name (one name, no /)" },
                                ["to"] = new JsonObject { ["type"] = "string", ["description"] = "move: the class to move it into (\"\" for the top level)" },
                                ["with_contents"] = new JsonObject { ["type"] = "boolean", ["description"] = "delete: also delete the settings and sub-classes in it" },
                                ["explanation"] = new JsonObject { ["type"] = "string", ["description"] = "one sentence for the user: why" },
                            },
                            ["required"] = new JsonArray("action", "class", "explanation"),
                        },
                    },
                },
                ["required"] = new JsonArray("changes"),
            },
        },
    ];

    /// <summary>Answers one of the tools: the text for Claude, and whether it is an error.</summary>
    public (string Text, bool IsError) Call(string tool, JsonNode? input) => tool switch
    {
        GetClasses => (List(Text(input?["under"])), false),
        _ => Propose(input),
    };

    private string List(string? under)
    {
        var shown = classes.Where(c => under is null || IsIn(c.Path, under.Trim('/'))).ToList();
        if (shown.Count == 0) return under is null ? "There are no classes: every setting is at the top level." : $"No class at or under {under}.";
        var sb = new StringBuilder();
        foreach (var c in shown)
            sb.AppendLine($"{c.Path}: {(c.Enabled ? "on" : "OFF")}, {c.Settings} settings{(c.SubClasses > 0 ? $", {c.SubClasses} sub-classes" : "")}{(c.IsPackage ? ", package" : "")}");
        return sb.ToString();
    }

    private (string, bool) Propose(JsonNode? input)
    {
        if (input?["changes"] is not JsonArray array || array.Count == 0) return ("\"changes\" must be a non-empty array.", true);
        var errors = new List<string>();
        var changes = new List<ClassChange>();
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o)
            {
                errors.Add($"changes[{i}]: must be an object.");
                continue;
            }
            var label = $"changes[{i}]";
            var path = Clean(Text(o["class"]));
            var explanation = (Text(o["explanation"]) ?? "").Trim();
            if (explanation.Length == 0) errors.Add($"{label}: \"explanation\" is required.");
            if (path.Length == 0)
            {
                errors.Add($"{label}: \"class\" is required.");
                continue;
            }
            if (!touched.Add(path)) errors.Add($"{label}: {path} is changed twice: one change per class.");
            var existing = Find(path);
            var action = (Text(o["action"]) ?? "").Trim().ToLowerInvariant();
            switch (action)
            {
                case "add" or "create":
                    if (existing is not null) errors.Add($"{label}: the class {existing.Path} already exists.");
                    else changes.Add(new(ClassChangeKind.Add, path, null, null, explanation, 0));
                    break;
                case "rename":
                {
                    var name = (Text(o["new_name"]) ?? "").Trim();
                    if (existing is null) errors.Add($"{label}: there is no class {path} (get_classes lists them).");
                    else if (name.Length == 0 || name.Contains('/')) errors.Add($"{label}: \"new_name\" must be one name, without /.");
                    else if (Find(Join(Parent(existing.Path), name)) is { } clash && !ReferenceEquals(clash, existing))
                        errors.Add($"{label}: there is already a class {clash.Path}.");
                    else changes.Add(new(ClassChangeKind.Rename, existing.Path, name, null, explanation, 0));
                    break;
                }
                case "move":
                {
                    var to = Clean(Text(o["to"]));
                    if (existing is null) errors.Add($"{label}: there is no class {path} (get_classes lists them).");
                    else if (IsIn(to, existing.Path)) errors.Add($"{label}: a class cannot go into itself or one of its own sub-classes.");
                    else if (Find(Join(to, Leaf(existing.Path))) is { } clash) errors.Add($"{label}: there is already a class {clash.Path}.");
                    else changes.Add(new(ClassChangeKind.Move, existing.Path, null, to, explanation, 0));
                    break;
                }
                case "enable" or "on":
                case "disable" or "off":
                {
                    var on = action is "enable" or "on";
                    if (existing is null) errors.Add($"{label}: there is no class {path} (get_classes lists them).");
                    else if (existing.Enabled == on) errors.Add($"{label}: {existing.Path} is already {(on ? "on" : "off")}.");
                    else changes.Add(new(on ? ClassChangeKind.Enable : ClassChangeKind.Disable, existing.Path, null, null, explanation, 0));
                    break;
                }
                case "delete" or "remove":
                {
                    if (existing is null)
                    {
                        errors.Add($"{label}: there is no class {path} (get_classes lists them).");
                        break;
                    }
                    var contents = classes.Where(c => IsIn(c.Path, existing.Path)).Sum(c => c.Settings) +
                                   classes.Count(c => IsIn(c.Path, existing.Path) && !ReferenceEquals(c, existing));
                    var withContents = o["with_contents"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;
                    if (contents > 0 && !withContents)
                        errors.Add($"{label}: {existing.Path} holds {contents} settings and classes: set with_contents true to delete them too, or move them out first.");
                    else changes.Add(new(ClassChangeKind.Delete, existing.Path, null, null, explanation, contents));
                    break;
                }
                default:
                    errors.Add($"{label}: \"action\" must be add, rename, move, enable, disable or delete.");
                    break;
            }
        }
        if (errors.Count > 0) return ("Not proposed; fix these and call it again:\n" + string.Join("\n", errors), true);
        Proposal = changes;
        return ($"Proposed {changes.Count} class change{(changes.Count == 1 ? "" : "s")}: the user will see them on the card and decide.", false);
    }

    private ClassInfo? Find(string path) => classes.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static string Clean(string? path) =>
        string.Join('/', (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string Parent(string path) => path.LastIndexOf('/') is var i and >= 0 ? path[..i] : "";

    private static string Leaf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;

    private static bool IsIn(string path, string classPath) =>
        string.Equals(path, classPath, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(classPath + "/", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ taking the list, applying the changes (UI thread)

    /// <summary>The session's classes as they are now.</summary>
    public static List<ClassInfo> Take(Profile profile) =>
        profile.All<ClassFolder>().Where(c => c.FullPath.Length > 0).Select(c => new ClassInfo(
            c.FullPath, c.Enabled,
            c.Children.Count(i => i is not ClassFolder),
            c.Children.Count(i => i is ClassFolder),
            c.Parent is { IsRoot: true } && ClaudeContextSnapshot.IsPackage(c))).ToList();

    /// <summary>Makes the changes in <paramref name="profile"/>, in order; returns what was done (and what was not found).</summary>
    public static string Apply(Profile profile, IReadOnlyList<ClassChange> changes)
    {
        var done = new List<string>();
        var missing = new List<string>();
        foreach (var change in changes)
        {
            if (change.Kind == ClassChangeKind.Add)
            {
                Ensure(profile, change.Path);
                done.Add($"added {change.Path}");
                continue;
            }
            if (Locate(profile, change.Path) is not { Parent: { } parent } folder)
            {
                missing.Add(change.Path);
                continue;
            }
            switch (change.Kind)
            {
                case ClassChangeKind.Rename:
                    folder.Name = change.NewName!;
                    done.Add($"renamed {change.Path} to {change.NewName}");
                    break;
                case ClassChangeKind.Move:
                    parent.Remove(folder);
                    Ensure(profile, change.To ?? "").Add(folder);
                    done.Add($"moved {change.Path}");
                    break;
                case ClassChangeKind.Enable:
                case ClassChangeKind.Disable:
                    folder.Enabled = change.Kind == ClassChangeKind.Enable;
                    done.Add($"turned {(folder.Enabled ? "on" : "off")} {change.Path}");
                    break;
                case ClassChangeKind.Delete:
                    parent.Remove(folder);
                    done.Add($"deleted {change.Path}");
                    break;
            }
        }
        var text = done.Count == 0 ? "" : "Classes: " + string.Join(", ", done) + ".";
        return missing.Count == 0 ? text : $"{text} Not found any more: {string.Join(", ", missing)}.".Trim();
    }

    private static ClassFolder? Locate(Profile profile, string path)
    {
        var folder = profile.Root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            folder = folder.Children.OfType<ClassFolder>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (folder is null) return null;
        }
        return folder;
    }

    private static ClassFolder Ensure(Profile profile, string path)
    {
        var folder = profile.Root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            folder = folder.Children.OfType<ClassFolder>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                     ?? folder.Add(new ClassFolder { Name = name });
        return folder;
    }
}
