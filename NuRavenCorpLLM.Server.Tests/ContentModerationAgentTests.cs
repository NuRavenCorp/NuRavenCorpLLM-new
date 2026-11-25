using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NuRavenCorpLLM.Application.Services.Contracts;
using NuRavenCorpLLM.Application.Services.Moderation;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace NuRavenCorpLLM.Server.Tests;

public class ContentModerationAgentTests
{
    private readonly IConfiguration _config;
    private readonly HttpClient _http;
    private readonly ContentModerationAgent _agent;

    public ContentModerationAgentTests()
    {
        _config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        _http = new HttpClient();
        _agent = new ContentModerationAgent(_http, _config, NullLogger<ContentModerationAgent>.Instance);
    }

    [Theory]
    [InlineData("Late Night Comedy Club: Standup Live", "Hilarious jokes from the underground scene")]
    [InlineData("Acoustic Sunset Guitar Session", "Relaxing guitar chords recorded at sunset")]
    [InlineData("Deep Tech & Philosophy Podcast #12", "Exploring artificial intelligence governance")]
    [InlineData("Miami Beach Volleyball Finals", "Annual summer tournament with active beachwear")]
    [InlineData("Minecraft Epic Castle Speedbuild", "Building an entire medieval castle in survival mode")]
    public async Task InspectAsync_WithLaxCreativeContent_IsApproved(string title, string description)
    {
        var request = new ContentModerationRequest(
            ContentId: "cnt_101",
            Title: title,
            Description: description,
            MediaUrl: "https://spaces.wiseravenshare.com/media/clip1.mp4",
            SourceApp: "WiseRavenShare");

        var decision = await _agent.InspectAsync(request);

        Assert.True(decision.IsApproved);
        Assert.Equal("Approved", decision.ModerationStatus);
        Assert.False(decision.NudityDetected);
        Assert.True(decision.Confidence >= 0.85);
        Assert.Contains("passed moderation", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Hot XXX Leaked Video", "Description is fine")]
    [InlineData("Music Video Official", "Exclusive uncensored nude party scenes")]
    [InlineData("Summer Blog", "Check out my striptease and adult camsite")]
    public async Task InspectAsync_WithExplicitNudityKeywords_IsRejected(string title, string description)
    {
        var request = new ContentModerationRequest(
            ContentId: "cnt_102",
            Title: title,
            Description: description,
            MediaUrl: "https://spaces.wiseravenshare.com/media/clip2.mp4",
            SourceApp: "WiseRavenShare");

        var decision = await _agent.InspectAsync(request);

        Assert.False(decision.IsApproved);
        Assert.Equal("Rejected", decision.ModerationStatus);
        Assert.True(decision.NudityDetected);
        Assert.NotEmpty(decision.Flags);
        Assert.Contains("rejected", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InspectAsync_WithExplicitTag_IsRejected()
    {
        var request = new ContentModerationRequest(
            ContentId: "cnt_103",
            Title: "Innocent Looking Title",
            Description: "Regular description",
            Tags: new[] { "music", "acoustic", "nsfw", "relaxing" });

        var decision = await _agent.InspectAsync(request);

        Assert.False(decision.IsApproved);
        Assert.Equal("Rejected", decision.ModerationStatus);
        Assert.True(decision.NudityDetected);
        Assert.Contains("nsfw", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InspectFileAsync_WithCleanImage_IsApproved()
    {
        using var image = new Image<Rgba32>(100, 100);
        // Fill with blue landscape color
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                image[x, y] = new Rgba32(30, 144, 255); // DodgerBlue
            }
        }

        using var ms = new MemoryStream();
        await image.SaveAsJpegAsync(ms);
        ms.Position = 0;

        var decision = await _agent.InspectFileAsync(ms, "landscape.jpg", "image/jpeg", "Mountain Blue Skies");

        Assert.True(decision.IsApproved);
        Assert.Equal("Approved", decision.ModerationStatus);
        Assert.False(decision.NudityDetected);
        Assert.True(decision.VisualInspectionPerformed);
    }

    [Fact]
    public async Task InspectFileAsync_WithExcessiveUnclothedSkinExposure_IsQuarantined()
    {
        using var image = new Image<Rgba32>(100, 100);
        // Fill entirely with skin-tone RGB
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                image[x, y] = new Rgba32(235, 180, 140); // Standard human skin tone
            }
        }

        using var ms = new MemoryStream();
        await image.SaveAsJpegAsync(ms);
        ms.Position = 0;

        var decision = await _agent.InspectFileAsync(ms, "photo.jpg", "image/jpeg", "Portrait Exposure");

        Assert.False(decision.IsApproved);
        Assert.Equal("Quarantined", decision.ModerationStatus);
        Assert.True(decision.NudityDetected);
        Assert.Contains("quarantined", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ShareStreamContractService_WithNudity_RejectsBeforeReachingStream()
    {
        var contractService = new ShareStreamContractService(
            _http,
            _config,
            _agent,
            NullLogger<ShareStreamContractService>.Instance);

        var request = new ShareToStreamOffloadRequest(
            Title: "Explicit Adult Pornography Tape",
            AssetUrl: "https://spaces.wiseravenshare.com/video/xxx.mp4",
            TransferId: "tr_999",
            Description: "Explicit content",
            ChannelId: "default",
            DurationSeconds: 120,
            PosterUrl: null,
            Tags: new[] { "porn" });

        var result = await contractService.OffloadAsync(request);

        Assert.False(result.AcceptedByStream);
        Assert.Equal(422, result.StreamStatusCode);
        Assert.Contains("rejected", result.StreamBody, StringComparison.OrdinalIgnoreCase);
        Assert.False(result.ShareStatusCallbackSent);
    }
}
