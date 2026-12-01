namespace AzMud.Mobile.Docking;

/// <summary>Layouts compiled into the app (Layouts/*.json, in the desktop's layout format).</summary>
public static class BuiltInLayouts
{
    /// <summary>The phone's starting layout (Layouts/layout.phone.json), as text; null if the app lacks it.</summary>
    public static string? Phone()
    {
        using var stream = typeof(BuiltInLayouts).Assembly.GetManifestResourceStream("layout/phone.json");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
