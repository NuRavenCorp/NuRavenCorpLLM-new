using System.ComponentModel.DataAnnotations;

namespace NuRavenCorpLLM.Entities;

public class KaraokeTrack : BaseEntity
{
    [MaxLength(160)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(160)]
    public string? Artist { get; set; }

    [MaxLength(2000)]
    public string? TrackUrl { get; set; }

    [MaxLength(80)]
    public string Source { get; set; } = "karaoke_tracks";
}

public class KaraokeSongFile : BaseEntity
{
    public Guid OwnerUserId { get; set; }

    [MaxLength(160)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(160)]
    public string? Artist { get; set; }

    [MaxLength(2000)]
    public string FileUrl { get; set; } = string.Empty;

    public bool IsPublic { get; set; }
}

public class LiveStreamSession : BaseEntity
{
    public Guid OwnerUserId { get; set; }

    [MaxLength(160)]
    public string StreamTitle { get; set; } = string.Empty;

    [MaxLength(80)]
    public string Scene { get; set; } = "default";

    public bool IsLive { get; set; }
    public bool MicMuted { get; set; }
}

public enum PodcastMemberRole
{
    Host = 0,
    Guest = 1,
    Producer = 2,
    Writer = 3,
    WriterWithAiHelp = 4
}

public enum PodcastWriterAiWorkflowStatus
{
    CollectingAnswers = 0,
    DraftReady = 1,
    Approved = 2
}

public class PodcastSessionMember : BaseEntity
{
    public Guid OwnerUserId { get; set; }

    [MaxLength(120)]
    public string SessionRef { get; set; } = "default";

    [MaxLength(140)]
    public string DisplayName { get; set; } = string.Empty;

    public PodcastMemberRole Role { get; set; } = PodcastMemberRole.Guest;
}

public class PodcastWriterAiScriptSession : BaseEntity
{
    public Guid OwnerUserId { get; set; }

    [MaxLength(120)]
    public string SessionRef { get; set; } = "default";

    public Guid? MemberId { get; set; }

    [MaxLength(140)]
    public string WriterDisplayName { get; set; } = string.Empty;

    [MaxLength(280)]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(140)]
    public string? Audience { get; set; }

    [MaxLength(140)]
    public string? Objective { get; set; }

    [MaxLength(80)]
    public string Tone { get; set; } = "conversational";

    public int DeliveryIntervalMinutes { get; set; } = 15;

    public PodcastWriterAiWorkflowStatus Status { get; set; } = PodcastWriterAiWorkflowStatus.CollectingAnswers;

    [MaxLength(8000)]
    public string QuestionsJson { get; set; } = "[]";

    [MaxLength(12000)]
    public string AnswersJson { get; set; } = "{}";

    public string? DraftScript { get; set; }
    public string? ApprovedScript { get; set; }
    public DateTime? LastDeliveredAt { get; set; }
    public DateTime? NextDeliveryAt { get; set; }
    public int DeliveryCount { get; set; }
}
