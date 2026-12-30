using System.Text;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tracking;

/// <summary>
/// Imports ACT.UltraScouter's TTSDictionary.*.txt format (comments with '#',
/// tab/space delimited fields, optional double quotes, key-only = mute rule).
/// </summary>
public static class UltraScouterDictionaryImporter
{
    public const int MaxDictionaryFileBytes = 2 * 1024 * 1024;
    public const int MaxImportedRules = 5000;

    public static IReadOnlyList<DictionaryRule> ImportFromFile(string filePath)
    {
        SafeFileHelper.EnsureNotUncPath(filePath);

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Dictionary file was not found.", fullPath);
        }

        var bytes = SafeFileHelper.ReadBytesBounded(fullPath, MaxDictionaryFileBytes);
        var content = Encoding.UTF8.GetString(bytes);
        return ParseContent(content);
    }

    public static IReadOnlyList<DictionaryRule> ParseContent(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return [];
        }

        var rules = new List<DictionaryRule>();
        using var reader = new StringReader(content);
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var fields = ParseFields(trimmed);
            if (fields.Count == 0)
            {
                continue;
            }

            var key = TextSanitizer.SanitizeText(fields[0]).Trim();
            if (key.Length == 0)
            {
                continue;
            }

            var value = fields.Count > 1 ? TextSanitizer.SanitizeText(fields[1]).Trim() : string.Empty;

            if (rules.Count >= MaxImportedRules)
            {
                throw new InvalidDataException($"Dictionary exceeds maximum allowed rule count of {MaxImportedRules}.");
            }

            rules.Add(new DictionaryRule
            {
                Enabled = true,
                MatchKind = DictionaryMatchKind.ExactName,
                Pattern = key,
                Replacement = value,
                Mute = value.Length == 0,
            });
        }

        return rules;
    }

    private static List<string> ParseFields(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var i = 0;

        while (i < line.Length)
        {
            var ch = line[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i += 2;
                        continue;
                    }

                    inQuotes = false;
                    i++;
                    continue;
                }

                current.Append(ch);
                i++;
                continue;
            }

            if (ch == '"')
            {
                inQuotes = true;
                i++;
                continue;
            }

            if (ch is '\t' or ' ')
            {
                if (current.Length > 0)
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }

                i++;
                continue;
            }

            current.Append(ch);
            i++;
        }

        if (current.Length > 0)
        {
            fields.Add(current.ToString());
        }

        return fields;
    }
}
