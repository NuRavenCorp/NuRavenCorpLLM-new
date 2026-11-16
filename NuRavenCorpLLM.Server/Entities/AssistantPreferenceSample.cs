namespace NuRavenCorpLLM.Entities;

public class AssistantPreferenceSample : BaseEntity
{
    public Guid? UserId { get; set; }
    public Guid? ConversationId { get; set; }
    public Guid? MessageId { get; set; }

    public string Prompt { get; set; } = string.Empty;
    public string ChosenResponse { get; set; } = string.Empty;
    public string RejectedResponse { get; set; } = string.Empty;

    public string Source { get; set; } = "feedback";
    public float? PreferenceStrength { get; set; }

    public bool IsUsedInTraining { get; set; }
    public DateTime? UsedInTrainingAt { get; set; }
    public string? TrainingBatchId { get; set; }
}
