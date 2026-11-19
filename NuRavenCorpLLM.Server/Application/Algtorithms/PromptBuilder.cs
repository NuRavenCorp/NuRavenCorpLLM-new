// Application/Algorithms/PromptBuilder.cs
using System.Text;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Infrastructure.Vector;

namespace NuRavenCorpLLM.Application.Algtorithms;

public class PromptBuilder
{
    public string BuildContext(
        IReadOnlyList<RagHit> rag,
        IReadOnlyList<WebSnippet> web,
        CraftContext? craft = null)
    {
        var sb = new StringBuilder();

        if (rag.Count > 0)
        {
            sb.AppendLine("## KNOWLEDGE BASE (cite by title when used)");
            sb.AppendLine();
            foreach (var r in rag)
            {
                sb.AppendLine($"### {r.Title}");
                sb.AppendLine($"Source: {r.Source}" + (r.SourceUrl != null ? $" ({r.SourceUrl})" : ""));
                sb.AppendLine(r.Content);
                sb.AppendLine();
            }
        }

        if (craft is { Principles.Count: > 0 } or { Insights.Count: > 0 })
        {
            sb.AppendLine("## CRAFT KNOWLEDGE (apply where relevant)");
            sb.AppendLine();
            if (craft!.Principles.Count > 0)
            {
                foreach (var p in craft.Principles)
                    sb.AppendLine($"- [{p.Kind}] **{p.Title}**: {p.Body}");
                sb.AppendLine();
            }
            if (craft.Insights.Count > 0)
            {
                foreach (var i in craft.Insights)
                    sb.AppendLine($"- **{i.Title}** ({i.Source}): {i.Content}");
                sb.AppendLine();
            }
        }

        if (web.Count > 0)
        {
            sb.AppendLine("## WEB RESULTS (cite URLs inline when used)");
            sb.AppendLine();
            foreach (var w in web)
            {
                sb.AppendLine($"### {w.Title}");
                sb.AppendLine(w.Url);
                sb.AppendLine(w.Snippet);
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }
}