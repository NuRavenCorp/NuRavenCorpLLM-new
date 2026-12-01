using Microsoft.Extensions.AI;

namespace NeurocentricAI.Api.Conversations;

public sealed class TitleGenerator(
    IChatClient chat,
    IServiceScopeFactory scopes,
    ILogger<TitleGenerator> log)
{
    public void GenerateAsync(Guid conversationId, string userMessage, string assistantMessage)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
                var conversation = await db.Conversations.FindAsync(conversationId);
                if (conversation is null || !string.Equals(conversation.Title, "New chat", StringComparison.Ordinal))
                {
                    return;
                }

                var prompt = new[]
                {
                    new ChatMessage(ChatRole.System,
                        "Write a concise 3-6 word title for this conversation. Output only the title, no trailing punctuation."),
                    new ChatMessage(ChatRole.User, $"User: {userMessage}\nAssistant: {assistantMessage}")
                };

                var response = await chat.GetResponseAsync(prompt);
                var title = response.Text.Trim().Trim('"', '\'', '.', '。');
                if (title.Length is > 0 and <= 80)
                {
                    conversation.Title = title;
                    await db.SaveChangesAsync();
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Title generation failed for conversation {ConversationId}", conversationId);
            }
        });
    }
}
