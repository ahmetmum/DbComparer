using System.Text.RegularExpressions;

namespace DbComparer.Core.Deploy;

/// <summary>Oracle sürücüsü ifadeleri tek tek ister; SQL*Plus biçimindeki metni ("/" satırları ve ";") ifadelere böler.</summary>
public static partial class OracleScript
{
    public static List<string> Split(string sql)
    {
        var r = new List<string>();
        foreach (var part in Slash().Split(sql.ReplaceLineEndings("\n")))
        {
            var at = 0;
            while (at < part.Length)
            {
                var rest = part[at..];
                if (PlSql().IsMatch(rest)) { r.Add(rest.Trim()); break; }
                var end = End(rest);
                var one = rest[..end].Trim();
                if (Comments().Replace(one, "").Trim() != "") r.Add(one);
                at += end + 1;
            }
        }
        return r;
    }

    static int End(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is '\'' or '"') { i = s.IndexOf(s[i], i + 1); if (i < 0) return s.Length; }
            else if (s.AsSpan(i).StartsWith("--")) { i = s.IndexOf('\n', i); if (i < 0) return s.Length; }
            else if (s.AsSpan(i).StartsWith("/*")) { i = s.IndexOf("*/", i + 2, StringComparison.Ordinal); if (i < 0) return s.Length; i++; }
            else if (s[i] == ';') return i;
        }
        return s.Length;
    }

    [GeneratedRegex(@"^[ \t]*/[ \t]*$", RegexOptions.Multiline)] private static partial Regex Slash();
    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"^(?:\s|--[^\n]*\n|/\*.*?\*/)*(?:BEGIN|DECLARE|CREATE\s+(?:OR\s+REPLACE\s+)?(?:(?:NON)?EDITIONABLE\s+)?(?:FUNCTION|PROCEDURE|PACKAGE|TRIGGER|TYPE))\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PlSql();
}
