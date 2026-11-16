using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Application.Services.MediaAgent;

namespace NuRavenCorpLLM.Application.Services.WiseravenshareControl;

public sealed record WiseravenshareInputEnvelope(
    string Text,
    string Source,
    string? Language = null,
    double? Confidence = null,
    int? DurationMs = null);

public sealed record WiseravenshareReasoningDecision(
    string SessionId,
    MediaPlatform Platform,
    string CommandText,
    string ReasoningEngine);

public interface IWiseravenshareInputLayer
{
    Task<WiseravenshareInputEnvelope> CaptureTextAsync(string input, CancellationToken ct = default);
    Task<WiseravenshareInputEnvelope> CaptureSpeechAsync(IFormFile audio, CancellationToken ct = default);
}

public interface IWiseravenshareReasoningLayer
{
    Task<WiseravenshareReasoningDecision> DecideAsync(
        Guid userId,
        string platform,
        string commandText,
        string? sessionId,
        string? externalRef,
        string? extensionKey,
        CancellationToken ct = default);
}

public interface IWiseravenshareExecutionLayer
{
    Task<AgentTurnResult> ExecuteAsync(WiseravenshareReasoningDecision decision, CancellationToken ct = default);
}

public sealed class WiseravenshareInputLayer : IWiseravenshareInputLayer
{
    private readonly ISpeechToTextService _stt;

    public WiseravenshareInputLayer(ISpeechToTextService stt)
    {
        _stt = stt;
    }

    public Task<WiseravenshareInputEnvelope> CaptureTextAsync(string input, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new InvalidOperationException("Input text is required.");
        }

        return Task.FromResult(new WiseravenshareInputEnvelope(
            Text: input.Trim(),
            Source: "chat"));
    }

    public async Task<WiseravenshareInputEnvelope> CaptureSpeechAsync(IFormFile audio, CancellationToken ct = default)
    {
        if (audio is null || audio.Length <= 0)
        {
            throw new InvalidOperationException("Audio file is required.");
        }

        using var stream = audio.OpenReadStream();
        var mimeType = string.IsNullOrWhiteSpace(audio.ContentType) ? "audio/webm" : audio.ContentType;
        var transcription = await _stt.TranscribeAsync(stream, mimeType, ct);
        if (string.IsNullOrWhiteSpace(transcription.Text))
        {
            throw new InvalidOperationException("Speech transcription returned no text.");
        }

        return new WiseravenshareInputEnvelope(
            Text: transcription.Text.Trim(),
            Source: "speech.whisper",
            Language: transcription.Language,
            Confidence: transcription.Confidence,
            DurationMs: transcription.DurationMs);
    }
}

public sealed class WiseravenshareReasoningLayer : IWiseravenshareReasoningLayer
{
    private readonly IMediaAgentService _mediaAgent;

    public WiseravenshareReasoningLayer(IMediaAgentService mediaAgent)
    {
        _mediaAgent = mediaAgent;
    }

    public async Task<WiseravenshareReasoningDecision> DecideAsync(
        Guid userId,
        string platform,
        string commandText,
        string? sessionId,
        string? externalRef,
        string? extensionKey,
        CancellationToken ct = default)
    {
        if (!Enum.TryParse<MediaPlatform>(platform, true, out var parsedPlatform))
        {
            throw new InvalidOperationException("Unknown platform. Use: Podcast, Karaoke, GoLive.");
        }

        var selectedSessionId = sessionId?.Trim();
        if (!string.IsNullOrWhiteSpace(selectedSessionId))
        {
            var existing = _mediaAgent.GetSession(selectedSessionId);
            if (existing is null)
            {
                throw new InvalidOperationException("Specified session was not found.");
            }

            if (existing.UserId != userId)
            {
                throw new UnauthorizedAccessException("Session belongs to a different user.");
            }

            if (existing.Platform != parsedPlatform)
            {
                throw new InvalidOperationException(
                    $"Session platform mismatch. Session is '{existing.Platform}', request was '{parsedPlatform}'.");
            }
        }
        else
        {
            var created = await _mediaAgent.StartSessionAsync(
                parsedPlatform,
                userId,
                externalRef?.Trim(),
                string.IsNullOrWhiteSpace(extensionKey) ? "wiseravenshare" : extensionKey.Trim(),
                ct);
            selectedSessionId = created.Id;
        }

        return new WiseravenshareReasoningDecision(
            SessionId: selectedSessionId,
            Platform: parsedPlatform,
            CommandText: commandText,
            ReasoningEngine: "media-agent.llm");
    }
}

public sealed class WiseravenshareExecutionLayer : IWiseravenshareExecutionLayer
{
    private readonly IMediaAgentService _mediaAgent;

    public WiseravenshareExecutionLayer(IMediaAgentService mediaAgent)
    {
        _mediaAgent = mediaAgent;
    }

    public Task<AgentTurnResult> ExecuteAsync(WiseravenshareReasoningDecision decision, CancellationToken ct = default)
        => _mediaAgent.RunTurnAsync(decision.SessionId, decision.CommandText, ct);
}
