using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Services;

namespace RafeStation.Tests.Core;

public sealed class MarkdownPlanParserTests
{
    private readonly MarkdownPlanParser _parser = new();

    [Fact]
    public void Parse_SpanishPhasesWithSubsectionsAndMixedSeparators_ShouldExtractPhasesDeliverablesAndTests()
    {
        const string planMarkdown = """
            # Plan de Implementación

            ## Fase 1: Contratos y Dominio
            ### Entregables
            - [ ] Definir DTOs en Contracts
            - [ ] Definir puertos en Core
            ### Pruebas
            - [ ] Pruebas unitarias de Result

            ### Fase 2 - Motor Determinista
            - **Entregables:**
              - Implementar MarkdownPlanParser
              - Implementar DeterministicWorkflowOrchestrator
            - **Pruebas requeridas:**
              - MarkdownPlanParserTests
              - DeterministicWorkflowOrchestratorTests
            - **Gates de salida:**
              - dotnet build --configuration Release -warnaserror

            ## Fase 3 — Infraestructura Host
            - [ ] Implementar FileWorkflowProgressStore
            - [ ] Pruebas: Verificar escritura atómica y path traversal
            """;

        var result = _parser.Parse(planMarkdown);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.Count);

        var phase1 = result.Value[0];
        Assert.Equal(1, phase1.PhaseNumber);
        Assert.Equal("Contratos y Dominio", phase1.Title);
        Assert.Equal(["Definir DTOs en Contracts", "Definir puertos en Core"], phase1.Deliverables);
        Assert.Equal(["Pruebas unitarias de Result"], phase1.RequiredTests);
        Assert.Equal(PlanPhaseStatus.Pending, phase1.Status);

        var phase2 = result.Value[1];
        Assert.Equal(2, phase2.PhaseNumber);
        Assert.Equal("Motor Determinista", phase2.Title);
        Assert.Equal(
            ["Implementar MarkdownPlanParser", "Implementar DeterministicWorkflowOrchestrator"],
            phase2.Deliverables);
        Assert.Equal(
            ["MarkdownPlanParserTests", "DeterministicWorkflowOrchestratorTests"],
            phase2.RequiredTests);
        Assert.Equal(PlanPhaseStatus.Pending, phase2.Status);

        var phase3 = result.Value[2];
        Assert.Equal(3, phase3.PhaseNumber);
        Assert.Equal("Infraestructura Host", phase3.Title);
        Assert.Equal(["Implementar FileWorkflowProgressStore"], phase3.Deliverables);
        Assert.Equal(["Verificar escritura atómica y path traversal"], phase3.RequiredTests);
        Assert.Equal(PlanPhaseStatus.Pending, phase3.Status);
    }

    [Fact]
    public void Parse_EnglishPhasesAndCheckboxes_ShouldMarkFullyCheckedPhaseAsCompleted()
    {
        const string planMarkdown = """
            ## Phase 1: Foundation
            - [x] Scaffold solution and contracts
            - [X] Tests: ArchitectureTests green

            ## phase 2 - Core Engine
            ### Deliverables
            - [x] Implement parser
            - [ ] Implement orchestrator
            ### Tests
            - [ ] Cover circuit breaker
            """;

        var result = _parser.Parse(planMarkdown);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Count);

        var phase1 = result.Value[0];
        Assert.Equal(1, phase1.PhaseNumber);
        Assert.Equal("Foundation", phase1.Title);
        Assert.Equal(PlanPhaseStatus.Completed, phase1.Status);
        Assert.Equal(["Scaffold solution and contracts"], phase1.Deliverables);
        Assert.Equal(["ArchitectureTests green"], phase1.RequiredTests);

        var phase2 = result.Value[1];
        Assert.Equal(2, phase2.PhaseNumber);
        Assert.Equal("Core Engine", phase2.Title);
        Assert.Equal(PlanPhaseStatus.Pending, phase2.Status);
        Assert.Equal(["Implement parser", "Implement orchestrator"], phase2.Deliverables);
        Assert.Equal(["Cover circuit breaker"], phase2.RequiredTests);
    }

    [Fact]
    public void Parse_BlueprintPlanTemplateStyle_ShouldStopPhaseAtHigherLevelSectionAndIgnoreCodeBlocks()
    {
        const string planMarkdown = """
            # Plan de Implementación por Fases — Demo

            ## 2. Fases de implementación

            ### Fase 1 — Fundación
            - **Objetivo:** Crear la base limpia.
            - **Entregables:**
              - Proyecto Contracts
              - Proyecto Core
            - **Pruebas requeridas:**
              - ArchitectureTests
            - **Checkpoint de commit esperado:** `feat(foundation): init`

            ```markdown
            ## Fase 99: Example inside code fence should be ignored
            - [ ] Fake deliverable
            ```

            ---

            ## 3. Trazabilidad SPEC -> Fases

            ## 4. Aprobación
            - [ ] Plan revisado por el desarrollador.
            """;

        var result = _parser.Parse(planMarkdown);

        Assert.True(result.IsSuccess);
        var phase = Assert.Single(result.Value);
        Assert.Equal(1, phase.PhaseNumber);
        Assert.Equal("Fundación", phase.Title);
        Assert.Equal(["Proyecto Contracts", "Proyecto Core"], phase.Deliverables);
        Assert.Equal(["ArchitectureTests"], phase.RequiredTests);
        Assert.Equal(PlanPhaseStatus.Pending, phase.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    [InlineData("# Plan\n\n## Intro\n- Sin fases válidas")]
    public void Parse_EmptyOrPhaseLessMarkdown_ShouldReturnFailure(string markdown)
    {
        var result = _parser.Parse(markdown);

        Assert.True(result.IsFailure);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void Parse_DuplicatePhaseNumbers_ShouldReturnFailure()
    {
        const string planMarkdown = """
            ## Fase 1: Primera
            - [ ] Entregable A

            ## Phase 1: Duplicada
            - [ ] Entregable B
            """;

        var result = _parser.Parse(planMarkdown);

        Assert.True(result.IsFailure);
        Assert.Contains("Duplicate phase number '1'", result.Error, StringComparison.Ordinal);
    }
}
