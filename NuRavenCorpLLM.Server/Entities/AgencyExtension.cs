using System.ComponentModel.DataAnnotations;

namespace NuRavenCorpLLM.Entities;

public class AgencyExtension : BaseEntity
{
    [MaxLength(80)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(120)]
    public string DisplayName { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string? BaseUrl { get; set; }

    [MaxLength(200)]
    public string RouterPath { get; set; } = "/agent/router/execute";

    [MaxLength(200)]
    public string SchemaPath { get; set; } = "/agent/router/schemas";

    [MaxLength(4000)]
    public string? MetadataJson { get; set; }

    public bool IsEnabled { get; set; } = true;
    public bool IsAgencyExtension { get; set; } = true;
    public DateTime? LastHealthyAt { get; set; }
}
