namespace RafeStation.Contracts.Sessions;

/// <summary>
/// Identifies the AI agent CLI or runtime backend powering a session.
/// </summary>
public enum AgentProvider
{
    /// <summary>
    /// Antigravity ACP agent runtime (<c>agy acp</c>).
    /// </summary>
    Antigravity = 0,

    /// <summary>
    /// Claude Code CLI agent runtime.
    /// </summary>
    ClaudeCode = 1,

    /// <summary>
    /// OpenAI Codex CLI agent runtime.
    /// </summary>
    Codex = 2,

    /// <summary>
    /// Custom user-configured CLI agent runtime.
    /// </summary>
    CustomCli = 3
}
