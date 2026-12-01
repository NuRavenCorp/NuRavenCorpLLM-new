using Microsoft.Extensions.AI;

namespace NeurocentricAI.Api.Routing;

public sealed class RuleBasedModelRouter : IModelRouter
{
    private static readonly string[] CodeHints =
    [
        "```",
        "function",
        "class ",
        "def ",
        "SELECT ",
        "public void",
        "npm ",
        "docker "
    ];

    public ModelTarget Route(IEnumerable<ChatMessage> messages)
    {
        var last = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        return CodeHints.Any(h => last.Contains(h, StringComparison.OrdinalIgnoreCase))
            ? ModelTarget.Code
            : ModelTarget.General;
    }
}
