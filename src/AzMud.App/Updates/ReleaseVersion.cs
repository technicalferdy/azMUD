using System.Globalization;

namespace AzMud.App.Updates;

/// <summary>
/// A semantic version as azMUD's releases are tagged (<c>v0.2.15</c>) and as MinVer stamps builds (<c>0.2.16-alpha.0.3</c>
/// between tags): major.minor.patch, an optional fourth number for a fix release (<c>v0.3.1.1</c>, as the phone app's
/// releases are named too), an optional pre-release after <c>-</c>, build metadata after <c>+</c> ignored.
/// </summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch, string Prerelease) : IComparable<ReleaseVersion>
{
    /// <summary>The fourth number of a fix release (0.3.1.1 is 1; 0.3.1 is 0): after Patch, before the next patch.</summary>
    public int Revision { get; init; }

    /// <summary>A build between releases (MinVer's <c>-alpha.0.N</c>): a development build, never updated by itself.</summary>
    public bool IsPrerelease => Prerelease.Length > 0;

    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        var dash = s.IndexOf('-');
        var pre = dash >= 0 ? s[(dash + 1)..] : "";
        var parts = (dash >= 0 ? s[..dash] : s).Split('.');
        if (parts.Length is not (3 or 4) || (dash >= 0 && pre.Length == 0)) return false;
        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
        version = new ReleaseVersion(numbers[0], numbers[1], numbers[2], pre) { Revision = numbers[3] };
        return true;
    }

    public static ReleaseVersion? Parse(string? text) => TryParse(text, out var v) ? v : null;

    /// <summary>Semantic-version order: numbers first; a pre-release comes before its release.</summary>
    public int CompareTo(ReleaseVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c == 0) c = Revision.CompareTo(other.Revision);
        if (c != 0) return c;
        if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;
        var a = Prerelease.Split('.');
        var b = other.Prerelease.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var an = int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var ai);
            var bn = int.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var bi);
            c = an && bn ? ai.CompareTo(bi) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;

    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;

    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;

    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (Revision > 0 ? "." + Revision.ToString(CultureInfo.InvariantCulture) : "")
        + (IsPrerelease ? "-" + Prerelease : "");
}
