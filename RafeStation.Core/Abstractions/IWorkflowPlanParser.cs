using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Deterministically parses project Markdown implementation plans (<c>PLAN.md</c>)
/// into structured <see cref="PlanPhaseDto"/> definitions without invoking an LLM.
/// </summary>
public interface IWorkflowPlanParser
{
    /// <summary>
    /// Parses Markdown plan content into an ordered list of implementation phases.
    /// </summary>
    /// <param name="planMarkdown">Raw Markdown content of the implementation plan.</param>
    /// <returns>
    /// A result containing the ordered collection of parsed phases on success,
    /// or a descriptive failure if no valid phases are found.
    /// </returns>
    Result<IReadOnlyList<PlanPhaseDto>> Parse(string planMarkdown);
}
