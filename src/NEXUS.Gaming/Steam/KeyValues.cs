using System.Text;

namespace NEXUS.Gaming.Steam;

/// <summary>
/// Minimal reader for Valve's KeyValues text format, which is what Steam uses for its manifest
/// and library files. Supports quoted and unquoted tokens, nested blocks, escapes and line
/// comments. Unknown constructs are skipped rather than throwing, because manifest contents
/// vary between Steam client versions.
/// </summary>
public static class KeyValues
{
    public static Dictionary<string, object> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = Tokenize(text);
        var index = 0;
        return ParseBlock(tokens, ref index, expectClosingBrace: false);
    }

    public static string? GetString(this Dictionary<string, object> values, string key) =>
        values.TryGetValue(key, out var value) ? value as string : null;

    public static Dictionary<string, object>? GetBlock(this Dictionary<string, object> values, string key) =>
        values.TryGetValue(key, out var value) ? value as Dictionary<string, object> : null;

    private static Dictionary<string, object> ParseBlock(List<string> tokens, ref int index, bool expectClosingBrace)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        while (index < tokens.Count)
        {
            var token = tokens[index];

            if (token == "}")
            {
                index++;
                if (!expectClosingBrace)
                {
                    break;
                }

                return result;
            }

            index++;
            if (index >= tokens.Count)
            {
                break;
            }

            var next = tokens[index];
            if (next == "{")
            {
                index++;
                result[token] = ParseBlock(tokens, ref index, expectClosingBrace: true);
            }
            else if (next == "}")
            {
                result[token] = string.Empty;
            }
            else
            {
                result[token] = next;
                index++;
            }
        }

        return result;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var inComment = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inComment)
            {
                if (c == '\n')
                {
                    inComment = false;
                }

                continue;
            }

            if (!inQuotes && c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                inComment = true;
                i++;
                continue;
            }

            if (c == '"')
            {
                if (inQuotes)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    var escaped = text[i + 1];
                    if (escaped is '\\' or '"')
                    {
                        current.Append(escaped);
                        i++;
                        continue;
                    }

                    if (escaped == 'n')
                    {
                        current.Append('\n');
                        i++;
                        continue;
                    }
                }

                current.Append(c);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            if (c is '{' or '}')
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                tokens.Add(c.ToString());
                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
