using System.Net.Http.Json;

namespace NeurocentricAI.Api.Retrieval;

public interface IReranker
{
    Task<IReadOnlyList<RetrievedChunk>> RerankAsync(
        string query,
        IReadOnlyList<RetrievedChunk> candidates,
        int topK,
        CancellationToken ct);
}

public sealed class LlmReranker(
    IConfiguration configuration,
    HttpClient httpClient,
    ILogger<LlmReranker> log) : IReranker
{
    public async Task<IReadOnlyList<RetrievedChunk>> RerankAsync(
        string query,
        IReadOnlyList<RetrievedChunk> candidates,
        int topK,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var baseUrl = (configuration["Ollama:Url"] ?? "http://localhost:11434").TrimEnd('/');
        var model = configuration["Ollama:RerankerModel"] ?? configuration["Ollama:GeneralModel"] ?? "qwen2.5:7b-instruct";

        var scored = new List<RetrievedChunk>(candidates.Count);
        foreach (var candidate in candidates)
        {
            try
            {
                var prompt =
                    "Score from 0 to 10 how well the passage answers the question. Output only the integer.\n\n"
                    + $"Question: {query}\nPassage: {Truncate(candidate.Text, 800)}";

                using var response = await httpClient.PostAsJsonAsync(
                    $"{baseUrl}/api/generate",
                    new
                    {
                        model,
                        prompt,
                        stream = false
                    },
                    ct);
                response.EnsureSuccessStatusCode();

                var body = await response.Content.ReadFromJsonAsync<GenerateResponse>(cancellationToken: ct);
                var raw = body?.response?.Trim() ?? "0";
                var digits = new string(raw.Where(char.IsDigit).Take(2).ToArray());
                var value = double.TryParse(digits, out var parsed) ? parsed : 0;
                scored.Add(candidate with { Score = Math.Clamp(value / 10.0, 0, 1) });
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Reranking failed for chunk {ChunkId}", candidate.ChunkId);
                scored.Add(candidate);
            }
        }

        return scored
            .OrderByDescending(item => item.Score)
            .Take(topK)
            .ToList();
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    private sealed record GenerateResponse(string response);
}
