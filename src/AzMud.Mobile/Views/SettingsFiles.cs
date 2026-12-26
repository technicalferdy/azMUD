using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using AzMud.App.Session;
using AzMud.Core.Model;
using AzMud.Import;
using AzMud.Import.Cmud;
using AzMud.Import.Package;
using AzMud.Import.Xml;
using AzMud.Mobile.Sessions;

namespace AzMud.Mobile.Views;

/// <summary>
/// Settings in and out of a session through the system's file picker (Files, iCloud Drive…), as the desktop app's
/// File › Import Settings and File › Export Settings: import reads everything AzMud.Import reads (cMUD XML, .pkg
/// packages, text scripts, zMUD settings, azMUD .json) and adds it to the session; export writes cMUD XML or a .pkg.
/// </summary>
internal static class SettingsFiles
{
    private static readonly FilePickerFileType Importable = new("cMUD, zMUD and azMUD settings")
    {
        Patterns = ["*.xml", "*.pkg", "*.txt", "*.json", "*.mud", "*.ini"],
        AppleUniformTypeIdentifiers = ["public.xml", "public.plain-text", "public.json", "public.data"],
        MimeTypes = ["application/xml", "text/xml", "text/plain", "application/json", "application/octet-stream"],
    };

    /// <summary>Picks a file and adds its settings to the session. Returns a summary, or null when nothing was picked.</summary>
    public static async Task<string?> ImportAsync(TopLevel top, IMudSession session, Func<bool> save)
    {
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Settings",
            AllowMultiple = false,
            FileTypeFilter = [Importable, FilePickerFileTypes.All],
        });
        if (files.Count == 0) return null;
        var file = files[0];

        // The picked file may live in another app's storage: copy it to a temporary folder (a .pkg is read by SQLite,
        // which needs a real file), under its own name so the format can be told from the extension too.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "azMUD-import-" + Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(folder, MobileProfileStore.SafeName(file.Name));
        SettingsImportResult result;
        try
        {
            await using (var source = await file.OpenReadAsync())
            await using (var target = File.Create(path))
                await source.CopyToAsync(target);
            result = await Task.Run(() => SettingsImporter.Import(path));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"Import failed: {ex.Message}";
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Back on the UI thread, which owns the session's settings.
        var count = Merge(result, session.Profile);
        session.NotifySettingsChanged();
        var saved = save();
        var warnings = result.WarningsAtLeast(ImportWarningSeverity.Warning).Count();
        return $"Imported {count} setting{(count == 1 ? "" : "s")} from {file.Name}"
               + (warnings > 0 ? $" ({warnings} warning{(warnings == 1 ? "" : "s")})" : "")
               + (saved ? "." : "; the session could not be saved.");
    }

    /// <summary>Exports the session's settings as cMUD XML (<paramref name="package"/> false) or a cMUD .pkg.</summary>
    public static async Task<string?> ExportAsync(TopLevel top, IMudSession session, bool package)
    {
        var profile = session.Profile;
        var extension = package ? "pkg" : "xml";
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Settings",
            SuggestedFileName = $"{MobileProfileStore.SafeName(profile.Name)}.{extension}",
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                package
                    ? new FilePickerFileType("cMUD package") { Patterns = ["*.pkg"], AppleUniformTypeIdentifiers = ["public.data"] }
                    : new FilePickerFileType("cMUD XML") { Patterns = ["*.xml"], AppleUniformTypeIdentifiers = ["public.xml"], MimeTypes = ["application/xml"] },
            ],
        });
        if (file is null) return null;
        try
        {
            byte[] bytes;
            if (package)
            {
                // The package writer makes an SQLite file: write it to a temporary file, then copy it to the picked place.
                var temp = Path.Combine(Path.GetTempPath(), "azMUD-export-" + Guid.NewGuid().ToString("N") + ".pkg");
                try
                {
                    CmudPackageWriter.Write(profile, temp);
                    bytes = await File.ReadAllBytesAsync(temp);
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
            }
            else bytes = Encoding.UTF8.GetBytes(CmudXmlWriter.Write(profile));
            await using var stream = await file.OpenWriteAsync();
            // Android's picked files cannot be resized (writing over them from the start is enough there).
            if (stream.CanSeek) try { stream.SetLength(0); } catch (NotSupportedException) { }
            await stream.WriteAsync(bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"Export failed: {ex.Message}";
        }
        var count = profile.Root.Descendants().Count(s => s is not ClassFolder);
        return $"Exported {count} setting{(count == 1 ? "" : "s")} to {file.Name}.";
    }

    /// <summary>
    /// Adds the imported settings (and their cMUD data) to <paramref name="target"/>, as the desktop app's import does;
    /// connection details fill in blanks only. Returns the number of settings added.
    /// </summary>
    internal static int Merge(SettingsImportResult result, Profile target)
    {
        var source = result.Profile;
        var added = source.Root.Descendants().Count(s => s is not ClassFolder);
        foreach (var item in source.Root.Children.ToList()) target.Root.Add(item);

        if (string.IsNullOrEmpty(target.Host) && !string.IsNullOrEmpty(source.Host))
        {
            target.Host = source.Host;
            target.Port = source.Port;
        }
        target.Character ??= source.Character;
        if (target.ColorCodes.IsDefault) target.ColorCodes = source.ColorCodes;
        foreach (var (key, value) in source.Options) target.Options.TryAdd(key, value);

        if (target.Root.ObjectType == ClassObjectType.Class && source.Root.ObjectType != ClassObjectType.Class)
        {
            target.Root.ObjectType = source.Root.ObjectType;
            target.Root.Guid ??= source.Root.Guid;
            if (target.Root.OnEnableScript.Length == 0) target.Root.OnEnableScript = source.Root.OnEnableScript;
        }

        var data = result.Data;
        if (target.TryGetCmudData() is not { } existing)
        {
            if (data.Items.Remove(source.Root.Id, out var rootExtras)) data.Items[target.Root.Id] = rootExtras;
            target.SetCmudData(data);
            return added;
        }
        foreach (var (id, extras) in data.Items)
            existing.Items.TryAdd(id == source.Root.Id ? target.Root.Id : id, extras);
        existing.Package ??= data.Package;
        if (existing.Config.Count == 0) existing.Config.AddRange(data.Config);
        if (existing.Views.Count == 0) existing.Views.AddRange(data.Views);
        existing.Unsupported.AddRange(data.Unsupported);
        return added;
    }
}
