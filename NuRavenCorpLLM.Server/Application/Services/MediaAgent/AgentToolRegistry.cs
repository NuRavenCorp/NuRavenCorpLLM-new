// Application/Services/MediaAgent/AgentToolRegistry.cs
using System.Text.Json;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Application.Services.MediaAgent;

public enum MediaPlatform { Podcast, Karaoke, GoLive }

public interface IAgentToolRegistry
{
    IReadOnlyList<LlmTool> GetTools(MediaPlatform platform);
}

public class AgentToolRegistry : IAgentToolRegistry
{
    private static readonly IReadOnlyDictionary<MediaPlatform, LlmTool[]> _platformTools =
        new Dictionary<MediaPlatform, LlmTool[]>
        {
            [MediaPlatform.Podcast] = PodcastTools(),
            [MediaPlatform.Karaoke] = KaraokeTools(),
            [MediaPlatform.GoLive]  = GoLiveTools(),
        };

    public IReadOnlyList<LlmTool> GetTools(MediaPlatform platform)
        => _platformTools.TryGetValue(platform, out var tools) ? tools : Array.Empty<LlmTool>();

    private static LlmTool[] PodcastTools() =>
    [
        Tool("add_chapter_marker",
            "Stamps the current time as a new chapter with a title and optional summary.",
            new { type = "object",
                  properties = new {
                      title   = new { type = "string", description = "Chapter title" },
                      summary = new { type = "string", description = "One-line summary (optional)" }
                  },
                  required = new[] { "title" } }),

        Tool("display_research_note",
            "Pushes a fact-check or research note to the host screen overlay.",
            new { type = "object",
                  properties = new {
                      claim   = new { type = "string", description = "Claim being checked" },
                      finding = new { type = "string", description = "Verified finding or correction" },
                      source  = new { type = "string", description = "Source URL or name" }
                  },
                  required = new[] { "claim", "finding" } }),

        Tool("clip_highlight",
            "Marks the last N seconds as a highlight clip for social sharing.",
            new { type = "object",
                  properties = new {
                      duration_seconds = new { type = "integer", description = "Clip length in seconds (5-120)" },
                      label            = new { type = "string",  description = "Short label for the clip" }
                  },
                  required = new[] { "duration_seconds" } }),

        Tool("send_co_host_message",
            "Injects an AI co-host voice line into the podcast stream.",
            new { type = "object",
                  properties = new {
                      text     = new { type = "string", description = "What the AI co-host should say" },
                      voice_id = new { type = "string", description = "Voice ID (optional)" }
                  },
                  required = new[] { "text" } }),

        Tool("summarize_audience_qa",
            "Collects pending audience questions and returns a grouped summary.",
            new { type = "object",
                  properties = new {
                      max_questions = new { type = "integer", description = "Maximum questions to include (default 5)" }
                  },
                  required = Array.Empty<string>() }),

        Tool("podcast.add_member",
            "Adds a podcast member. Supports role writer_with_ai_help for AI-assisted scripting.",
            new { type = "object",
                  properties = new {
                      session_id = new { type = "string", description = "Podcast session id (optional)." },
                      display_name = new { type = "string", description = "Member display name." },
                      role = new { type = "string", description = "host|guest|producer|writer|writer_with_ai_help" }
                  },
                  required = new[] { "display_name", "role" } }),

        Tool("podcast.writer_ai_start",
            "Starts AI-assisted writer workflow and returns pointed interview questions.",
            new { type = "object",
                  properties = new {
                      session_id = new { type = "string", description = "Podcast session id (optional)." },
                      member_id = new { type = "string", description = "Existing writer_with_ai_help member id (optional)." },
                      writer_display_name = new { type = "string", description = "Writer name if member_id is not provided." },
                      subject = new { type = "string", description = "Topic to write about." },
                      objective = new { type = "string", description = "What this segment should accomplish (optional)." },
                      audience = new { type = "string", description = "Intended listener segment (optional)." },
                      tone = new { type = "string", description = "Preferred tone, e.g., conversational." },
                      delivery_interval_minutes = new { type = "integer", description = "Host delivery cadence, 5-240." }
                  },
                  required = new[] { "subject" } }),

        Tool("podcast.writer_ai_submit_answers",
            "Submits writer answers and generates a draft script once enough answers are collected.",
            new { type = "object",
                  properties = new {
                      flow_id = new { type = "string", description = "Writer AI flow id." },
                      answers = new { type = "object", description = "Question-to-answer map." }
                  },
                  required = new[] { "flow_id", "answers" } }),

        Tool("podcast.writer_ai_approve_script",
            "Approves the writer-edited script and schedules host delivery at fixed intervals.",
            new { type = "object",
                  properties = new {
                      flow_id = new { type = "string", description = "Writer AI flow id." },
                      edited_script = new { type = "string", description = "Optional edited script text." }
                  },
                  required = new[] { "flow_id" } }),

        Tool("podcast.writer_ai_dispatch_due",
            "Dispatches approved scripts that are due for host delivery.",
            new { type = "object",
                  properties = new {
                      flow_id = new { type = "string", description = "Optional single flow id filter." },
                      max_items = new { type = "integer", description = "Maximum due scripts to dispatch (default 3)." }
                  },
                  required = Array.Empty<string>() }),
    ];

    private static LlmTool[] KaraokeTools() =>
    [
        Tool("karaoke.adjust_tempo",
            "Changes the BPM of the current backing track by a delta (positive = faster).",
            new { type = "object",
                  properties = new {
                      bpm_delta = new { type = "number", description = "BPM change, e.g. +2 or -3. Range -10 to +10." }
                  },
                  required = new[] { "bpm_delta" } }),

        Tool("karaoke.adjust_lyric_scroll",
            "Increases or decreases the lyric display scroll speed.",
            new { type = "object",
                  properties = new {
                      speed_factor = new { type = "number", description = "Multiplier (0.5 = half speed, 2.0 = double speed)" }
                  },
                  required = new[] { "speed_factor" } }),

        Tool("karaoke.queue_song",
            "Adds a song to the karaoke queue by title and optional singer name.",
            new { type = "object",
                  properties = new {
                      title  = new { type = "string", description = "Song title" },
                      artist = new { type = "string", description = "Artist name (optional)" },
                      singer = new { type = "string", description = "Person requesting (optional)" }
                  },
                  required = new[] { "title" } }),

        Tool("karaoke.adjust_key",
            "Transposes the vocal key of the current or next track.",
            new { type = "object",
                  properties = new {
                      semitones = new { type = "integer", description = "Semitone shift. Range -6 to +6." }
                  },
                  required = new[] { "semitones" } }),

        Tool("karaoke.set_audio_effects",
            "Adjusts echo, reverb, or other vocal effects in real time.",
            new { type = "object",
                  properties = new {
                      effect    = new { type = "string" },
                      intensity = new { type = "number", description = "0.0 (off) to 1.0 (max)" }
                  },
                  required = new[] { "effect", "intensity" } }),

        Tool("karaoke.live_scoring",
            "Posts a live score or hype message for the current singer.",
            new { type = "object",
                  properties = new {
                      singer_name = new { type = "string" },
                      score       = new { type = "number", description = "Score 0-100" },
                      message     = new { type = "string", description = "Optional hype message" }
                  },
                  required = new[] { "singer_name", "score" } }),

        Tool("karaoke.clear_queue",
            "Clears the active karaoke queue.",
            new { type = "object",
                  properties = new {
                      reason = new { type = "string", description = "Optional reason for queue clear." }
                  },
                  required = Array.Empty<string>() }),

        Tool("karaoke.stop_session",
            "Stops the current karaoke session.",
            new { type = "object",
                  properties = new {
                      reason = new { type = "string", description = "Optional session stop reason." }
                  },
                  required = Array.Empty<string>() }),

        Tool("karaoke.transcribe_and_play_instrumental",
            "Transcribes lyrics for an uploaded/library track, then starts instrumental playback.",
            new { type = "object",
                  properties = new {
                      track_id = new { type = "string", description = "Track GUID from karaoke library or uploaded files." },
                      source = new { type = "string", description = "Optional source hint: library|upload." },
                      language = new { type = "string", description = "Optional lyric language code, default en." },
                      lyrics_offset_ms = new { type = "integer", description = "Optional subtitle offset in milliseconds." }
                  },
                  required = new[] { "track_id" } }),
    ];

    private static LlmTool[] GoLiveTools() =>
    [
        Tool("trigger_overlay",
            "Displays a graphic overlay, poll, or banner on the live stream.",
            new { type = "object",
                  properties = new {
                      overlay_type = new { type = "string" },
                      content      = new { type = "string", description = "Text or JSON payload for the overlay" },
                      duration_ms  = new { type = "integer", description = "Display duration in ms (0 = manual dismiss)" }
                  },
                  required = new[] { "overlay_type", "content" } }),

        Tool("switch_camera",
            "Switches the active camera or scene in the live broadcast.",
            new { type = "object",
                  properties = new {
                      camera_id = new { type = "string", description = "Camera/scene identifier" }
                  },
                  required = new[] { "camera_id" } }),

        Tool("mute_audio",
            "Mutes or unmutes the stream audio for a specified track.",
            new { type = "object",
                  properties = new {
                      track  = new { type = "string" },
                      muted  = new { type = "boolean" }
                  },
                  required = new[] { "track", "muted" } }),

        Tool("blur_video_region",
            "Applies a blur to a rectangular region of the video frame.",
            new { type = "object",
                  properties = new {
                      region  = new { type = "string", description = "Region: 'full', 'top-half', or 'x,y,w,h' pixels" },
                      enabled = new { type = "boolean" }
                  },
                  required = new[] { "region", "enabled" } }),

        Tool("filter_chat_message",
            "Removes or hides a specific chat message by ID.",
            new { type = "object",
                  properties = new {
                      message_id = new { type = "string" },
                      reason     = new { type = "string", description = "Moderation reason" }
                  },
                  required = new[] { "message_id" } }),

        Tool("push_audience_summary",
            "Sends a grouped summary of chat sentiment/questions to the host teleprompter.",
            new { type = "object",
                  properties = new {
                      max_items = new { type = "integer", description = "Max topic clusters (default 3)" }
                  },
                  required = Array.Empty<string>() }),

        Tool("stream.create_container_page",
            "Creates or updates a WiseRavenStream container page for grouped content.",
            new { type = "object",
                  properties = new {
                      title = new { type = "string", description = "Container title" },
                      slug  = new { type = "string", description = "Friendly page slug (optional)" },
                      description = new { type = "string", description = "Container description (optional)" }
                  },
                  required = new[] { "title" } }),

        Tool("stream.publish_wiseravenshare_video",
            "Publishes WiseRavenShare media into WiseRavenStream via the contract backend.",
            new { type = "object",
                  properties = new {
                      title = new { type = "string", description = "Video title" },
                      asset_url = new { type = "string", description = "URL to the media asset" },
                      transfer_id = new { type = "string", description = "WiseRavenShare transfer id (optional)" },
                      channel_id = new { type = "string", description = "Target WiseRavenStream channel id (optional)" },
                      tags = new { type = "array", items = new { type = "string" } }
                  },
                  required = new[] { "title", "asset_url" } }),

        Tool("stream.move_wiseravenshare_content",
            "Moves existing WiseRavenShare-origin content to another WiseRavenStream channel.",
            new { type = "object",
                  properties = new {
                      content_id = new { type = "string", description = "Content id in stream system" },
                      from_channel_id = new { type = "string", description = "Current channel id" },
                      to_channel_id = new { type = "string", description = "Destination channel id" }
                  },
                  required = new[] { "content_id", "to_channel_id" } }),

        Tool("stream.create_container_page",
            "Creates or updates a container/page in Wiseravenstream for publishing media.",
            new { type = "object",
                  properties = new {
                      container_slug = new { type = "string", description = "Container/page slug identifier." },
                      title = new { type = "string", description = "Display title." },
                      description = new { type = "string", description = "Optional page description." }
                  },
                  required = new[] { "container_slug", "title" } }),

        Tool("stream.publish_wiseravenshare_video",
            "Publishes a WiseRavenshare video/post into a Wiseravenstream container/page.",
            new { type = "object",
                  properties = new {
                      source_post_id = new { type = "string", description = "WiseRavenshare post/video id." },
                      target_container_slug = new { type = "string", description = "Destination container/page slug." },
                      placement = new { type = "string", description = "Optional placement hint, e.g. 'featured'." }
                  },
                  required = new[] { "source_post_id", "target_container_slug" } }),

        Tool("stream.move_wiseravenshare_content",
            "Moves already published cross-app content between Wiseravenstream containers/pages.",
            new { type = "object",
                  properties = new {
                      content_id = new { type = "string", description = "Published stream content id." },
                      from_container_slug = new { type = "string", description = "Source container/page slug." },
                      to_container_slug = new { type = "string", description = "Target container/page slug." }
                  },
                  required = new[] { "content_id", "to_container_slug" } }),
    ];

    private static LlmTool Tool(string name, string description, object parameters)
        => new(name, description, JsonSerializer.SerializeToDocument(parameters));
}
