namespace HRM.Application.Features.PLM.SampleRequests.Services.Workflow;

/// <summary>Explicit release switch; missing configuration disables the entire feedback backlog workflow.</summary>
public sealed class SampleFeedbackFeatureOptions
{
    public const string SectionName = "SampleFeedbackFollowUp";
    public bool Enabled { get; set; } = false;
}
