using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;

namespace NuRavenCorpLLM.Controllers;

public record ResolvedZipLocation(string ZipCode, string City, string StateCode, double DistanceMiles);
public record PromotionResult(string PublicCdnUrl, ResolvedZipLocation? DetectedLocation);

internal static class JournalismDecisionStatus
{
    public static bool IsApproved(string decision)
        => string.Equals(decision, "APPROVE", StringComparison.OrdinalIgnoreCase)
           || string.Equals(decision, "VERIFIED", StringComparison.OrdinalIgnoreCase);
}

public sealed class SpacesMediaRetentionService
{
    private readonly IAmazonS3 _s3Client;
    private readonly string _bucketName;
    private readonly string _cdnBaseUrl;
    private readonly string _connectionString;
    private readonly string _zipTable;
    private readonly bool _supportsObjectAcl;

    public SpacesMediaRetentionService(IConfiguration config)
    {
        _bucketName = config["Spaces:BucketName"] ?? string.Empty;
        _cdnBaseUrl = (config["Spaces:CdnBaseUrl"] ?? string.Empty).TrimEnd('/');
        _connectionString = config.GetConnectionString("DefaultConnection") ?? string.Empty;
        _zipTable = ResolveZipTable(config);
        var serviceUrl = config["Spaces:ServiceUrl"] ?? "https://nyc3.digitaloceanspaces.com";
        var isCloudflareR2 = serviceUrl.Contains("cloudflarestorage.com", StringComparison.OrdinalIgnoreCase);

        var s3Config = new AmazonS3Config
        {
            ServiceURL = serviceUrl,
            // R2 endpoints are account-scoped and require path-style bucket addressing.
            ForcePathStyle = isCloudflareR2
        };
        _supportsObjectAcl = !isCloudflareR2;

        _s3Client = new AmazonS3Client(
            config["Spaces:AccessKey"] ?? string.Empty,
            config["Spaces:SecretKey"] ?? string.Empty,
            s3Config);
    }

    public async Task<PromotionResult> PromoteAndScrubWithZipAsync(string stagingKey, string contentType, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_bucketName) || string.IsNullOrWhiteSpace(_cdnBaseUrl))
            throw new InvalidOperationException("Spaces settings are not configured.");

        var fileName = Path.GetFileName(stagingKey);
        var publicKey = $"public/journalism/{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}_{fileName}";
        ResolvedZipLocation? detectedLocation = null;

        using var getResponse = await _s3Client.GetObjectAsync(_bucketName, stagingKey, ct);
        await using var cleanedStream = new MemoryStream();

        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            using var image = await Image.LoadAsync(getResponse.ResponseStream, ct);
            detectedLocation = await ResolveZipFromImageAsync(image, ct: ct);

            image.Metadata.ExifProfile = null;
            image.Metadata.XmpProfile = null;
            image.Metadata.IptcProfile = null;

            var format = image.Metadata.DecodedImageFormat
                ?? throw new InvalidOperationException("Unable to detect image format.");
            await image.SaveAsync(cleanedStream, format, ct);
            cleanedStream.Position = 0;
        }
        else if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            var tempIn = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_in{Path.GetExtension(fileName)}");
            var tempOut = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_out{Path.GetExtension(fileName)}");
            try
            {
                await using (var fs = File.Create(tempIn))
                    await getResponse.ResponseStream.CopyToAsync(fs, ct);

                var psi = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = $"-y -i \"{tempIn}\" -map_metadata -1 -c copy \"{tempOut}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg process.");
                await proc.WaitForExitAsync(ct);
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException("ffmpeg metadata scrub failed.");

                var cleanBytes = await File.ReadAllBytesAsync(tempOut, ct);
                await cleanedStream.WriteAsync(cleanBytes, ct);
                cleanedStream.Position = 0;
            }
            finally
            {
                if (File.Exists(tempIn)) File.Delete(tempIn);
                if (File.Exists(tempOut)) File.Delete(tempOut);
            }
        }
        else
        {
            await getResponse.ResponseStream.CopyToAsync(cleanedStream, ct);
            cleanedStream.Position = 0;
        }

        var putRequest = new PutObjectRequest
        {
            BucketName = _bucketName,
            Key = publicKey,
            InputStream = cleanedStream,
            ContentType = contentType
        };
        if (_supportsObjectAcl)
        {
            putRequest.CannedACL = S3CannedACL.PublicRead;
        }

        await _s3Client.PutObjectAsync(putRequest, ct);

        await DeleteStagingObjectAsync(stagingKey, ct);
        return new PromotionResult($"{_cdnBaseUrl}/{publicKey}", detectedLocation);
    }

    public async Task DeleteStagingObjectAsync(string stagingKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_bucketName))
            return;

        await _s3Client.DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = _bucketName,
            Key = stagingKey
        }, ct);
    }

    public async Task<ResolvedZipLocation?> ResolveZipFromImageAsync(Image image, double maxRadiusMiles = 25.0, CancellationToken ct = default)
    {
        var exif = image.Metadata.ExifProfile;
        if (exif is null || string.IsNullOrWhiteSpace(_connectionString))
            return null;

        if (!exif.TryGetValue(ExifTag.GPSLatitude, out IExifValue<Rational[]>? latTag) ||
            !exif.TryGetValue(ExifTag.GPSLatitudeRef, out IExifValue<string>? latRefTag) ||
            !exif.TryGetValue(ExifTag.GPSLongitude, out IExifValue<Rational[]>? lonTag) ||
            !exif.TryGetValue(ExifTag.GPSLongitudeRef, out IExifValue<string>? lonRefTag) ||
            latTag?.Value is null || lonTag?.Value is null ||
            string.IsNullOrWhiteSpace(latRefTag?.Value) || string.IsNullOrWhiteSpace(lonRefTag?.Value))
        {
            return null;
        }

        var latitude = ConvertDmsToDecimal(latTag.Value, latRefTag.Value);
        var longitude = ConvertDmsToDecimal(lonTag.Value, lonRefTag.Value);
        if (!latitude.HasValue || !longitude.HasValue)
            return null;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var sql = $@"
            SELECT 
                zip_code,
                city,
                state_code,
                (3959 * acos(
                    least(1.0, greatest(-1.0,
                        cos(radians(@lat)) * cos(radians(latitude)) * cos(radians(longitude) - radians(@lon)) +
                        sin(radians(@lat)) * sin(radians(latitude))
                    ))
                )) AS distance_miles
            FROM {_zipTable}
            WHERE latitude BETWEEN (@lat - 0.5) AND (@lat + 0.5)
              AND longitude BETWEEN (@lon - 0.5) AND (@lon + 0.5)
            ORDER BY distance_miles ASC
            LIMIT 1;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("lat", latitude.Value);
        cmd.Parameters.AddWithValue("lon", longitude.Value);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var distance = reader.IsDBNull(3) ? double.MaxValue : reader.GetDouble(3);
        if (distance > maxRadiusMiles)
            return null;

        return new ResolvedZipLocation(
            reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
            reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
            reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
            Math.Round(distance, 2));
    }

    private static double? ConvertDmsToDecimal(Rational[] dms, string hemisphereRef)
    {
        if (dms.Length < 3 || string.IsNullOrWhiteSpace(hemisphereRef))
            return null;

        var degrees = dms[0].ToDouble();
        var minutes = dms[1].ToDouble();
        var seconds = dms[2].ToDouble();
        if (double.IsNaN(degrees) || double.IsNaN(minutes) || double.IsNaN(seconds))
            return null;

        var decimalDegrees = degrees + (minutes / 60.0) + (seconds / 3600.0);
        var refUpper = hemisphereRef.Trim().ToUpperInvariant();
        if (refUpper is "S" or "W")
            decimalDegrees = -decimalDegrees;

        return decimalDegrees;
    }

    private static string ResolveZipTable(IConfiguration config)
    {
        var raw = config["Journalism:ZipTable"] ?? "your_radio_zip_table";
        if (!Regex.IsMatch(raw, "^[a-zA-Z_][a-zA-Z0-9_\\.]*$"))
            throw new InvalidOperationException("Journalism:ZipTable contains invalid characters.");
        return raw;
    }
}

public record MediaVerificationDto(
    string Decision,
    double ConfidenceScore,
    List<string> Flags,
    string? RejectionReason,
    string UserFeedback,
    string MediaTranscript,
    string VisualSummary,
    string PipelineUsed);

public sealed class MediaPipelineService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<MediaPipelineService> _logger;

    public MediaPipelineService(IHttpClientFactory httpClientFactory, IConfiguration config, ILogger<MediaPipelineService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    public async Task<MediaVerificationDto> ProcessUploadWithFailoverAsync(
        IFormFile file,
        string userCaption,
        Func<IFormFile, string, Task<MediaVerificationDto>> primaryPipeline,
        CancellationToken ct = default)
    {
        try
        {
            return await primaryPipeline(file, userCaption);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Primary media pipeline failed; falling back to FastAPI worker.");
            var fastApiUrl = _config["FastApi:BaseUrl"] ?? "http://127.0.0.1:8000";
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(65);

            using var form = new MultipartFormDataContent();
            await using var fileStream = file.OpenReadStream();
            var streamContent = new StreamContent(fileStream);
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType ?? "application/octet-stream");
            form.Add(streamContent, "file", file.FileName);
            form.Add(new StringContent(userCaption), "user_caption");

            var response = await client.PostAsync($"{fastApiUrl}/api/journalism/backup-media/verify", form, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<MediaVerificationDto>(cancellationToken: ct)
                   ?? throw new InvalidOperationException("Backup pipeline returned empty response.");
        }
    }
}

[ApiController]
[Route("api/journalism")]
[Authorize]
public sealed class JournalismController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;

    public JournalismController(IHttpClientFactory httpClientFactory, IConfiguration config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
    }

    [HttpPost("assist")]
    public async Task<IActionResult> AssistDraft([FromBody] DraftAssistRequest request, CancellationToken ct)
    {
        var fastApiUrl = _config["FastApi:BaseUrl"] ?? "http://127.0.0.1:8000";
        var client = _httpClientFactory.CreateClient();
        var fastApiPayload = new
        {
            headline = request.Headline,
            draft_text = request.DraftText,
            media_transcript = request.MediaTranscript,
            visual_summary = request.VisualSummary
        };
        var response = await client.PostAsJsonAsync($"{fastApiUrl}/api/journalism/review-draft", fastApiPayload, ct);
        if (!response.IsSuccessStatusCode)
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Editorial AI service is currently unavailable." });

        var result = await response.Content.ReadFromJsonAsync<DraftAssistResponse>(cancellationToken: ct);
        return Ok(result);
    }

    [HttpPost("publish")]
    public async Task<IActionResult> PublishStory([FromBody] PublishStoryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PublishedHeadline) || string.IsNullOrWhiteSpace(request.PublishedBodyText))
            return BadRequest(new { message = "Headline and story body are required." });

        var authorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(authorUserId))
            return Unauthorized();

        // Auto-detect bot authors: cross-app-tokens for bots produce emails in
        // the *.nr-xapp.internal domain with source app "wiseravenshare-bot".
        var authorEmail = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        var isBot = authorEmail.EndsWith(".nr-xapp.internal", StringComparison.OrdinalIgnoreCase)
                 || authorEmail.Contains("wiseravenshare-bot", StringComparison.OrdinalIgnoreCase);

        var connectionString = _config.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Database connection is not configured." });

        var zipTable = _config["Journalism:ZipTable"] ?? "your_radio_zip_table";
        if (!Regex.IsMatch(zipTable, "^[a-zA-Z_][a-zA-Z0-9_\\.]*$"))
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Journalism:ZipTable has invalid format." });

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            string? publicMediaUrl = null;
            if (request.MediaSubmissionId.HasValue)
            {
                const string mediaSql = """
                    SELECT public_cdn_url, decision
                    FROM journalism_media_submissions
                    WHERE id = @mediaId AND user_id = @userId;
                    """;
                await using var mediaCmd = new NpgsqlCommand(mediaSql, conn, tx);
                mediaCmd.Parameters.AddWithValue("mediaId", request.MediaSubmissionId.Value);
                mediaCmd.Parameters.AddWithValue("userId", authorUserId);
                await using var reader = await mediaCmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return BadRequest(new { message = "Attached media submission not found." });

                var decision = reader.GetString(1);
                if (!JournalismDecisionStatus.IsApproved(decision))
                    return BadRequest(new { message = $"Cannot publish with media in '{decision}' state." });

                publicMediaUrl = reader.IsDBNull(0) ? null : reader.GetString(0);
                await reader.CloseAsync();
            }

            string? city = null;
            string? stateCode = null;
            if (!string.IsNullOrWhiteSpace(request.ZipCode))
            {
                var zipLookupSql = $"SELECT city, state_code FROM {zipTable} WHERE zip_code = @zip;";
                await using var zCmd = new NpgsqlCommand(zipLookupSql, conn, tx);
                zCmd.Parameters.AddWithValue("zip", request.ZipCode.Trim());
                await using var zr = await zCmd.ExecuteReaderAsync(ct);
                if (await zr.ReadAsync(ct))
                {
                    city = zr.IsDBNull(0) ? null : zr.GetString(0);
                    stateCode = zr.IsDBNull(1) ? null : zr.GetString(1);
                }
                await zr.CloseAsync();
            }

            var newArticleId = Guid.NewGuid();
            var authorDisplayName = User.FindFirstValue(ClaimTypes.Name)
                                 ?? User.FindFirstValue("name")
                                 ?? "Anonymous";
            const string insertArticleSql = """
                INSERT INTO journalism_articles (
                    id, author_user_id, author_display_name, media_submission_id, headline, body_text,
                    public_media_url, zip_code, city, state_code,
                    ai_assisted, accepted_edits_count, is_bot, published_at
                )
                VALUES (
                    @id, @authorId, @authorDisplayName, @mediaId, @headline, @body,
                    @mediaUrl, @zip, @city, @state,
                    @aiAssisted, @editsCount, @isBot, NOW()
                );
                """;
            await using (var articleCmd = new NpgsqlCommand(insertArticleSql, conn, tx))
            {
                articleCmd.Parameters.AddWithValue("id", newArticleId);
                articleCmd.Parameters.AddWithValue("authorId", authorUserId);
                articleCmd.Parameters.AddWithValue("authorDisplayName", authorDisplayName);
                articleCmd.Parameters.AddWithValue("mediaId", (object?)request.MediaSubmissionId ?? DBNull.Value);
                articleCmd.Parameters.AddWithValue("headline", request.PublishedHeadline.Trim());
                articleCmd.Parameters.AddWithValue("body", request.PublishedBodyText.Trim());
                articleCmd.Parameters.AddWithValue("mediaUrl", (object?)publicMediaUrl ?? DBNull.Value);
                articleCmd.Parameters.AddWithValue("zip", (object?)request.ZipCode?.Trim() ?? DBNull.Value);
                articleCmd.Parameters.AddWithValue("city", (object?)city ?? DBNull.Value);
                articleCmd.Parameters.AddWithValue("state", (object?)stateCode ?? DBNull.Value);
                articleCmd.Parameters.AddWithValue("aiAssisted", request.AcceptedEditsCount > 0);
                articleCmd.Parameters.AddWithValue("editsCount", request.AcceptedEditsCount);
                articleCmd.Parameters.AddWithValue("isBot", isBot);
                await articleCmd.ExecuteNonQueryAsync(ct);
            }

            const string insertAuditSql = """
                INSERT INTO journalism_article_audit_logs (
                    article_id, media_submission_id, author_user_id,
                    raw_headline, raw_draft_text, published_headline, published_body_text,
                    ai_suggestions_json, accepted_edits_count, headline_match_score, created_at
                )
                VALUES (
                    @articleId, @mediaId, @authorId,
                    @rawHeadline, @rawDraft, @pubHeadline, @pubBody,
                    @aiJson, @editsCount, @matchScore, NOW()
                );
                """;
            var aiJsonString = request.AiSuggestionsSnapshot is not null
                ? JsonSerializer.Serialize(request.AiSuggestionsSnapshot)
                : "{}";
            await using (var auditCmd = new NpgsqlCommand(insertAuditSql, conn, tx))
            {
                auditCmd.Parameters.AddWithValue("articleId", newArticleId);
                auditCmd.Parameters.AddWithValue("mediaId", (object?)request.MediaSubmissionId ?? DBNull.Value);
                auditCmd.Parameters.AddWithValue("authorId", authorUserId);
                auditCmd.Parameters.AddWithValue("rawHeadline", (request.RawHeadline ?? request.PublishedHeadline).Trim());
                auditCmd.Parameters.AddWithValue("rawDraft", (request.RawDraftText ?? request.PublishedBodyText).Trim());
                auditCmd.Parameters.AddWithValue("pubHeadline", request.PublishedHeadline.Trim());
                auditCmd.Parameters.AddWithValue("pubBody", request.PublishedBodyText.Trim());
                auditCmd.Parameters.Add(new NpgsqlParameter("aiJson", NpgsqlDbType.Jsonb) { Value = aiJsonString });
                auditCmd.Parameters.AddWithValue("editsCount", request.AcceptedEditsCount);
                auditCmd.Parameters.AddWithValue("matchScore", (object?)request.HeadlineMatchScore ?? DBNull.Value);
                await auditCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return Ok(new
            {
                articleId = newArticleId,
                publicMediaUrl,
                message = "Story published with Truth-in-Billing audit receipt."
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Failed to publish story.", detail = ex.Message });
        }
    }
}

[ApiController]
[Route("api/journalism/transparency")]
[AllowAnonymous]
public sealed class TransparencyController : ControllerBase
{
    private readonly string _connectionString;

    public TransparencyController(IConfiguration config)
    {
        _connectionString = config.GetConnectionString("DefaultConnection") ?? string.Empty;
    }

    [HttpGet("{articleId:guid}")]
    public async Task<IActionResult> GetArticleReceipt(Guid articleId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        const string sql = """
            SELECT
                a.article_id, a.raw_headline, a.raw_draft_text,
                a.published_headline, a.published_body_text,
                a.accepted_edits_count, a.headline_match_score, a.created_at,
                m.decision, m.pipeline_used, (m.reviewed_by_admin_id IS NOT NULL), m.visual_summary
            FROM journalism_article_audit_logs a
            LEFT JOIN journalism_media_submissions m ON a.media_submission_id = m.id
            WHERE a.article_id = @articleId
            ORDER BY a.created_at DESC
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("articleId", articleId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return NotFound();

        return Ok(new
        {
            articleId = reader.GetGuid(0),
            rawHeadline = reader.GetString(1),
            rawDraftText = reader.GetString(2),
            publishedHeadline = reader.GetString(3),
            publishedBodyText = reader.GetString(4),
            acceptedEditsCount = reader.GetInt32(5),
            headlineMatchScore = reader.IsDBNull(6) ? (double?)null : Convert.ToDouble(reader.GetValue(6)),
            publishedAt = reader.GetDateTime(7),
            mediaStatus = reader.IsDBNull(8) ? "TEXT_ONLY_REPORT" : reader.GetString(8),
            verificationPipeline = reader.IsDBNull(9) ? "none" : reader.GetString(9),
            humanVerified = !reader.IsDBNull(10) && reader.GetBoolean(10),
            visualSummary = reader.IsDBNull(11) ? null : reader.GetString(11),
            exifMetadataScrubbed = !reader.IsDBNull(8) && JournalismDecisionStatus.IsApproved(reader.GetString(8))
        });
    }
}

[ApiController]
[Route("api/journalism/feed")]
public sealed class JournalismFeedController : ControllerBase
{
    private readonly string _connectionString;
    private readonly string _zipTable;
    private readonly IConfiguration _config;

    public JournalismFeedController(IConfiguration config)
    {
        _config = config;
        _connectionString = config.GetConnectionString("DefaultConnection") ?? string.Empty;
        _zipTable = config["Journalism:ZipTable"] ?? "your_radio_zip_table";
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GetFeed([FromQuery] string scope = "local", [FromQuery] string? zip = null, [FromQuery] int radiusMiles = 15, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 5, 50);
        var offset = (page - 1) * pageSize;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var articles = new List<object>();
        string? resolvedLocationLabel = null;

        if (scope.Equals("local", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(zip))
        {
            var cleanZip = zip.Trim()[..Math.Min(5, zip.Trim().Length)];
            double? lat = null;
            double? lon = null;

            var zipSql = $"SELECT city, state_code, latitude, longitude FROM {_zipTable} WHERE zip_code = @zip;";
            await using (var zipCmd = new NpgsqlCommand(zipSql, conn))
            {
                zipCmd.Parameters.AddWithValue("zip", cleanZip);
                await using var zr = await zipCmd.ExecuteReaderAsync(ct);
                if (await zr.ReadAsync(ct))
                {
                    resolvedLocationLabel = $"{zr.GetString(0)}, {zr.GetString(1)} ({cleanZip})";
                    lat = zr.IsDBNull(2) ? null : zr.GetDouble(2);
                    lon = zr.IsDBNull(3) ? null : zr.GetDouble(3);
                }
            }

            var localSql = lat.HasValue && lon.HasValue
                ? $"""
                   SELECT a.id, a.headline, a.body_text, a.public_media_url, a.zip_code, a.city, a.state_code,
                          a.ai_assisted, a.accepted_edits_count, a.promoted_to_main_feed, a.upvotes, a.promoted_at, a.published_at,
                          (m.reviewed_by_admin_id IS NOT NULL) AS human_verified,
                          (3959 * acos(least(1.0, greatest(-1.0,
                           cos(radians(@lat)) * cos(radians(z.latitude)) * cos(radians(z.longitude) - radians(@lon)) +
                           sin(radians(@lat)) * sin(radians(z.latitude))
                          )))) AS distance_miles,
                          a.is_bot, a.comment_count, a.author_display_name
                   FROM journalism_articles a
                   LEFT JOIN {_zipTable} z ON a.zip_code = z.zip_code
                   LEFT JOIN journalism_media_submissions m ON a.media_submission_id = m.id
                   WHERE a.zip_code = @zip
                      OR (z.latitude IS NOT NULL AND
                          (3959 * acos(least(1.0, greatest(-1.0,
                           cos(radians(@lat)) * cos(radians(z.latitude)) * cos(radians(z.longitude) - radians(@lon)) +
                           sin(radians(@lat)) * sin(radians(z.latitude))
                          )))) <= @radius)
                   ORDER BY (a.zip_code = @zip) DESC, a.published_at DESC
                   LIMIT @limit OFFSET @offset;
                   """
                : """
                   SELECT a.id, a.headline, a.body_text, a.public_media_url, a.zip_code, a.city, a.state_code,
                          a.ai_assisted, a.accepted_edits_count, a.promoted_to_main_feed, a.upvotes, a.promoted_at, a.published_at,
                          (m.reviewed_by_admin_id IS NOT NULL) AS human_verified,
                          0.0 AS distance_miles,
                          a.is_bot, a.comment_count, a.author_display_name
                   FROM journalism_articles a
                   LEFT JOIN journalism_media_submissions m ON a.media_submission_id = m.id
                   WHERE a.zip_code = @zip
                   ORDER BY a.published_at DESC
                   LIMIT @limit OFFSET @offset;
                   """;

            await using var cmd = new NpgsqlCommand(localSql, conn);
            cmd.Parameters.AddWithValue("zip", cleanZip);
            if (lat.HasValue && lon.HasValue)
            {
                cmd.Parameters.AddWithValue("lat", lat.Value);
                cmd.Parameters.AddWithValue("lon", lon.Value);
                cmd.Parameters.AddWithValue("radius", radiusMiles);
            }
            cmd.Parameters.AddWithValue("limit", pageSize);
            cmd.Parameters.AddWithValue("offset", offset);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                articles.Add(MapArticle(reader));
        }
        else
        {
            resolvedLocationLabel = "United States (National)";
            const string nationalSql = """
                SELECT a.id, a.headline, a.body_text, a.public_media_url, a.zip_code, a.city, a.state_code,
                       a.ai_assisted, a.accepted_edits_count, a.promoted_to_main_feed, a.upvotes, a.promoted_at, a.published_at,
                       (m.reviewed_by_admin_id IS NOT NULL) AS human_verified,
                       NULL::double precision AS distance_miles,
                       a.is_bot, a.comment_count, a.author_display_name
                FROM journalism_articles a
                LEFT JOIN journalism_media_submissions m ON a.media_submission_id = m.id
                ORDER BY a.promoted_to_main_feed DESC, a.published_at DESC
                LIMIT @limit OFFSET @offset;
                """;
            await using var cmd = new NpgsqlCommand(nationalSql, conn);
            cmd.Parameters.AddWithValue("limit", pageSize);
            cmd.Parameters.AddWithValue("offset", offset);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                articles.Add(MapArticle(reader));
        }

        return Ok(new { scope = scope.ToLowerInvariant(), locationLabel = resolvedLocationLabel ?? zip ?? "National", articles });
    }

    [HttpPost("{id:guid}/upvote")]
    [Authorize]
    public async Task<IActionResult> ToggleUpvote(Guid id, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Unauthorized();

        var threshold = _config.GetValue<int?>("Journalism:MainFeedPromotionThreshold") ?? 10;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            const string checkSql = """
                SELECT 1 FROM journalism_article_upvotes
                WHERE article_id = @articleId AND user_id = @userId;
                """;

            bool alreadyUpvoted;
            await using (var checkCmd = new NpgsqlCommand(checkSql, conn, tx))
            {
                checkCmd.Parameters.AddWithValue("articleId", id);
                checkCmd.Parameters.AddWithValue("userId", userId);
                alreadyUpvoted = (await checkCmd.ExecuteScalarAsync(ct)) is not null;
            }

            var delta = alreadyUpvoted ? -1 : 1;
            var voteSql = alreadyUpvoted
                ? """
                  DELETE FROM journalism_article_upvotes
                  WHERE article_id = @articleId AND user_id = @userId;
                  """
                : """
                  INSERT INTO journalism_article_upvotes (article_id, user_id)
                  VALUES (@articleId, @userId);
                  """;
            await using (var voteCmd = new NpgsqlCommand(voteSql, conn, tx))
            {
                voteCmd.Parameters.AddWithValue("articleId", id);
                voteCmd.Parameters.AddWithValue("userId", userId);
                await voteCmd.ExecuteNonQueryAsync(ct);
            }

            const string updateSql = """
                UPDATE journalism_articles
                SET upvotes = GREATEST(0, upvotes + @delta),
                    promoted_to_main_feed = CASE
                        WHEN (upvotes + @delta) >= @threshold THEN TRUE
                        ELSE promoted_to_main_feed
                    END,
                    promoted_at = CASE
                        WHEN promoted_to_main_feed = FALSE AND (upvotes + @delta) >= @threshold THEN NOW()
                        ELSE promoted_at
                    END
                WHERE id = @articleId
                RETURNING upvotes, promoted_to_main_feed;
                """;
            await using var updCmd = new NpgsqlCommand(updateSql, conn, tx);
            updCmd.Parameters.AddWithValue("delta", delta);
            updCmd.Parameters.AddWithValue("threshold", threshold);
            updCmd.Parameters.AddWithValue("articleId", id);

            await using var reader = await updCmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                await tx.RollbackAsync(ct);
                return NotFound(new { message = "Article not found." });
            }

            var updatedUpvotes = reader.GetInt32(0);
            var isPromoted = reader.GetBoolean(1);
            await reader.CloseAsync();

            await tx.CommitAsync(ct);
            return Ok(new
            {
                articleId = id,
                upvoted = !alreadyUpvoted,
                upvotes = updatedUpvotes,
                promotedToMainFeed = isPromoted,
                promotionThreshold = threshold
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Could not process upvote.", detail = ex.Message });
        }
    }

    [HttpPost("{id:guid}/promote")]
    [Authorize(Roles = "Admin,Moderator")]
    public async Task<IActionResult> PromoteToMainFeed(Guid id, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string sql = """
            UPDATE journalism_articles
            SET promoted_to_main_feed = TRUE,
                promoted_at = COALESCE(promoted_at, NOW())
            WHERE id = @articleId
            RETURNING id;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("articleId", id);
        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is null)
            return NotFound(new { message = "Article not found." });

        return Ok(new { articleId = id, promotedToMainFeed = true });
    }

    // ── Comments ──────────────────────────────────────────────────────────────

    [HttpPost("{id:guid}/comment")]
    [Authorize]
    public async Task<IActionResult> AddComment(Guid id, [FromBody] AddCommentRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 2000)
            return BadRequest(new { message = "Comment must be between 1 and 2000 characters." });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Unauthorized();

        var jwtDisplayName = User.FindFirstValue(ClaimTypes.Name)
                          ?? User.FindFirstValue("name")
                          ?? User.FindFirstValue(ClaimTypes.Email)
                          ?? "Anonymous";
        var displayName = !string.IsNullOrWhiteSpace(request.DisplayName)
            ? request.DisplayName.Trim()[..Math.Min(200, request.DisplayName.Trim().Length)]
            : jwtDisplayName;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string checkSql = "SELECT 1 FROM journalism_articles WHERE id = @id;";
        await using (var chk = new NpgsqlCommand(checkSql, conn))
        {
            chk.Parameters.AddWithValue("id", id);
            if (await chk.ExecuteScalarAsync(ct) is null)
                return NotFound(new { message = "Article not found." });
        }

        const string insertSql = """
            INSERT INTO journalism_article_comments
                (article_id, author_user_id, author_display_name, body, is_bot)
            VALUES (@articleId, @userId, @displayName, @body, @isBot)
            RETURNING id, created_at;
            """;
        await using var cmd = new NpgsqlCommand(insertSql, conn);
        cmd.Parameters.AddWithValue("articleId", id);
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.AddWithValue("displayName", displayName);
        cmd.Parameters.AddWithValue("body", request.Body.Trim());
        cmd.Parameters.AddWithValue("isBot", request.IsBot ?? false);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Failed to save comment." });

        return Ok(new
        {
            id = reader.GetGuid(0),
            articleId = id,
            authorDisplayName = displayName,
            body = request.Body.Trim(),
            isBot = request.IsBot ?? false,
            createdAt = reader.GetDateTime(1)
        });
    }

    [HttpGet("{id:guid}/comments")]
    [AllowAnonymous]
    public async Task<IActionResult> GetComments(
        Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        page     = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 5, 100);
        var offset = (page - 1) * pageSize;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT id, author_display_name, body, is_bot, created_at
            FROM journalism_article_comments
            WHERE article_id = @articleId
            ORDER BY created_at ASC
            LIMIT @limit OFFSET @offset;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("articleId", id);
        cmd.Parameters.AddWithValue("limit", pageSize);
        cmd.Parameters.AddWithValue("offset", offset);

        var comments = new List<object>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            comments.Add(new
            {
                id                = reader.GetGuid(0),
                authorDisplayName = reader.GetString(1),
                body              = reader.GetString(2),
                isBot             = reader.GetBoolean(3),
                createdAt         = reader.GetDateTime(4)
            });
        }
        return Ok(new { articleId = id, page, pageSize, comments });
    }

    private static object MapArticle(NpgsqlDataReader r) => new
    {
        id = r.GetGuid(0),
        headline = r.GetString(1),
        bodyText = r.GetString(2),
        publicMediaUrl = r.IsDBNull(3) ? null : r.GetString(3),
        zipCode = r.IsDBNull(4) ? null : r.GetString(4),
        city = r.IsDBNull(5) ? null : r.GetString(5),
        stateCode = r.IsDBNull(6) ? null : r.GetString(6),
        aiAssisted = r.GetBoolean(7),
        acceptedEditsCount = r.GetInt32(8),
        promotedToMainFeed = r.GetBoolean(9),
        upvotes = r.GetInt32(10),
        promotedAt = r.IsDBNull(11) ? (DateTime?)null : r.GetDateTime(11),
        publishedAt = r.GetDateTime(12),
        humanVerified = !r.IsDBNull(13) && r.GetBoolean(13),
        distanceMiles = r.IsDBNull(14) ? (double?)null : Math.Round(r.GetDouble(14), 1),
        isBot = r.GetBoolean(15),
        commentCount = r.GetInt32(16),
        authorDisplayName = r.IsDBNull(17) || string.IsNullOrWhiteSpace(r.GetString(17))
            ? "Anonymous"
            : r.GetString(17),
    };
}

[ApiController]
[Route("api/admin/moderation")]
[Authorize(Roles = "Admin,Moderator")]
public sealed class AdminModerationController : ControllerBase
{
    private readonly string _connectionString;
    private readonly SpacesMediaRetentionService _spacesService;
    private readonly IConfiguration _config;

    public AdminModerationController(IConfiguration config, SpacesMediaRetentionService spacesService)
    {
        _config = config;
        _connectionString = config.GetConnectionString("DefaultConnection") ?? string.Empty;
        _spacesService = spacesService;
    }

    [HttpGet("pending")]
    public async Task<IActionResult> GetPendingQueue(CancellationToken ct)
    {
        var items = new List<object>();
        var spacesBaseUrl = (_config["Spaces:ServiceUrl"] ?? string.Empty).TrimEnd('/');
        var bucketName = _config["Spaces:BucketName"] ?? string.Empty;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        const string sql = """
            SELECT id, user_id, staging_key, content_type, user_caption,
                   confidence_score, flags::text, media_transcript, visual_summary,
                   pipeline_used, created_at
            FROM journalism_media_submissions
            WHERE decision IN ('HOLD_FOR_HUMAN', 'UNDER_REVIEW')
            ORDER BY created_at ASC
            LIMIT 50;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var stagingKey = reader.GetString(2);
            items.Add(new
            {
                id = reader.GetGuid(0),
                userId = reader.GetString(1),
                stagingPreviewUrl = $"{spacesBaseUrl}/{bucketName}/{stagingKey}",
                contentType = reader.GetString(3),
                userCaption = reader.GetString(4),
                confidenceScore = Convert.ToDouble(reader.GetValue(5)),
                flagsJson = reader.GetString(6),
                mediaTranscript = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                visualSummary = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                pipelineUsed = reader.GetString(9),
                createdAt = reader.GetDateTime(10)
            });
        }

        return Ok(items);
    }

    [HttpPost("{id:guid}/decide")]
    public async Task<IActionResult> DecideSubmission(Guid id, [FromBody] AdminDecisionRequest request, CancellationToken ct)
    {
        var adminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "system_admin";
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string selectSql = """
            SELECT staging_key, content_type
            FROM journalism_media_submissions
            WHERE id = @id;
            """;
        await using var selectCmd = new NpgsqlCommand(selectSql, conn);
        selectCmd.Parameters.AddWithValue("id", id);
        await using var reader = await selectCmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return NotFound();

        var stagingKey = reader.GetString(0);
        var contentType = reader.GetString(1);
        await reader.CloseAsync();

        if (request.Approve)
        {
            var promo = await _spacesService.PromoteAndScrubWithZipAsync(stagingKey, contentType, ct);
            const string approveSql = """
                UPDATE journalism_media_submissions
                SET decision = 'VERIFIED',
                    public_cdn_url = @publicUrl,
                    reviewed_by_admin_id = @adminId,
                    reviewed_at = NOW()
                WHERE id = @id;
                """;
            await using var updateCmd = new NpgsqlCommand(approveSql, conn);
            updateCmd.Parameters.AddWithValue("publicUrl", promo.PublicCdnUrl);
            updateCmd.Parameters.AddWithValue("adminId", adminId);
            updateCmd.Parameters.AddWithValue("id", id);
            await updateCmd.ExecuteNonQueryAsync(ct);
            return Ok(new { status = "VERIFIED", publicCdnUrl = promo.PublicCdnUrl, detectedLocation = promo.DetectedLocation });
        }

        await _spacesService.DeleteStagingObjectAsync(stagingKey, ct);
        const string rejectSql = """
            UPDATE journalism_media_submissions
            SET decision = 'REJECT',
                rejection_reason = @reason,
                reviewed_by_admin_id = @adminId,
                reviewed_at = NOW()
            WHERE id = @id;
            """;
        await using (var updateCmd = new NpgsqlCommand(rejectSql, conn))
        {
            updateCmd.Parameters.AddWithValue("reason", request.RejectionReason ?? "Rejected by moderator.");
            updateCmd.Parameters.AddWithValue("adminId", adminId);
            updateCmd.Parameters.AddWithValue("id", id);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }
        return Ok(new { status = "REJECTED" });
    }
}

public record DraftAssistRequest(string Headline, string DraftText, string? MediaTranscript, string? VisualSummary);
public record GrammarFix(string Original, string Suggested, string Reason);
public record TruthFlag(string Sentence, string Warning);
public record DraftAssistResponse(List<GrammarFix> GrammarFixes, List<TruthFlag> TruthFlags, double HeadlineMatchScore);
public record PublishStoryRequest(
    Guid? MediaSubmissionId,
    string? ZipCode,
    string? RawHeadline,
    string? RawDraftText,
    string PublishedHeadline,
    string PublishedBodyText,
    int AcceptedEditsCount,
    double? HeadlineMatchScore,
    object? AiSuggestionsSnapshot);
public record AdminDecisionRequest(bool Approve, string? RejectionReason);
public record AddCommentRequest(string Body, string? DisplayName = null, bool? IsBot = null);
