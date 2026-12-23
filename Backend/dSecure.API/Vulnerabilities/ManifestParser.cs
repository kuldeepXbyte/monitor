using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using dSecure.Domain;

namespace dSecure.API.Vulnerabilities;

/// <summary>Reads exact package versions from the common lock and manifest files.</summary>
public static partial class ManifestParser
{
    public const int MaxPackages = 2000;
    public const string Supported = "package-lock.json, packages.lock.json, a .csproj file, requirements.txt or composer.lock";

    /// <summary>Null when the file type is unknown or the content is not what the name says.</summary>
    public static List<PackageRef>? Parse(string fileName, string content)
    {
        var name = fileName.ToLowerInvariant();
        try
        {
            IEnumerable<PackageRef>? packages = name switch
            {
                "package-lock.json" => Npm(content),
                "packages.lock.json" => NuGetLock(content),
                "composer.lock" => Composer(content),
                _ when name.EndsWith(".csproj", StringComparison.Ordinal) => CsProj(content),
                _ when name.StartsWith("requirements", StringComparison.Ordinal) && name.EndsWith(".txt", StringComparison.Ordinal) => Requirements(content),
                _ => null,
            };
            return packages?.Where(p => p.Name.Length is > 0 and <= 200 && p.Version.Length is > 0 and <= 80).Distinct().Take(MaxPackages).ToList();
        }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static List<PackageRef> Npm(string content)
    {
        using var doc = JsonDocument.Parse(content);
        var result = new List<PackageRef>();
        foreach (var p in doc.RootElement.GetProperty("packages").EnumerateObject())
        {
            var at = p.Name.LastIndexOf("node_modules/", StringComparison.Ordinal);
            if (at >= 0 && p.Value.TryGetProperty("version", out var v)) result.Add(new("npm", p.Name[(at + 13)..], v.GetString() ?? ""));
        }
        return result;
    }

    private static List<PackageRef> NuGetLock(string content)
    {
        using var doc = JsonDocument.Parse(content);
        var result = new List<PackageRef>();
        foreach (var framework in doc.RootElement.GetProperty("dependencies").EnumerateObject())
            foreach (var p in framework.Value.EnumerateObject())
                if (p.Value.TryGetProperty("resolved", out var v)) result.Add(new("NuGet", p.Name, v.GetString() ?? ""));
        return result;
    }

    private static List<PackageRef> Composer(string content)
    {
        using var doc = JsonDocument.Parse(content);
        var result = new List<PackageRef>();
        foreach (var section in new[] { "packages", "packages-dev" })
            if (doc.RootElement.TryGetProperty(section, out var list))
                foreach (var p in list.EnumerateArray())
                    result.Add(new("Packagist", p.GetProperty("name").GetString() ?? "", (p.GetProperty("version").GetString() ?? "").TrimStart('v')));
        return result;
    }

    private static IEnumerable<PackageRef> CsProj(string content) =>
        XDocument.Parse(content).Descendants().Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => new PackageRef("NuGet", (string?)e.Attribute("Include") ?? "", ((string?)e.Attribute("Version") ?? "").Trim('[', ']')))
            .Where(p => p.Version.Length > 0 && !p.Version.Contains('*') && !p.Version.Contains(',') && !p.Version.Contains('$'));

    [GeneratedRegex(@"^\s*([A-Za-z0-9._-]+)(\[[^\]]*\])?\s*==\s*([A-Za-z0-9._+!-]+)", RegexOptions.Multiline)]
    private static partial Regex PinnedRequirement();

    private static IEnumerable<PackageRef> Requirements(string content) =>
        PinnedRequirement().Matches(content).Select(m => new PackageRef("PyPI", m.Groups[1].Value, m.Groups[3].Value));
}
