namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Represents a single implementation phase parsed from a project <c>PLAN.md</c> document.
/// </summary>
/// <param name="PhaseNumber">1-based ordinal number identifying the phase.</param>
/// <param name="Title">Human-readable title of the phase.</param>
/// <param name="Deliverables">Ordered list of deliverables scoped to this phase.</param>
/// <param name="RequiredTests">Ordered list of required automated tests scoped to this phase.</param>
/// <param name="Status">Current execution status of the phase.</param>
public sealed record PlanPhaseDto(
    int PhaseNumber,
    string Title,
    IReadOnlyList<string> Deliverables,
    IReadOnlyList<string> RequiredTests,
    PlanPhaseStatus Status = PlanPhaseStatus.Pending);
