using System.ComponentModel.DataAnnotations;

namespace NuRavenCorpLLM.Entities;

public class SystemIdentityRecord : BaseEntity
{
    [MaxLength(120)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string Value { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Description { get; set; }

    public bool IsLocked { get; set; }
}
