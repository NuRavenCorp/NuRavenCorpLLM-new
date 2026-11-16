// Application/Services/Ai/DataSources/PostsDataSource.cs
using NuRavenCorpLLM.Infrastructure.Data;

namespace NuRavenCorpLLM.Entities.Ai.DataSources;

public class PostsDataSource : IDataSourceAdapter
{
    private readonly IWiseRavenShareDb _db;

    public PostsDataSource(IWiseRavenShareDb db) => _db = db;

    public string Key => "posts";
    public string DisplayName => "Posts & Feed";
    public string[] Capabilities => new[] { "count", "top", "trend", "time_series", "distribution" };
    public string[] Metrics => new[] { "count", "likes", "reposts", "comments", "views", "engagement_rate" };
    public string[] Dimensions => new[] { "day", "author", "type", "hashtag", "truth_score_band" };

    public async Task<DataResult> QueryAsync(DataQuerySpec spec, CancellationToken ct = default)
    {
        if (!_db.IsAvailable)
            return SyntheticDataSourceBuilder.Build(Key, DisplayName, spec);

        try
        {
            return await QueryRealAsync(spec, ct);
        }
        catch
        {
            return SyntheticDataSourceBuilder.Build(Key, DisplayName, spec);
        }
    }

    private async Task<DataResult> QueryRealAsync(DataQuerySpec spec, CancellationToken ct)
    {
        var from = spec.From ?? DateTime.UtcNow.AddDays(-30);
        var to   = spec.To   ?? DateTime.UtcNow;
        var result = new DataResult { SourceKey = Key, Metric = spec.Metric ?? "count", Dimension = spec.Dimension ?? "day" };

        await using var conn = await _db.OpenAsync(ct);

        switch (spec.Intent)
        {
            case "time_series":
            case "trend":
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT date_trunc('day', "CreatedAt") AS day,
                           COUNT(*)                       AS cnt
                    FROM "Posts"
                    WHERE "IsDeleted" = false
                      AND "CreatedAt" >= @from
                      AND "CreatedAt" <  @to
                    GROUP BY 1
                    ORDER BY 1
                    """;
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("to",   to);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var points = new List<DataPoint>();
                while (await reader.ReadAsync(ct))
                    points.Add(new DataPoint(reader.GetDateTime(0).ToString("yyyy-MM-dd"), (int)reader.GetInt64(1)));
                result.Points       = points;
                result.RowsReturned = points.Count;
                result.Total        = points.Sum(p => p.Value);
                result.Summary      = $"Posts trend: {points.Count} days.";
                break;
            }

            case "top":
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT p."Id", u."DisplayName", p."LikesCount", p."ViewsCount", p."CreatedAt"
                    FROM "Posts" p
                    LEFT JOIN "Users" u ON u."Id" = p."UserId"
                    WHERE p."IsDeleted" = false
                      AND p."CreatedAt" >= @from
                    ORDER BY p."LikesCount" DESC
                    LIMIT @limit
                    """;
                cmd.Parameters.AddWithValue("from",  from);
                cmd.Parameters.AddWithValue("limit", spec.Limit > 0 ? spec.Limit : 10);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<Dictionary<string, object>>();
                var rank = 1;
                while (await reader.ReadAsync(ct))
                    rows.Add(new Dictionary<string, object>
                    {
                        ["rank"]      = rank++,
                        ["id"]        = reader.GetGuid(0).ToString(),
                        ["author"]    = reader.IsDBNull(1) ? "unknown" : reader.GetString(1),
                        ["likes"]     = reader.GetInt32(2),
                        ["views"]     = reader.GetInt32(3),
                        ["createdAt"] = reader.GetDateTime(4).ToString("O"),
                    });
                result.Rows         = rows;
                result.RowsReturned = rows.Count;
                result.Total        = rows.Count;
                result.Summary      = $"Top {rows.Count} posts by likes.";
                break;
            }

            default: // count / aggregate
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT COUNT(*) FROM "Posts"
                    WHERE "IsDeleted" = false
                      AND "CreatedAt" >= @from
                      AND "CreatedAt" <  @to
                    """;
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("to",   to);
                result.Total        = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                result.RowsReturned = 1;
                result.Summary      = $"Posts count: {result.Total:n0}.";
                break;
            }
        }

        return result;
    }
}