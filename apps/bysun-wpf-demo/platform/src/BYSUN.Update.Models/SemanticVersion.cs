using System.Text.RegularExpressions;

namespace BYSUN.Update.Models;

/// <summary>A SemVer 2.0.0 version. Build metadata does not affect precedence.</summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>
{
    private static readonly Regex Pattern = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private readonly string[] core;
    private readonly string[] prerelease;
    private readonly string text;

    private SemanticVersion(string text, Match match)
    {
        this.text = text;
        core = [match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value];
        prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        BuildMetadata = match.Groups[5].Success ? match.Groups[5].Value : null;
    }

    public bool IsPrerelease => prerelease.Length > 0;
    public string? BuildMetadata { get; }

    public static SemanticVersion Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Match match = Pattern.Match(value);
        if (!match.Success)
            throw new FormatException("Invalid SemVer 2.0.0 version.");
        var version = new SemanticVersion(value, match);
        if (version.prerelease.Any(part => part.Length > 1 && part[0] == '0' && Numeric(part)))
            throw new FormatException("Numeric prerelease identifiers cannot contain leading zeros.");
        return version;
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
            return 1;

        for (int i = 0; i < core.Length; i++)
        {
            int comparison = CompareNumber(core[i], other.core[i]);
            if (comparison != 0)
                return comparison;
        }

        if (!IsPrerelease || !other.IsPrerelease)
            return other.IsPrerelease.CompareTo(IsPrerelease);

        for (int i = 0; i < Math.Min(prerelease.Length, other.prerelease.Length); i++)
        {
            string left = prerelease[i];
            string right = other.prerelease[i];
            bool leftNumeric = Numeric(left);
            bool rightNumeric = Numeric(right);
            int comparison = leftNumeric != rightNumeric
                ? rightNumeric.CompareTo(leftNumeric)
                : leftNumeric ? CompareNumber(left, right) : string.CompareOrdinal(left, right);
            if (comparison != 0)
                return comparison;
        }

        return prerelease.Length.CompareTo(other.prerelease.Length);
    }

    public override string ToString() => text;

    private static bool Numeric(string part) => part.All(char.IsAsciiDigit);

    private static int CompareNumber(string left, string right) =>
        left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);
}
