using System.Globalization;
using System.Text.RegularExpressions;
using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;

namespace RafeStation.Core.Services;

/// <summary>
/// Deterministic Markdown parser that extracts numbered implementation phases, deliverables,
/// required tests, and completion status from <c>PLAN.md</c> documents.
/// </summary>
public sealed partial class MarkdownPlanParser : IWorkflowPlanParser
{
    private enum SectionKind
    {
        Deliverables = 0,
        Tests = 1,
        Other = 2
    }

    /// <inheritdoc />
    public Result<IReadOnlyList<PlanPhaseDto>> Parse(string planMarkdown)
    {
        if (string.IsNullOrWhiteSpace(planMarkdown))
        {
            return Result<IReadOnlyList<PlanPhaseDto>>.Failure("Plan markdown content cannot be empty.");
        }

        var builders = new List<PhaseBuilder>();
        var seenPhaseNumbers = new HashSet<int>();
        PhaseBuilder? currentPhase = null;
        var currentPhaseHeadingLevel = 0;
        var subheadingSection = SectionKind.Deliverables;
        var activeSection = SectionKind.Deliverables;
        var activeLabelIndent = -1;
        var inCodeFence = false;

        var lines = planMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var rawLine in lines)
        {
            var trimmedLine = rawLine.Trim();
            if (trimmedLine.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                continue;
            }

            if (inCodeFence || string.IsNullOrWhiteSpace(trimmedLine))
            {
                continue;
            }

            var headingMatch = HeadingRegex().Match(rawLine);
            if (headingMatch.Success)
            {
                var headingLevel = headingMatch.Groups[1].Value.Length;
                var headingText = headingMatch.Groups[2].Value.Trim();

                var phaseMatch = PhaseHeadingRegex().Match(headingText);
                if (phaseMatch.Success &&
                    int.TryParse(phaseMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var phaseNumber) &&
                    phaseNumber > 0)
                {
                    if (!seenPhaseNumbers.Add(phaseNumber))
                    {
                        return Result<IReadOnlyList<PlanPhaseDto>>.Failure(
                            $"Duplicate phase number '{phaseNumber}' found in plan markdown.");
                    }

                    var titleText = phaseMatch.Groups[2].Success && !string.IsNullOrWhiteSpace(phaseMatch.Groups[2].Value)
                        ? phaseMatch.Groups[2].Value.Trim()
                        : phaseMatch.Groups[3].Success && !string.IsNullOrWhiteSpace(phaseMatch.Groups[3].Value)
                            ? phaseMatch.Groups[3].Value.Trim()
                            : headingText;

                    currentPhase = new PhaseBuilder(phaseNumber, titleText);
                    builders.Add(currentPhase);
                    currentPhaseHeadingLevel = headingLevel;
                    subheadingSection = SectionKind.Deliverables;
                    activeSection = SectionKind.Deliverables;
                    activeLabelIndent = -1;
                    continue;
                }

                if (currentPhase is not null)
                {
                    if (headingLevel <= currentPhaseHeadingLevel)
                    {
                        currentPhase = null;
                        currentPhaseHeadingLevel = 0;
                        activeLabelIndent = -1;
                    }
                    else
                    {
                        subheadingSection = ClassifySubheading(headingText);
                        activeSection = subheadingSection;
                        activeLabelIndent = -1;
                    }
                }

                continue;
            }

            if (currentPhase is null)
            {
                continue;
            }

            var listMatch = ListItemRegex().Match(rawLine);
            if (!listMatch.Success)
            {
                continue;
            }

            var indent = listMatch.Groups[1].Value.Length;
            var rawItemText = listMatch.Groups[2].Value.Trim();
            if (string.IsNullOrEmpty(rawItemText))
            {
                continue;
            }

            var hasCheckbox = false;
            var isChecked = false;
            var itemText = rawItemText;

            var checkboxMatch = CheckboxRegex().Match(rawItemText);
            if (checkboxMatch.Success)
            {
                hasCheckbox = true;
                isChecked = !string.Equals(checkboxMatch.Groups[1].Value, " ", StringComparison.Ordinal);
                itemText = checkboxMatch.Groups[2].Value.Trim();
            }

            if (string.IsNullOrEmpty(itemText))
            {
                continue;
            }

            if (!hasCheckbox)
            {
                var deliverablesLabelMatch = DeliverablesLabelRegex().Match(itemText);
                if (deliverablesLabelMatch.Success)
                {
                    activeSection = SectionKind.Deliverables;
                    activeLabelIndent = indent;
                    var inlineContent = deliverablesLabelMatch.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(inlineContent))
                    {
                        currentPhase.AddDeliverable(inlineContent, hasCheckbox: false, isChecked: false);
                    }

                    continue;
                }

                var testsLabelMatch = TestsLabelRegex().Match(itemText);
                if (testsLabelMatch.Success)
                {
                    activeSection = SectionKind.Tests;
                    activeLabelIndent = indent;
                    var inlineContent = testsLabelMatch.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(inlineContent))
                    {
                        currentPhase.AddRequiredTest(inlineContent, hasCheckbox: false, isChecked: false);
                    }

                    continue;
                }

                var metadataLabelMatch = MetadataLabelRegex().Match(itemText);
                if (metadataLabelMatch.Success)
                {
                    activeSection = SectionKind.Other;
                    activeLabelIndent = indent;
                    continue;
                }
            }

            if (activeLabelIndent >= 0 && indent <= activeLabelIndent)
            {
                activeSection = subheadingSection;
                activeLabelIndent = -1;
            }

            if (hasCheckbox)
            {
                var inlineTestsMatch = TestsLabelRegex().Match(itemText);
                if (inlineTestsMatch.Success && !string.IsNullOrWhiteSpace(inlineTestsMatch.Groups[1].Value))
                {
                    currentPhase.AddRequiredTest(inlineTestsMatch.Groups[1].Value.Trim(), hasCheckbox: true, isChecked);
                    continue;
                }

                var inlineDeliverablesMatch = DeliverablesLabelRegex().Match(itemText);
                if (inlineDeliverablesMatch.Success && !string.IsNullOrWhiteSpace(inlineDeliverablesMatch.Groups[1].Value))
                {
                    currentPhase.AddDeliverable(inlineDeliverablesMatch.Groups[1].Value.Trim(), hasCheckbox: true, isChecked);
                    continue;
                }
            }

            switch (activeSection)
            {
                case SectionKind.Tests:
                    currentPhase.AddRequiredTest(itemText, hasCheckbox, isChecked);
                    break;

                case SectionKind.Deliverables:
                    currentPhase.AddDeliverable(itemText, hasCheckbox, isChecked);
                    break;

                case SectionKind.Other:
                    break;
            }
        }

        if (builders.Count == 0)
        {
            return Result<IReadOnlyList<PlanPhaseDto>>.Failure(
                "No valid phases were found in the plan markdown. Expected headings such as '## Fase 1: ...' or '## Phase 1: ...'.");
        }

        var phases = builders
            .OrderBy(static b => b.PhaseNumber)
            .Select(static b => b.Build())
            .ToArray();

        return Result<IReadOnlyList<PlanPhaseDto>>.Success(phases);
    }

    private static SectionKind ClassifySubheading(string headingText)
    {
        if (headingText.Contains("prueba", StringComparison.OrdinalIgnoreCase) ||
            headingText.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            return SectionKind.Tests;
        }

        if (headingText.Contains("gate", StringComparison.OrdinalIgnoreCase) ||
            headingText.Contains("checkpoint", StringComparison.OrdinalIgnoreCase) ||
            headingText.Contains("objetivo", StringComparison.OrdinalIgnoreCase) ||
            headingText.Contains("objective", StringComparison.OrdinalIgnoreCase))
        {
            return SectionKind.Other;
        }

        return SectionKind.Deliverables;
    }

    [GeneratedRegex(@"^\s*(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(?:Fase|Phase)\s+(\d+)(?:\s*[:\-–—]\s*(.*)|\s+(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex PhaseHeadingRegex();

    [GeneratedRegex(@"^(\s*)(?:[-*+])\s+(.*)$")]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"^\[([ xX])\]\s*(.*)$")]
    private static partial Regex CheckboxRegex();

    [GeneratedRegex(@"^(?:\*\*|__)?(?:Entregables|Deliverables)\s*(?:\*\*|__)?\s*:\s*(?:\*\*|__)?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex DeliverablesLabelRegex();

    [GeneratedRegex(@"^(?:\*\*|__)?(?:Pruebas(?:\s+requeridas)?|Required\s+Tests|Tests?)\s*(?:\*\*|__)?\s*:\s*(?:\*\*|__)?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex TestsLabelRegex();

    [GeneratedRegex(@"^(?:\*\*|__)?(?:Objetivo|Objective|Gates(?:\s+de\s+salida)?|Exit\s+Gates|Checkpoint(?:\s+de\s+commit(?:\s+esperado)?)?)\s*(?:\*\*|__)?\s*:\s*(?:\*\*|__)?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex MetadataLabelRegex();

    private sealed class PhaseBuilder(int phaseNumber, string title)
    {
        private readonly List<string> _deliverables = [];
        private readonly List<string> _requiredTests = [];
        private int _totalCheckboxes;
        private int _checkedCheckboxes;

        public int PhaseNumber { get; } = phaseNumber;

        public void AddDeliverable(string text, bool hasCheckbox, bool isChecked)
        {
            _deliverables.Add(text);
            RecordCheckbox(hasCheckbox, isChecked);
        }

        public void AddRequiredTest(string text, bool hasCheckbox, bool isChecked)
        {
            _requiredTests.Add(text);
            RecordCheckbox(hasCheckbox, isChecked);
        }

        public PlanPhaseDto Build()
        {
            var status = _totalCheckboxes > 0 && _checkedCheckboxes == _totalCheckboxes
                ? PlanPhaseStatus.Completed
                : PlanPhaseStatus.Pending;

            return new PlanPhaseDto(
                PhaseNumber: PhaseNumber,
                Title: title,
                Deliverables: _deliverables.ToArray(),
                RequiredTests: _requiredTests.ToArray(),
                Status: status);
        }

        private void RecordCheckbox(bool hasCheckbox, bool isChecked)
        {
            if (!hasCheckbox)
            {
                return;
            }

            _totalCheckboxes++;
            if (isChecked)
            {
                _checkedCheckboxes++;
            }
        }
    }
}
