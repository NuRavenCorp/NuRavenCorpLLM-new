namespace NuRavenCorpLLM.Application.Services.Moderation;

public sealed record ContentModerationRequest(
    string? ContentId,
    string Title,
    string? Description = null,
    string? MediaUrl = null,
    string? ThumbnailUrl = null,
    string? SourceApp = "WiseRavenShare",
    string? ContentType = "video",
    string[]? Tags = null
);

public sealed record ContentModerationDecision(
    bool IsApproved,
    string ModerationStatus, // "Approved", "Quarantined", "Rejected"
    bool NudityDetected,
    double Confidence,
    IReadOnlyList<string> Flags,
    string Reason,
    DateTime ScreenedAt,
    string AgentVersion,
    bool VisualInspectionPerformed,
    string? InspectorDetails = null
);

public interface IContentModerationAgent
{
    Task<ContentModerationDecision> InspectAsync(ContentModerationRequest request, CancellationToken ct = default);
    Task<ContentModerationDecision> InspectFileAsync(Stream fileStream, string fileName, string contentType, string title, CancellationToken ct = default);
}
