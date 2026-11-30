using System.Text;
using SkiaSharp;

namespace IconRender;

/// <summary>
/// Renders every app icon at every size it is used at and writes:
/// <list type="bullet">
/// <item><c>src/AzMud.App/Assets/AppIcons/&lt;id&gt;.ico</c> (16-256 px, the window and taskbar icon on Windows) and
/// <c>&lt;id&gt;.png</c> (512 px: the Dock icon on macOS, the window icon on Linux, the picker's preview) for each icon;</item>
/// <item>for the default icon (<see cref="DefaultId"/>), the packaging icons: <c>build/icon/azMUD.ico</c> (embedded in
/// azMUD.exe), <c>build/icon/azMUD.iconset/</c> (iconutil turns it into azMUD.icns) and <c>build/icon/png/azMUD-&lt;n&gt;.png</c>
/// (the Linux hicolor sizes and the 1024 px master).</item>
/// </list>
/// <c>--preview &lt;dir&gt;</c> also writes <c>&lt;id&gt;-&lt;n&gt;.png</c> for every icon and size into that folder.
/// The iOS app's icon (<c>src/AzMud.iOS/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png</c>: Classic Refined's Z,
/// full bleed and opaque) is written too; <c>--ios</c> writes only that.
/// </summary>
internal static class Program
{
    /// <summary>The installed icon, and the one used until someone picks another. Must match AppIcons.DefaultId in the app.</summary>
    private const string DefaultId = "soft";

    private static readonly int[] Sizes = [16, 24, 32, 48, 64, 128, 256, 512, 1024];
    private static readonly int[] IcoSizes = [16, 24, 32, 48, 64, 128, 256];

    private static int Main(string[] args)
    {
        string? preview = null;
        var iosOnly = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--preview" && i + 1 < args.Length) preview = args[++i];
            else if (args[i] == "--ios") iosOnly = true;
        }

        WriteIosIcon();
        if (iosOnly) return 0;

        var assets = Path.Combine(Paths.RepoRoot, "src", "AzMud.App", "Assets", "AppIcons");
        Directory.CreateDirectory(assets);
        if (preview is not null) Directory.CreateDirectory(preview);

        foreach (var design in Designs.All)
        {
            var pngs = Sizes.ToDictionary(s => s, s => Render(design, s));
            File.WriteAllBytes(Path.Combine(assets, design.Id + ".ico"), Ico(IcoSizes.Select(s => (s, pngs[s]))));
            File.WriteAllBytes(Path.Combine(assets, design.Id + ".png"), pngs[512]);
            if (preview is not null)
                foreach (var (size, png) in pngs)
                    File.WriteAllBytes(Path.Combine(preview, $"{design.Id}-{size}.png"), png);

            if (design.Id == DefaultId) WritePackaging(design, pngs);
            Console.WriteLine($"{design.Id}: {design.Name}");
        }
        Console.WriteLine($"wrote {assets}");
        return 0;
    }

    /// <summary>The iOS app icon: one opaque 1024 px PNG in the app's asset catalog (iOS makes the other sizes).</summary>
    private static void WriteIosIcon()
    {
        var folder = Path.Combine(Paths.RepoRoot, "src", "AzMud.iOS", "Assets.xcassets", "AppIcon.appiconset");
        Directory.CreateDirectory(folder);
        using var surface = SKSurface.Create(new SKImageInfo(1024, 1024, SKColorType.Rgb888x, SKAlphaType.Opaque));
        Designs.ClassicIos(surface.Canvas);
        surface.Canvas.Flush();
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(folder, "AppIcon-1024.png"), data.ToArray());
        Console.WriteLine($"wrote {Path.Combine(folder, "AppIcon-1024.png")}");
    }

    private static void WritePackaging(IconDesign design, Dictionary<int, byte[]> pngs)
    {
        File.WriteAllBytes(Path.Combine(Paths.IconDir, "azMUD.ico"), Ico(IcoSizes.Select(s => (s, pngs[s]))));
        var png = Path.Combine(Paths.IconDir, "png");
        Directory.CreateDirectory(png);
        foreach (var s in Sizes) File.WriteAllBytes(Path.Combine(png, $"azMUD-{s}.png"), pngs[s]);

        // The iconset's @2x entries are a point size drawn at twice the pixels: which drawing to use follows the point size,
        // so a 32 pt icon on a Retina screen (64 px) gets the small drawing too.
        var iconset = Path.Combine(Paths.IconDir, "azMUD.iconset");
        Directory.CreateDirectory(iconset);
        foreach (var points in new[] { 16, 32, 128, 256, 512 })
        {
            File.WriteAllBytes(Path.Combine(iconset, $"icon_{points}x{points}.png"), Render(design, points, points));
            File.WriteAllBytes(Path.Combine(iconset, $"icon_{points}x{points}@2x.png"), Render(design, points * 2, points));
        }
    }

    /// <summary>The icon at <paramref name="px"/> pixels, using the drawing for <paramref name="points"/> (default: px).</summary>
    private static byte[] Render(IconDesign design, int px, int? points = null)
    {
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(px / 1024f);
        design.For(points ?? px)(canvas);
        canvas.Flush();
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>An ICO with PNG-compressed entries (Windows Vista and later).</summary>
    private static byte[] Ico(IEnumerable<(int Size, byte[] Png)> images)
    {
        var list = images.ToList();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)list.Count);
        var offset = 6 + 16 * list.Count;
        foreach (var (size, png) in list)
        {
            var dim = (byte)(size >= 256 ? 0 : size);
            w.Write(dim);
            w.Write(dim);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in list) w.Write(png);
        return ms.ToArray();
    }
}

internal static class Paths
{
    /// <summary>build/icon, found from this source file's folder upwards (dotnet run's working folder may be anywhere).</summary>
    public static string IconDir { get; } = Find();

    public static string RepoRoot => Path.GetFullPath(Path.Combine(IconDir, "..", ".."));

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "build", "icon", "fonts");
            if (Directory.Exists(candidate)) return Path.GetDirectoryName(candidate)!;
        }
        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "build", "icon", "fonts");
            if (Directory.Exists(candidate)) return Path.GetDirectoryName(candidate)!;
        }
        throw new DirectoryNotFoundException("build/icon/fonts not found above the program or the working folder");
    }
}
