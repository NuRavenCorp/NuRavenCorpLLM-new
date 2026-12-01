using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Authorize]
[Route("api/actions")]
public sealed class WebsiteActionsController : ControllerBase
{
    private static readonly string[] PodcastMemberRoles =
    [
        "host",
        "guest",
        "producer",
        "writer",
        "writer_with_ai_help"
    ];

    private readonly ApplicationDbContext _db;
    private readonly IHubContext<NotificationHub> _notifications;

    public WebsiteActionsController(
        ApplicationDbContext db,
        IHubContext<NotificationHub> notifications)
    {
        _db = db;
        _notifications = notifications;
    }

    [HttpPost("karaoke/search_karaoke_track")]
    public async Task<IActionResult> SearchKaraokeTrack([FromBody] SearchKaraokeTrackRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var query = (request.Query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return BadRequest(new { message = "Query is required." });
        }

        var limit = Math.Clamp(request.Limit ?? 20, 1, 50);
        var normalized = query.ToLowerInvariant();

        var tracks = await _db.KaraokeTracks
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        (EF.Functions.ILike(x.Title, $"%{normalized}%") ||
                         (x.Artist != null && EF.Functions.ILike(x.Artist, $"%{normalized}%"))))
            .OrderBy(x => x.Title)
            .Take(limit)
            .Select(x => new
            {
                id = x.Id,
                source = "KaraokeTracks",
                title = x.Title,
                artist = x.Artist,
                url = x.TrackUrl
            })
            .ToListAsync(ct);

        var files = await _db.KaraokeSongFiles
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        (x.IsPublic || x.OwnerUserId == userId) &&
                        (EF.Functions.ILike(x.Title, $"%{normalized}%") ||
                         (x.Artist != null && EF.Functions.ILike(x.Artist, $"%{normalized}%"))))
            .OrderBy(x => x.Title)
            .Take(limit)
            .Select(x => new
            {
                id = x.Id,
                source = "KaraokeSongFiles",
                title = x.Title,
                artist = x.Artist,
                url = x.FileUrl,
                isPublic = x.IsPublic
            })
            .ToListAsync(ct);

        return Ok(new
        {
            query,
            results = tracks.Concat<object>(files).Take(limit).ToArray()
        });
    }

    [HttpPost("karaoke/add_to_queue")]
    public Task<IActionResult> AddToQueue([FromBody] KaraokeQueueRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.add_to_queue", request, ct);

    [HttpPost("karaoke/play_pause_track")]
    public Task<IActionResult> PlayPauseTrack([FromBody] KaraokePlayPauseRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.play_pause_track", request, ct);

    [HttpPost("karaoke/adjust_pitch")]
    public Task<IActionResult> AdjustPitch([FromBody] KaraokeAdjustPitchRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.adjust_pitch", request, ct);

    [HttpPost("karaoke/transcribe_and_play_instrumental")]
    public async Task<IActionResult> TranscribeAndPlayInstrumental([FromBody] KaraokeTranscribeAndPlayInstrumentalRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TrackId))
        {
            return BadRequest(new { message = "TrackId is required." });
        }

        var resolved = await ResolveKaraokeAssetAsync(request, ct);
        if (resolved is null)
        {
            return NotFound(new { message = "Track not found or inaccessible for this user." });
        }

        var userId = User.GetUserId();
        var transcriptionPayload = new
        {
            trackId = resolved.TrackId,
            title = resolved.Title,
            artist = resolved.Artist,
            source = resolved.Source,
            url = resolved.Url,
            language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language.Trim(),
            lyricsOffsetMs = request.LyricsOffsetMs
        };

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new
            {
                action = "karaoke.transcribe_lyrics",
                payload = transcriptionPayload,
                userId
            }, ct);

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new
            {
                action = "karaoke.play_instrumental",
                payload = new
                {
                    trackId = resolved.TrackId,
                    title = resolved.Title,
                    artist = resolved.Artist,
                    source = resolved.Source,
                    url = resolved.Url,
                    playbackMode = "instrumental",
                    beginAfter = "transcription_ready"
                },
                userId
            }, ct);

        return Ok(new
        {
            ok = true,
            action = "karaoke.transcribe_and_play_instrumental",
            track = new
            {
                id = resolved.TrackId,
                resolved.Source,
                resolved.Title,
                resolved.Artist
            }
        });
    }

    [HttpPost("podcast/start_recording")]
    public Task<IActionResult> StartRecording([FromBody] PodcastStartRecordingRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.start_recording", request, ct);

    [HttpPost("podcast/stop_recording")]
    public Task<IActionResult> StopRecording([FromBody] PodcastStopRecordingRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.stop_recording", request, ct);

    [HttpPost("podcast/insert_chapter_marker")]
    public Task<IActionResult> InsertChapterMarker([FromBody] PodcastChapterMarkerRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.insert_chapter_marker", request, ct);

    [HttpPost("podcast/play_episode")]
    public Task<IActionResult> PlayEpisode([FromBody] PodcastPlayEpisodeRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.play_episode", request, ct);

    [HttpGet("podcast/member_roles")]
    public IActionResult GetPodcastMemberRoles()
        => Ok(new
        {
            roles = PodcastMemberRoles,
            defaultRole = "guest",
            aiAssistedRole = "writer_with_ai_help"
        });

    [HttpPost("podcast/add_member")]
    public async Task<IActionResult> AddPodcastMember([FromBody] PodcastAddMemberRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName))
        {
            return BadRequest(new { message = "DisplayName is required." });
        }

        if (!TryParsePodcastMemberRole(request.Role, out var role))
        {
            return BadRequest(new
            {
                message = "Invalid role.",
                allowedRoles = PodcastMemberRoles
            });
        }

        var userId = User.GetUserId();
        var sessionRef = string.IsNullOrWhiteSpace(request.SessionId) ? "default" : request.SessionId.Trim();
        var displayName = request.DisplayName.Trim();

        var existing = await _db.PodcastSessionMembers
            .FirstOrDefaultAsync(x => x.OwnerUserId == userId
                && x.SessionRef == sessionRef
                && x.DisplayName == displayName
                && !x.IsDeleted, ct);

        if (existing is null)
        {
            existing = new PodcastSessionMember
            {
                OwnerUserId = userId,
                SessionRef = sessionRef,
                DisplayName = displayName
            };
            _db.PodcastSessionMembers.Add(existing);
        }

        existing.Role = role;
        existing.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var payload = new
        {
            sessionId = sessionRef,
            memberId = existing.Id,
            displayName = existing.DisplayName,
            role = ToRoleToken(existing.Role),
            writerAiEnabled = existing.Role == PodcastMemberRole.WriterWithAiHelp
        };

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action = "podcast.add_member", payload, userId }, ct);

        return Ok(new { ok = true, payload });
    }

    [HttpPost("podcast/writer_ai/start")]
    public async Task<IActionResult> StartWriterAiScriptFlow([FromBody] PodcastWriterAiStartRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Subject))
        {
            return BadRequest(new { message = "Subject is required." });
        }

        var userId = User.GetUserId();
        var sessionRef = string.IsNullOrWhiteSpace(request.SessionId) ? "default" : request.SessionId.Trim();
        var writerName = string.IsNullOrWhiteSpace(request.WriterDisplayName)
            ? "Writer"
            : request.WriterDisplayName.Trim();
        var intervalMinutes = Math.Clamp(request.DeliveryIntervalMinutes ?? 15, 5, 240);

        Guid? memberId = request.MemberId;
        if (memberId is not null)
        {
            var member = await _db.PodcastSessionMembers
                .FirstOrDefaultAsync(x => x.Id == memberId
                    && x.OwnerUserId == userId
                    && x.SessionRef == sessionRef
                    && !x.IsDeleted, ct);
            if (member is null)
            {
                return NotFound(new { message = "Specified member not found in this session." });
            }

            if (member.Role != PodcastMemberRole.WriterWithAiHelp)
            {
                return BadRequest(new { message = "Member role must be 'writer_with_ai_help' for this workflow." });
            }

            writerName = member.DisplayName;
        }

        var questions = BuildWriterAiQuestions(request.Subject, request.Objective, request.Audience);
        var flow = new PodcastWriterAiScriptSession
        {
            OwnerUserId = userId,
            SessionRef = sessionRef,
            MemberId = memberId,
            WriterDisplayName = writerName,
            Subject = request.Subject.Trim(),
            Audience = string.IsNullOrWhiteSpace(request.Audience) ? null : request.Audience.Trim(),
            Objective = string.IsNullOrWhiteSpace(request.Objective) ? null : request.Objective.Trim(),
            Tone = string.IsNullOrWhiteSpace(request.Tone) ? "conversational" : request.Tone.Trim().ToLowerInvariant(),
            DeliveryIntervalMinutes = intervalMinutes,
            Status = PodcastWriterAiWorkflowStatus.CollectingAnswers,
            QuestionsJson = JsonSerializer.Serialize(questions),
            AnswersJson = "{}"
        };
        _db.PodcastWriterAiScriptSessions.Add(flow);
        await _db.SaveChangesAsync(ct);

        var payload = new
        {
            flowId = flow.Id,
            sessionId = flow.SessionRef,
            writer = flow.WriterDisplayName,
            subject = flow.Subject,
            questions,
            deliveryIntervalMinutes = flow.DeliveryIntervalMinutes
        };

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action = "podcast.writer_ai.questions_ready", payload, userId }, ct);

        return Ok(new { ok = true, payload });
    }

    [HttpPost("podcast/writer_ai/submit_answers")]
    public async Task<IActionResult> SubmitWriterAiAnswers([FromBody] PodcastWriterAiAnswersRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var flow = await _db.PodcastWriterAiScriptSessions
            .FirstOrDefaultAsync(x => x.Id == request.FlowId && x.OwnerUserId == userId && !x.IsDeleted, ct);
        if (flow is null)
        {
            return NotFound(new { message = "Writer AI flow not found." });
        }

        if (flow.Status == PodcastWriterAiWorkflowStatus.Approved)
        {
            return BadRequest(new { message = "Flow is already approved. Start a new flow for additional drafts." });
        }

        var questions = DeserializeStringList(flow.QuestionsJson);
        var merged = DeserializeStringMap(flow.AnswersJson);
        if (request.Answers is not null)
        {
            foreach (var pair in request.Answers)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                {
                    continue;
                }

                merged[pair.Key.Trim()] = pair.Value.Trim();
            }
        }

        flow.AnswersJson = JsonSerializer.Serialize(merged);
        flow.UpdatedAt = DateTime.UtcNow;
        var minimumAnswers = Math.Min(4, questions.Count);
        if (merged.Count < minimumAnswers)
        {
            await _db.SaveChangesAsync(ct);
            return Ok(new
            {
                ok = true,
                status = "collecting_answers",
                answered = merged.Count,
                required = minimumAnswers,
                nextQuestions = questions.Where(q => !merged.ContainsKey(q)).Take(3).ToArray()
            });
        }

        flow.DraftScript = BuildWriterAiDraft(flow, questions, merged);
        flow.Status = PodcastWriterAiWorkflowStatus.DraftReady;
        await _db.SaveChangesAsync(ct);

        var payload = new
        {
            flowId = flow.Id,
            sessionId = flow.SessionRef,
            draftScript = flow.DraftScript,
            writer = flow.WriterDisplayName
        };

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action = "podcast.writer_ai.draft_ready", payload, userId }, ct);

        return Ok(new { ok = true, status = "draft_ready", payload });
    }

    [HttpPost("podcast/writer_ai/approve_script")]
    public async Task<IActionResult> ApproveWriterAiScript([FromBody] PodcastWriterAiApproveRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var flow = await _db.PodcastWriterAiScriptSessions
            .FirstOrDefaultAsync(x => x.Id == request.FlowId && x.OwnerUserId == userId && !x.IsDeleted, ct);
        if (flow is null)
        {
            return NotFound(new { message = "Writer AI flow not found." });
        }

        if (string.IsNullOrWhiteSpace(flow.DraftScript))
        {
            return BadRequest(new { message = "No draft available. Submit answers first." });
        }

        var approvedScript = string.IsNullOrWhiteSpace(request.EditedScript)
            ? flow.DraftScript!
            : request.EditedScript.Trim();
        flow.ApprovedScript = approvedScript;
        flow.Status = PodcastWriterAiWorkflowStatus.Approved;
        flow.LastDeliveredAt = DateTime.UtcNow;
        flow.NextDeliveryAt = DateTime.UtcNow.AddMinutes(flow.DeliveryIntervalMinutes);
        flow.DeliveryCount = Math.Max(1, flow.DeliveryCount + 1);
        flow.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var deliveryPayload = new
        {
            flowId = flow.Id,
            sessionId = flow.SessionRef,
            hostDelivery = new
            {
                intervalMinutes = flow.DeliveryIntervalMinutes,
                deliveredAt = flow.LastDeliveredAt,
                nextDeliveryAt = flow.NextDeliveryAt
            },
            script = approvedScript
        };

        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action = "podcast.writer_ai.send_to_host", payload = deliveryPayload, userId }, ct);

        return Ok(new { ok = true, status = "approved", payload = deliveryPayload });
    }

    [HttpPost("podcast/writer_ai/dispatch_due")]
    public async Task<IActionResult> DispatchDueWriterAiScripts([FromBody] PodcastWriterAiDispatchRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var now = DateTime.UtcNow;
        var query = _db.PodcastWriterAiScriptSessions
            .Where(x => x.OwnerUserId == userId
                && !x.IsDeleted
                && x.Status == PodcastWriterAiWorkflowStatus.Approved
                && x.NextDeliveryAt != null
                && x.NextDeliveryAt <= now);

        if (request.FlowId is not null && request.FlowId != Guid.Empty)
        {
            query = query.Where(x => x.Id == request.FlowId.Value);
        }

        var due = await query
            .OrderBy(x => x.NextDeliveryAt)
            .Take(Math.Clamp(request.MaxItems ?? 3, 1, 20))
            .ToListAsync(ct);

        foreach (var flow in due)
        {
            flow.LastDeliveredAt = now;
            flow.NextDeliveryAt = now.AddMinutes(flow.DeliveryIntervalMinutes);
            flow.DeliveryCount += 1;
            flow.UpdatedAt = now;

            await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
                .SendAsync("websiteAction", new
                {
                    action = "podcast.writer_ai.send_to_host",
                    payload = new
                    {
                        flowId = flow.Id,
                        sessionId = flow.SessionRef,
                        hostDelivery = new
                        {
                            intervalMinutes = flow.DeliveryIntervalMinutes,
                            deliveredAt = flow.LastDeliveredAt,
                            nextDeliveryAt = flow.NextDeliveryAt,
                            sequence = flow.DeliveryCount
                        },
                        script = flow.ApprovedScript
                    },
                    userId
                }, ct);
        }

        if (due.Count > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new
        {
            ok = true,
            dispatched = due.Count,
            flows = due.Select(x => new
            {
                flowId = x.Id,
                x.SessionRef,
                x.DeliveryCount,
                x.NextDeliveryAt
            }).ToArray()
        });
    }

    [HttpPost("live/toggle_live_stream")]
    public async Task<IActionResult> ToggleLiveStream([FromBody] LiveToggleRequest request, CancellationToken ct)
    {
        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.IsLive = request.IsLive ?? !stream.IsLive;
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var payload = new
        {
            streamId = stream.Id,
            isLive = stream.IsLive,
            title = stream.StreamTitle
        };

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new { command = "toggle_live_stream", payload }, ct);
        await _notifications.Clients.Group(NotificationHubGroups.LiveChat(stream.Id))
            .SendAsync("liveCommand", new { command = "toggle_live_stream", payload }, ct);

        return Ok(new { ok = true, streamId = stream.Id, stream.IsLive });
    }

    [HttpPost("live/switch_scene")]
    public async Task<IActionResult> SwitchScene([FromBody] LiveSwitchSceneRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Scene))
        {
            return BadRequest(new { message = "Scene is required." });
        }

        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.Scene = request.Scene.Trim();
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "switch_scene",
                payload = new { streamId = stream.Id, scene = stream.Scene }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id, stream.Scene });
    }

    [HttpPost("live/mute_mic")]
    public async Task<IActionResult> MuteMic([FromBody] LiveMuteMicRequest request, CancellationToken ct)
    {
        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.MicMuted = request.Muted;
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "mute_mic",
                payload = new { streamId = stream.Id, muted = stream.MicMuted }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id, muted = stream.MicMuted });
    }

    [HttpPost("live/pin_chat_message")]
    public async Task<IActionResult> PinChatMessage([FromBody] LivePinChatMessageRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { message = "Message is required." });
        }

        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        await _notifications.Clients.Group(NotificationHubGroups.LiveChat(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "pin_chat_message",
                payload = new { streamId = stream.Id, message = request.Message.Trim() }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id });
    }

    private async Task<Entities.LiveStreamSession?> ResolveOwnedStreamAsync(Guid streamId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        return await _db.LiveStreamSessions
            .FirstOrDefaultAsync(x => x.Id == streamId && x.OwnerUserId == userId && !x.IsDeleted, ct);
    }

    private async Task<KaraokeAssetResolution?> ResolveKaraokeAssetAsync(KaraokeTranscribeAndPlayInstrumentalRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        if (!Guid.TryParse(request.TrackId, out var assetId))
        {
            return null;
        }

        var source = (request.Source ?? string.Empty).Trim().ToLowerInvariant();
        if (source is "upload" or "uploaded" or "file")
        {
            var uploaded = await _db.KaraokeSongFiles
                .AsNoTracking()
                .Where(x => x.Id == assetId && !x.IsDeleted && (x.OwnerUserId == userId || x.IsPublic))
                .Select(x => new KaraokeAssetResolution(
                    x.Id,
                    "uploaded_file",
                    x.Title,
                    x.Artist,
                    x.FileUrl))
                .FirstOrDefaultAsync(ct);

            return uploaded;
        }

        if (source is "library" or "track")
        {
            return await _db.KaraokeTracks
                .AsNoTracking()
                .Where(x => x.Id == assetId && !x.IsDeleted)
                .Select(x => new KaraokeAssetResolution(
                    x.Id,
                    "library",
                    x.Title,
                    x.Artist,
                    x.TrackUrl))
                .FirstOrDefaultAsync(ct);
        }

        var uploadedAny = await _db.KaraokeSongFiles
            .AsNoTracking()
            .Where(x => x.Id == assetId && !x.IsDeleted && (x.OwnerUserId == userId || x.IsPublic))
            .Select(x => new KaraokeAssetResolution(
                x.Id,
                "uploaded_file",
                x.Title,
                x.Artist,
                x.FileUrl))
            .FirstOrDefaultAsync(ct);

        if (uploadedAny is not null)
        {
            return uploadedAny;
        }

        return await _db.KaraokeTracks
            .AsNoTracking()
            .Where(x => x.Id == assetId && !x.IsDeleted)
            .Select(x => new KaraokeAssetResolution(
                x.Id,
                "library",
                x.Title,
                x.Artist,
                x.TrackUrl))
            .FirstOrDefaultAsync(ct);
    }

    private static bool TryParsePodcastMemberRole(string? value, out PodcastMemberRole role)
    {
        var normalized = (value ?? "guest").Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "host":
                role = PodcastMemberRole.Host;
                return true;
            case "guest":
                role = PodcastMemberRole.Guest;
                return true;
            case "producer":
                role = PodcastMemberRole.Producer;
                return true;
            case "writer":
                role = PodcastMemberRole.Writer;
                return true;
            case "writer_with_ai_help":
            case "writer-ai-help":
            case "writerwithaihelp":
                role = PodcastMemberRole.WriterWithAiHelp;
                return true;
            default:
                role = PodcastMemberRole.Guest;
                return false;
        }
    }

    private static string ToRoleToken(PodcastMemberRole role) => role switch
    {
        PodcastMemberRole.Host => "host",
        PodcastMemberRole.Guest => "guest",
        PodcastMemberRole.Producer => "producer",
        PodcastMemberRole.Writer => "writer",
        PodcastMemberRole.WriterWithAiHelp => "writer_with_ai_help",
        _ => "guest"
    };

    private static List<string> BuildWriterAiQuestions(string subject, string? objective, string? audience)
    {
        var cleanSubject = subject.Trim();
        var cleanObjective = string.IsNullOrWhiteSpace(objective) ? "educate and engage listeners" : objective.Trim();
        var cleanAudience = string.IsNullOrWhiteSpace(audience) ? "your core listeners" : audience.Trim();
        return
        [
            $"What is the single most important message about '{cleanSubject}' that {cleanAudience} should remember?",
            $"Which 2-3 facts or examples should support the objective to {cleanObjective}?",
            "What common misconception should the host correct during this segment?",
            "What question should the host ask a guest to create tension or insight?",
            "What call-to-action should close this segment?",
            "List any names, brands, places, or dates the script must mention verbatim.",
            "What tone should this segment use (e.g., investigative, playful, urgent, calm)?",
            "Are there off-limit claims or legal/sensitivity constraints to avoid?"
        ];
    }

    private static List<string> DeserializeStringList(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static Dictionary<string, string> DeserializeStringMap(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string BuildWriterAiDraft(
        PodcastWriterAiScriptSession flow,
        IReadOnlyList<string> questions,
        IReadOnlyDictionary<string, string> answers)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Podcast Draft Script: {flow.Subject}");
        sb.AppendLine();
        sb.AppendLine($"Writer: {flow.WriterDisplayName}");
        sb.AppendLine($"Tone: {flow.Tone}");
        if (!string.IsNullOrWhiteSpace(flow.Audience))
        {
            sb.AppendLine($"Audience: {flow.Audience}");
        }
        if (!string.IsNullOrWhiteSpace(flow.Objective))
        {
            sb.AppendLine($"Objective: {flow.Objective}");
        }

        sb.AppendLine();
        sb.AppendLine("## Host Opening");
        sb.AppendLine($"Welcome back. Today we're unpacking {flow.Subject} and why it matters right now.");
        sb.AppendLine();
        sb.AppendLine("## Guided Talking Points");
        foreach (var question in questions)
        {
            if (answers.TryGetValue(question, out var response) && !string.IsNullOrWhiteSpace(response))
            {
                sb.AppendLine($"- **Prompt:** {question}");
                sb.AppendLine($"  - **Script note:** {response}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Segment Beat Plan");
        sb.AppendLine("1. 0:00-1:30 - Hook + context for the topic.");
        sb.AppendLine("2. 1:30-4:30 - Core argument + evidence.");
        sb.AppendLine("3. 4:30-7:00 - Counterpoint, misconception correction, and expert quote.");
        sb.AppendLine("4. 7:00-9:00 - Actionable takeaway and audience CTA.");
        sb.AppendLine();
        sb.AppendLine("## Host Close");
        sb.AppendLine("That wraps today's segment. Keep this framework in mind for the next conversation.");
        return sb.ToString().Trim();
    }

    private async Task<IActionResult> EmitUserActionAsync(string action, object request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action, payload = request, userId }, ct);

        return Ok(new { ok = true, action });
    }

    public sealed record SearchKaraokeTrackRequest(string Query, int? Limit);
    public sealed record KaraokeQueueRequest(string TrackId, string? Title, string? Artist, string? Singer);
    public sealed record KaraokePlayPauseRequest(string TrackId, bool IsPlaying);
    public sealed record KaraokeAdjustPitchRequest(string TrackId, int Semitones);
    public sealed record KaraokeTranscribeAndPlayInstrumentalRequest(
        string TrackId,
        string? Source,
        string? Language,
        int? LyricsOffsetMs);
    public sealed record PodcastStartRecordingRequest(string? SessionId, string? EpisodeTitle);
    public sealed record PodcastStopRecordingRequest(string? SessionId);
    public sealed record PodcastChapterMarkerRequest(string? SessionId, string Title, string? Summary);
    public sealed record PodcastPlayEpisodeRequest(string EpisodeId);
    public sealed record PodcastAddMemberRequest(string? SessionId, string DisplayName, string Role);
    public sealed record PodcastWriterAiStartRequest(
        string? SessionId,
        Guid? MemberId,
        string? WriterDisplayName,
        string Subject,
        string? Objective,
        string? Audience,
        string? Tone,
        int? DeliveryIntervalMinutes);
    public sealed record PodcastWriterAiAnswersRequest(Guid FlowId, Dictionary<string, string>? Answers);
    public sealed record PodcastWriterAiApproveRequest(Guid FlowId, string? EditedScript);
    public sealed record PodcastWriterAiDispatchRequest(Guid? FlowId, int? MaxItems);
    public sealed record LiveToggleRequest(Guid StreamId, bool? IsLive);
    public sealed record LiveSwitchSceneRequest(Guid StreamId, string Scene);
    public sealed record LiveMuteMicRequest(Guid StreamId, bool Muted);
    public sealed record LivePinChatMessageRequest(Guid StreamId, string Message);

    private sealed record KaraokeAssetResolution(
        Guid TrackId,
        string Source,
        string Title,
        string? Artist,
        string? Url);
}
