using Microsoft.Extensions.Options;
using RafeStation.Contracts.Orchestration;
using RafeStation.Contracts.Sessions;
using RafeStation.Host.Services;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Tests.Host;

public sealed class WorkflowFileServicesTests : IDisposable
{
    private readonly string _rootTempDir;
    private readonly string _workspaceDir;
    private readonly string _blueprintsDir;

    public WorkflowFileServicesTests()
    {
        _rootTempDir = Path.Combine(Path.GetTempPath(), $"rafestation-workflow-tests-{Guid.NewGuid():N}");
        _workspaceDir = Path.Combine(_rootTempDir, "workspace");
        _blueprintsDir = Path.Combine(_rootTempDir, "blueprints");

        Directory.CreateDirectory(_workspaceDir);
        Directory.CreateDirectory(_blueprintsDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootTempDir))
        {
            Directory.Delete(_rootTempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FileWorkflowProgressStore_SaveAndLoad_ShouldPerformAtomicWriteAndJsonRoundtrip()
    {
        var store = new FileWorkflowProgressStore();
        var createdAt = new DateTimeOffset(2026, 12, 19, 15, 30, 0, TimeSpan.Zero);
        var approvedAt = createdAt.AddMinutes(5);

        var expected = new WorkflowProgressDto(
            WorkflowId: "wf-12345",
            ProjectName: "RafeStation",
            WorkspacePath: _workspaceDir,
            BranchName: "feat/v2-agent-orchestrator",
            PreferredProvider: AgentProvider.Antigravity,
            State: WorkflowState.ExecutingPhase,
            IsPlanApproved: true,
            ApprovedBy: "ricardoalgo",
            ApprovedAtUtc: approvedAt,
            CurrentPhaseNumber: 2,
            ConsecutiveFailureCount: 1,
            MaxConsecutiveFailures: 2,
            LastSessionId: "sess-01",
            LastRoleExecuted: AgentRoleIds.Builder,
            LastError: "Transient warning",
            LastCommitSha: "abc1234",
            CreatedAtUtc: createdAt,
            UpdatedAtUtc: approvedAt,
            Phases:
            [
                new PlanPhaseDto(1, "Contracts", ["DTOs"], ["Unit tests"], PlanPhaseStatus.Completed),
                new PlanPhaseDto(2, "Orchestrator", ["Engine"], ["Circuit breaker tests"], PlanPhaseStatus.Pending)
            ]);

        var saveResult = await store.SaveAsync(_workspaceDir, ".agent/state/progress.json", expected);
        Assert.True(saveResult.IsSuccess);

        var stateDirectory = Path.Combine(_workspaceDir, ".agent", "state");
        var progressFile = Path.Combine(stateDirectory, "progress.json");
        Assert.True(File.Exists(progressFile));

        // Ensure atomic write left no orphan .tmp files behind
        Assert.Empty(Directory.GetFiles(stateDirectory, "*.tmp"));

        // Verify JSON is indented and serializes enums as readable strings
        var rawJson = await File.ReadAllTextAsync(progressFile);
        Assert.Contains("\"ExecutingPhase\"", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"Antigravity\"", rawJson, StringComparison.Ordinal);

        var loadResult = await store.LoadAsync(_workspaceDir, ".agent/state/progress.json");
        Assert.True(loadResult.IsSuccess);
        Assert.Equal(expected.WorkflowId, loadResult.Value.WorkflowId);
        Assert.Equal(expected.ProjectName, loadResult.Value.ProjectName);
        Assert.Equal(expected.State, loadResult.Value.State);
        Assert.Equal(expected.IsPlanApproved, loadResult.Value.IsPlanApproved);
        Assert.Equal(expected.ApprovedBy, loadResult.Value.ApprovedBy);
        Assert.Equal(expected.ApprovedAtUtc, loadResult.Value.ApprovedAtUtc);
        Assert.Equal(expected.CurrentPhaseNumber, loadResult.Value.CurrentPhaseNumber);
        Assert.Equal(expected.ConsecutiveFailureCount, loadResult.Value.ConsecutiveFailureCount);
        Assert.Equal(expected.MaxConsecutiveFailures, loadResult.Value.MaxConsecutiveFailures);
        Assert.Equal(expected.LastSessionId, loadResult.Value.LastSessionId);
        Assert.Equal(expected.LastRoleExecuted, loadResult.Value.LastRoleExecuted);
        Assert.Equal(expected.LastError, loadResult.Value.LastError);
        Assert.Equal(expected.LastCommitSha, loadResult.Value.LastCommitSha);
        Assert.Equal(2, loadResult.Value.Phases.Count);
        Assert.Equal(PlanPhaseStatus.Completed, loadResult.Value.Phases[0].Status);
        Assert.Equal(["DTOs"], loadResult.Value.Phases[0].Deliverables);
        Assert.Equal(["Circuit breaker tests"], loadResult.Value.Phases[1].RequiredTests);
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData(".agent/../../outside.json")]
    [InlineData("/tmp/outside.json")]
    public async Task FileWorkflowProgressStore_PathTraversal_ShouldReturnFailure(string maliciousPath)
    {
        var store = new FileWorkflowProgressStore();
        var dummy = new WorkflowProgressDto(
            "wf-1",
            "Test",
            _workspaceDir,
            "feat/test",
            AgentProvider.Antigravity,
            WorkflowState.WaitingApproval,
            false,
            null,
            null,
            null,
            0,
            2,
            null,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            []);

        var saveResult = await store.SaveAsync(_workspaceDir, maliciousPath, dummy);
        var loadResult = await store.LoadAsync(_workspaceDir, maliciousPath);

        Assert.True(saveResult.IsFailure);
        Assert.True(loadResult.IsFailure);
    }

    [Fact]
    public async Task FileWorkflowPlanReader_ValidFile_ShouldReturnContentAndBlockPathTraversal()
    {
        var docsDir = Path.Combine(_workspaceDir, "docs");
        Directory.CreateDirectory(docsDir);
        var planPath = Path.Combine(docsDir, "PLAN.md");
        const string expectedMarkdown = "## Fase 1: Setup\n- [ ] Init";
        await File.WriteAllTextAsync(planPath, expectedMarkdown);

        // Create a sensitive sibling file outside the workspace
        var outsideFile = Path.Combine(_rootTempDir, "secret.md");
        await File.WriteAllTextAsync(outsideFile, "TOP SECRET");

        var reader = new FileWorkflowPlanReader();

        var okResult = await reader.ReadPlanAsync(_workspaceDir, "docs/PLAN.md");
        Assert.True(okResult.IsSuccess);
        Assert.Equal(expectedMarkdown, okResult.Value);

        var traversalResult = await reader.ReadPlanAsync(_workspaceDir, "../secret.md");
        Assert.True(traversalResult.IsFailure);

        var absoluteResult = await reader.ReadPlanAsync(_workspaceDir, outsideFile);
        Assert.True(absoluteResult.IsFailure);

        var missingResult = await reader.ReadPlanAsync(_workspaceDir, "docs/MISSING.md");
        Assert.True(missingResult.IsFailure);
    }

    [Fact]
    public async Task FileRolePromptLoader_ShouldPreferWorkspaceRoleFallbackToBlueprintsAndBlockPathTraversal()
    {
        var localRolesDir = Path.Combine(_workspaceDir, ".agent", "roles");
        var blueprintRolesDir = Path.Combine(_blueprintsDir, "roles");
        Directory.CreateDirectory(localRolesDir);
        Directory.CreateDirectory(blueprintRolesDir);

        await File.WriteAllTextAsync(
            Path.Combine(localRolesDir, "03-builder.md"),
            "# Local Workspace Builder");
        await File.WriteAllTextAsync(
            Path.Combine(blueprintRolesDir, "03-builder.md"),
            "# Blueprint Builder");
        await File.WriteAllTextAsync(
            Path.Combine(blueprintRolesDir, "04-reviewer.md"),
            "# Blueprint Reviewer");
        await File.WriteAllTextAsync(
            Path.Combine(localRolesDir, "05-improver.md"),
            "# Custom Extensible Improver");

        var options = Options.Create(new HostOptions { BlueprintsPath = _blueprintsDir });
        var loader = new FileRolePromptLoader(options);

        // Workspace role takes precedence over BlueprintsPath
        var localBuilder = await loader.LoadRolePromptAsync(_workspaceDir, AgentRoleIds.Builder);
        Assert.True(localBuilder.IsSuccess);
        Assert.Equal("# Local Workspace Builder", localBuilder.Value);

        // Missing locally -> falls back to BlueprintsPath
        var fallbackReviewer = await loader.LoadRolePromptAsync(_workspaceDir, AgentRoleIds.Reviewer);
        Assert.True(fallbackReviewer.IsSuccess);
        Assert.Equal("# Blueprint Reviewer", fallbackReviewer.Value);

        // Custom extensible role works out of the box
        var customRole = await loader.LoadRolePromptAsync(_workspaceDir, "05-improver");
        Assert.True(customRole.IsSuccess);
        Assert.Equal("# Custom Extensible Improver", customRole.Value);

        // Path traversal is strictly blocked
        var traversalResult = await loader.LoadRolePromptAsync(_workspaceDir, "../secret");
        Assert.True(traversalResult.IsFailure);

        var nestedTraversalResult = await loader.LoadRolePromptAsync(_workspaceDir, "sub/03-builder");
        Assert.True(nestedTraversalResult.IsFailure);

        // Unknown role returns descriptive failure
        var missingRole = await loader.LoadRolePromptAsync(_workspaceDir, "99-unknown");
        Assert.True(missingRole.IsFailure);
    }
}
