using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace NeurocentricAI.Api.Retrieval;

/// <summary>
/// Registered as an AIFunction so the LLM can invoke it via UseFunctionInvocation().
/// The kbId is captured from the request context via SearchKnowledgeBaseFor(kbId).
/// </summary>
public sealed class RetrieveTool(AgenticRetriever retriever)
{
    [Description(
        "Search the knowledge base for passages relevant to a query. " +
        "Call this whenever you need information you don't already have in context.")]
    public async Task<string> SearchKnowledgeBase(
        [Description("The search query. Rephrase the user's question for best retrieval.")] string query,
        Guid knowledgeBaseId,
        CancellationToken ct = default)
    {
        var step = await retriever.RunAsync(knowledgeBaseId, query, ct);
        if (step.Results.Count == 0)
        {
            return "No relevant passages found.";
        }

        return string.Join(
            "\n\n---\n\n",
            step.Results.Select((r, i) => $"[{i + 1}] {r.Text}"));
    }

    /// <summary>
    /// Returns an AIFunction whose only public parameter is <c>query</c>;
    /// <c>knowledgeBaseId</c> is captured from the calling context so the model
    /// never needs to know the internal ID.
    /// </summary>
    public AIFunction ForKnowledgeBase(Guid kbId, CancellationToken ct)
        => AIFunctionFactory.Create(
            (string query) => SearchKnowledgeBase(query, kbId, ct),
            name: "SearchKnowledgeBase",
            description:
                "Search the knowledge base for passages relevant to a query. " +
                "Call this whenever you need information you don't already have in context.");
}
