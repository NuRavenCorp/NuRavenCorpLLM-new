using Microsoft.Extensions.AI;

namespace NeurocentricAI.Api.Routing;

public enum ModelTarget
{
    General,
    Code
}

public interface IModelRouter
{
    ModelTarget Route(IEnumerable<ChatMessage> messages);
}
