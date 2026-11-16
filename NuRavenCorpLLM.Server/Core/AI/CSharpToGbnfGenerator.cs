using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;

namespace NuRavenCorpLLM.Core.AI;

/// <summary>
/// Generates a GBNF (GGML BNF) grammar string from any C# record or class at
/// startup so your LLM cannot produce JSON that doesn't match your exact types.
///
/// Usage:
///   string gbnf = CSharpToGbnfGenerator.GenerateGrammar&lt;ChainedCommand&gt;();
///   // → pass to LLamaSharp Grammar(gbnf, "root") or log it for reference
///
/// NOTE: LLamaSharp package installation is tracked separately (see DISCUSSION.md).
/// This generator is usable today for schema documentation and future wiring.
/// </summary>
public static class CSharpToGbnfGenerator
{
    public static string GenerateGrammar<T>() => GenerateGrammar(typeof(T));

    public static string GenerateGrammar(Type rootType)
    {
        var rules  = new Dictionary<string, string>(StringComparer.Ordinal);
        var rootDef = BuildRuleForType(rootType, rules);

        var sb = new StringBuilder();
        sb.AppendLine($"root ::= {rootDef}");
        foreach (var (key, value) in rules)
            sb.AppendLine($"{key} ::= {value}");

        // Standard JSON primitive rules
        sb.AppendLine("string  ::= \"\\\"\" ([^\"\\\\] | \"\\\\\" .)* \"\\\"\"");
        sb.AppendLine("number  ::= \"-\"? [0-9]+ (\".\" [0-9]+)?");
        sb.AppendLine("boolean ::= \"true\" | \"false\"");
        sb.AppendLine("null    ::= \"null\"");
        sb.AppendLine("ws      ::= [ \\t\\n\\r]*");

        return sb.ToString();
    }

    // ── Internal helpers ──────────────────────────────────────────────────────

    private static string BuildRuleForType(Type type, Dictionary<string, string> rules)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var isNullable = underlying != null;
        var target     = underlying ?? type;

        var baseRule = target switch
        {
            _ when target == typeof(string)              => "string",
            _ when target == typeof(bool)                => "boolean",
            _ when target == typeof(int)
                || target == typeof(long)
                || target == typeof(double)
                || target == typeof(float)               => "number",
            _ when target.IsEnum                         => BuildEnumRule(target, rules),
            _                                            => BuildObjectRule(target, rules)
        };

        return isNullable ? $"({baseRule} | null)" : baseRule;
    }

    private static string BuildEnumRule(Type enumType, Dictionary<string, string> rules)
    {
        var ruleName = NormaliseName(enumType.Name);
        if (!rules.ContainsKey(ruleName))
        {
            var options = Enum.GetNames(enumType).Select(n => $"\"\\\"{n}\\\"\"");
            rules[ruleName] = string.Join(" | ", options);
        }
        return ruleName;
    }

    private static string BuildObjectRule(Type type, Dictionary<string, string> rules)
    {
        var ruleName = NormaliseName(type.Name);
        if (rules.ContainsKey(ruleName))
            return ruleName;

        // Placeholder prevents infinite recursion on self-referencing types.
        rules[ruleName] = "\"{}\"";

        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var parts = new List<string>();

        foreach (var prop in props)
        {
            var jsonName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                           ?? ToCamelCase(prop.Name);
            var propRule = BuildRuleForType(prop.PropertyType, rules);
            parts.Add($"\"\\\"{jsonName}\\\":\" ws {propRule}");
        }

        rules[ruleName] = "\"{\""
            + " ws "
            + string.Join(" \",\" ws ", parts)
            + " ws \"}\"";

        return ruleName;
    }

    private static string NormaliseName(string typeName)
        // Strip generic backtick suffixes like `1 and lowercase
        => System.Text.RegularExpressions.Regex
               .Replace(typeName, @"`\d+$", string.Empty)
               .ToLowerInvariant();

    private static string ToCamelCase(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
