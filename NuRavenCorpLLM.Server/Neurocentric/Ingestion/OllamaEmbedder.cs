using System.Net.Http.Json;
using Pgvector;

namespace NeurocentricAI.Api.Ingestion;

public interface IEmbedder
{
    Task<Vector> EmbedAsync(string text, CancellationToken ct);
}

public sealed class OllamaEmbedder(IConfiguration cfg, HttpClient http) : IEmbedder
{
    public async Task<Vector> EmbedAsync(string text, CancellationToken ct)
    {
        var baseUrl = cfg["Ollama:Url"] ?? "http://localhost:11434";
        var model = cfg["Ollama:EmbedModel"] ?? "nomic-embed-text";
        using var response = await http.PostAsJsonAsync(
            $"{baseUrl.TrimEnd('/')}/api/embeddings",
            new { model, prompt = text },
            ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<EmbedResp>(cancellationToken: ct)
                   ?? throw new InvalidOperationException("Embedding response was empty.");
        return new Vector(body.embedding);
    }

    private sealed record EmbedResp(float[] embedding);
}
