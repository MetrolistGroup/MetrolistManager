using System.Globalization;

namespace MetrolistManager.Core;

/// <summary>
/// Metrolist versions: MAJOR.MINOR.PATCH with an optional -aN alpha suffix and optional +build metadata. Nightlies
/// carry their commit as build metadata, such as 14.1.0+abc1234, which, as in SemVer, does not affect precedence.
/// </summary>
public static class AppVersion
{
    public static void Validate(string value) => ParseFor(value);

    public static bool IsStable(string value) => ParseFor(value).Stable;

    public static int Compare(string left, string right)
    {
        var l = ParseFor(left);
        var r = ParseFor(right);
        for (var index = 0; index < l.Components.Length; index++)
        {
            var comparison = l.Components[index].CompareTo(r.Components[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        if (l.Stable != r.Stable)
        {
            return l.Stable ? 1 : -1;
        }
        return l.Stable ? 0 : l.Alpha.CompareTo(r.Alpha);
    }

    private static Parsed ParseFor(string value)
    {
        try
        {
            return Parse(value);
        }
        catch (FormatException error)
        {
            throw new ManagerException($"Invalid version \"{value}\": {error.Message}", error);
        }
    }

    private static Parsed Parse(string value)
    {
        var plus = value.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            var metadata = value[(plus + 1)..].Split('.');
            if (metadata.Any(identifier => identifier.Length == 0 || !identifier.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
            {
                throw new FormatException("build metadata must be dot-separated [0-9A-Za-z-] identifiers");
            }
            value = value[..plus];
        }
        var core = value;
        ulong alpha = 0;
        var stable = true;
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            core = value[..dash];
            var suffix = value[(dash + 1)..];
            if (suffix.Length < 2 || suffix[0] != 'a')
            {
                throw new FormatException("prerelease must use -aN");
            }
            var number = suffix[1..];
            if (number.Length > 1 && number[0] == '0')
            {
                throw new FormatException("prerelease number is not canonical");
            }
            if (!ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out alpha))
            {
                throw new FormatException("prerelease number is not a non-negative integer");
            }
            stable = false;
        }
        var parts = core.Split('.');
        if (parts.Length != 3)
        {
            throw new FormatException("expected MAJOR.MINOR.PATCH");
        }
        var components = new ulong[3];
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0 || (part.Length > 1 && part[0] == '0'))
            {
                throw new FormatException("version component is not canonical");
            }
            if (!ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out components[index]))
            {
                throw new FormatException("version component is not a non-negative integer");
            }
        }
        return new Parsed(components, alpha, stable);
    }

    private sealed record Parsed(ulong[] Components, ulong Alpha, bool Stable);
}
