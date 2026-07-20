using System.Text;

namespace GustavosAssetEditor.Studios.Framework;

// ─────────────────────────────────────────────────────────────────────────────
//  Shared string escaping for the framework/vehicle/weapon exporters.
//
//  A raw newline/tab/control char inside a value would produce broken Lua (a "…"
//  literal can't span a raw newline), invalid JSON, or — under MySQL, where '\'
//  is an escape character — a mis-parsed SQL literal. Every escaper maps control
//  characters explicitly instead of only handling quotes. Verified by harness.
// ─────────────────────────────────────────────────────────────────────────────
internal static class FrameworkEscape
{
    public static string Lua(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
            sb.Append(c switch
            {
                '\\' => "\\\\", '"' => "\\\"",
                '\n' => "\\n", '\r' => "\\r", '\t' => "\\t",
                _ => c < 0x20 ? $"\\{(int)c}" : c.ToString(),
            });
        return sb.Append('"').ToString();
    }

    // MySQL/oxmysql target (qb-* / esx resources): single quote doubled, and backslash
    // escaped because MySQL treats it as an escape character inside string literals.
    public static string Sql(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('\'');
        foreach (char c in s)
            sb.Append(c switch
            {
                '\'' => "''", '\\' => "\\\\",
                '\n' => "\\n", '\r' => "\\r", '\t' => "\\t",
                _ => c.ToString(),
            });
        return sb.Append('\'').ToString();
    }

    public static string Json(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
            sb.Append(c switch
            {
                '\\' => "\\\\", '"' => "\\\"",
                '\n' => "\\n", '\r' => "\\r", '\t' => "\\t",
                '\b' => "\\b", '\f' => "\\f",
                _ => c < 0x20 ? $"\\u{(int)c:x4}" : c.ToString(),
            });
        return sb.Append('"').ToString();
    }
}
