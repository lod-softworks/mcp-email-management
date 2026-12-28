using System.Reflection;

namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Formats the running application's version metadata for UI display.
/// </summary>
public static class ApplicationVersion
{
    private const int ShortCommitShaLength = 7;

    public static string Current { get; } = FromAssembly(typeof(ApplicationVersion).Assembly);

    public static string FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        string? informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        return Format(informationalVersion, assembly.GetName().Version);
    }

    public static string Format(string? informationalVersion, Version? assemblyVersion = null)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            string trimmed = informationalVersion.Trim();
            int metadataSeparatorIndex = trimmed.IndexOf('+');
            string rawVersion = metadataSeparatorIndex >= 0 ? trimmed[..metadataSeparatorIndex] : trimmed;
            string? metadata = metadataSeparatorIndex >= 0 ? trimmed[(metadataSeparatorIndex + 1)..] : null;
            string normalizedVersion = rawVersion.Trim().TrimStart('v', 'V');

            if (!string.IsNullOrEmpty(normalizedVersion))
            {
                string? shortCommitSha = ExtractShortCommitSha(metadata);
                return shortCommitSha is not null
                    ? $"v{normalizedVersion} ({shortCommitSha})"
                    : $"v{normalizedVersion}";
            }
        }

        if (assemblyVersion is not null)
        {
            int fieldCount = assemblyVersion.Revision > 0
                ? 4
                : assemblyVersion.Build >= 0
                    ? 3
                    : 2;

            return $"v{assemblyVersion.ToString(fieldCount)}";
        }

        return string.Empty;
    }

    private static string? ExtractShortCommitSha(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
        {
            return null;
        }

        string[] segments = metadata.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (int index = segments.Length - 1; index >= 0; index--)
        {
            string segment = segments[index];
            if (segment.Length >= ShortCommitShaLength && IsAsciiHexString(segment))
            {
                return segment[..ShortCommitShaLength].ToLowerInvariant();
            }
        }

        return null;
    }

    private static bool IsAsciiHexString(string value)
    {
        foreach (char character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
