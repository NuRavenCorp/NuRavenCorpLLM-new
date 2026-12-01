using System.Text;
using NeurocentricAI.Api.Data;

namespace NeurocentricAI.Api.Ingestion;

public interface IDocumentParser
{
    bool CanParse(Document document);
    Task<string> ParseAsync(Document document, CancellationToken ct);
}

public interface IChunker
{
    List<string> Chunk(string text);
}

public sealed class PlainTextParser : IDocumentParser
{
    public bool CanParse(Document document)
        => string.Equals(document.ContentType, "text/plain", StringComparison.OrdinalIgnoreCase)
           || Path.GetExtension(document.FileName).Equals(".txt", StringComparison.OrdinalIgnoreCase)
           || Path.GetExtension(document.FileName).Equals(".md", StringComparison.OrdinalIgnoreCase);

    public async Task<string> ParseAsync(Document document, CancellationToken ct)
        => await File.ReadAllTextAsync(document.StoragePath, Encoding.UTF8, ct);
}

public sealed class PdfParser : IDocumentParser
{
    public bool CanParse(Document document)
        => string.Equals(document.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
           || Path.GetExtension(document.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public async Task<string> ParseAsync(Document document, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(document.StoragePath, ct);
        return Encoding.UTF8.GetString(bytes);
    }
}

public sealed class TokenChunker : IChunker
{
    private const int ChunkSize = 700;
    private const int Overlap = 120;

    public List<string> Chunk(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<string>();
        var i = 0;
        while (i < words.Length)
        {
            var end = Math.Min(words.Length, i + ChunkSize);
            result.Add(string.Join(' ', words[i..end]));
            if (end == words.Length)
            {
                break;
            }

            i = Math.Max(i + 1, end - Overlap);
        }

        return result;
    }
}
