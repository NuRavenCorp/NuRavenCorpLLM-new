using System.Text;
using NuRavenCorpLLM.Entities;

namespace NuRavenCorpLLM.Application.Services.Assistant;

public interface ITrainingCorpusMirrorService
{
    Task MirrorAsync(AssistantKnowledge knowledge, CancellationToken ct = default);
}

public sealed class TrainingCorpusMirrorService : ITrainingCorpusMirrorService
{
    private static readonly SemaphoreSlim _sync = new(1, 1);
    private readonly string _corpusPath;
    private readonly string _hashesPath;

    public TrainingCorpusMirrorService(IConfiguration config, IWebHostEnvironment env)
    {
        var configuredPath = config["TrainingCorpus:MirrorPath"];
        var relativePath = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine("..", "data", "raw", "conduit_ingest.txt")
            : configuredPath;

        _corpusPath = Path.IsPathRooted(relativePath)
            ? relativePath
            : Path.GetFullPath(Path.Combine(env.ContentRootPath, relativePath));
        _hashesPath = Path.ChangeExtension(_corpusPath, ".hashes");
    }

    public async Task MirrorAsync(AssistantKnowledge knowledge, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(knowledge.Content))
        {
            return;
        }

        var hash = knowledge.ContentHash;
        if (string.IsNullOrWhiteSpace(hash))
        {
            hash = ComputeHash(knowledge.Content);
        }

        var corpusDir = Path.GetDirectoryName(_corpusPath);
        if (string.IsNullOrWhiteSpace(corpusDir))
        {
            throw new InvalidOperationException("Invalid training corpus mirror path.");
        }

        Directory.CreateDirectory(corpusDir);

        await _sync.WaitAsync(ct);
        try
        {
            if (File.Exists(_hashesPath))
            {
                var existing = await File.ReadAllLinesAsync(_hashesPath, ct);
                if (existing.Contains(hash, StringComparer.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            await File.AppendAllTextAsync(
                _corpusPath,
                knowledge.Content.Trim() + Environment.NewLine + Environment.NewLine,
                Encoding.UTF8,
                ct);
            await File.AppendAllTextAsync(_hashesPath, hash + Environment.NewLine, Encoding.UTF8, ct);
        }
        finally
        {
            _sync.Release();
        }
    }

    private static string ComputeHash(string value)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }
}

