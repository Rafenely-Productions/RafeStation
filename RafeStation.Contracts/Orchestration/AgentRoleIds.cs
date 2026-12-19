namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Well-known role identifiers for agent prompt definitions stored under <c>.agent/roles/&lt;roleId&gt;.md</c>.
/// String identifiers are used instead of a closed enum so custom roles (such as <c>05-improver</c>)
/// can be added without breaking contracts.
/// </summary>
public static class AgentRoleIds
{
    /// <summary>
    /// Role responsible for discovery, architecture specification, and phased plan authoring.
    /// </summary>
    public const string ArchitectPlanner = "01-architect-planner";

    /// <summary>
    /// Role responsible for coordinating approved plans, gates, and phase progression.
    /// </summary>
    public const string Orchestrator = "02-orchestrator";

    /// <summary>
    /// Role responsible for implementing a single assigned phase and its automated tests.
    /// </summary>
    public const string Builder = "03-builder";

    /// <summary>
    /// Independent read-only auditor role executed in a clean context after implementation phases complete.
    /// </summary>
    public const string Reviewer = "04-reviewer";
}
