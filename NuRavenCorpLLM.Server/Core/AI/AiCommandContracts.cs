using System.Text.Json.Serialization;

namespace NuRavenCorpLLM.Core.AI;

// ── Target sites ──────────────────────────────────────────────────────────────
// Extend this enum as new sites are onboarded; CSharpToGbnfGenerator will
// automatically include new values in the GBNF grammar without manual changes.

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TargetSite
{
    WiseRavenShare,
    NuRavenCorpLLM,
    WiseRavenStream
}

// ── Available cross-site actions ──────────────────────────────────────────────
// Add actions here when new site features need to be LLM-addressable.

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SiteAction
{
    // Navigation
    Navigate,
    // Feed/data
    FilterTable,
    // Modals / overlays
    OpenModal,
    CloseModal,
    // Charts / dashboards
    UpdateChart,
    // Real-time
    TriggerWebRtcSync,
    // Layout
    ToggleSidebar,
    // Karaoke
    QueueKaraokeSong,
    StartKaraoke,
    StopKaraoke,
    // Podcast
    ControlPodcast,
    // Live
    ControlLiveStream,
    // Status / no-op
    None
}

// ── Payload ───────────────────────────────────────────────────────────────────

public sealed record SiteCommandPayload(
    [property: JsonPropertyName("routeOrId")]    string?  RouteOrId    = null,
    [property: JsonPropertyName("query")]        string?  Query        = null,
    [property: JsonPropertyName("filterQuery")]  string?  FilterQuery  = null,
    [property: JsonPropertyName("action")]       string?  Action       = null,
    [property: JsonPropertyName("value")]        string?  Value        = null,
    [property: JsonPropertyName("isEnabled")]    bool?    IsEnabled    = null
);

// ── Single-step command ───────────────────────────────────────────────────────

public sealed record SiteCommand(
    [property: JsonPropertyName("targetSite")]  TargetSite          TargetSite,
    [property: JsonPropertyName("action")]      SiteAction          Action,
    [property: JsonPropertyName("payload")]     SiteCommandPayload  Payload
);

// ── Chainable command (adds correlation + flow control) ───────────────────────

public sealed record ChainedCommand(
    [property: JsonPropertyName("correlationId")]   string             CorrelationId,
    [property: JsonPropertyName("targetSite")]      TargetSite         TargetSite,
    [property: JsonPropertyName("action")]          SiteAction         Action,
    [property: JsonPropertyName("payload")]         SiteCommandPayload Payload,
    [property: JsonPropertyName("requiresResponse")]bool               RequiresResponse,
    [property: JsonPropertyName("isComplete")]      bool               IsComplete
);
