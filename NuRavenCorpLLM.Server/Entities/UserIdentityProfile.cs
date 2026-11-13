using System.ComponentModel.DataAnnotations;

namespace NuRavenCorpLLM.Entities;

public class UserIdentityProfile : BaseEntity
{
    public Guid UserId { get; set; }

    [MaxLength(120)]
    public string? PreferredName { get; set; }

    [MaxLength(120)]
    public string? LegalName { get; set; }

    [MaxLength(120)]
    public string? Alias { get; set; }

    [MaxLength(2000)]
    public string? Notes { get; set; }

    public bool UsePreferredName { get; set; } = true;
}
