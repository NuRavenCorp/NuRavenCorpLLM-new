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
