using System.Diagnostics;

namespace RafeStation.Host.Services;

/// <summary>
/// Internal handle representing a running Gemini CLI child process for deterministic testing
/// without requiring the external <c>gemini</c> binary to be installed.
/// </summary>
internal interface IGeminiCliProcess : IDisposable
{
    /// <summary>
    /// Gets the redirected standard output reader of the child process.
    /// </summary>
    StreamReader StandardOutput { get; }

    /// <summary>
    /// Gets the redirected standard error reader of the child process.
    /// </summary>
    StreamReader StandardError { get; }

    /// <summary>
    /// Gets a value indicating whether the child process has exited.
    /// </summary>
    bool HasExited { get; }

    /// <summary>
    /// Gets the exit code returned by the child process after completion.
    /// </summary>
    int ExitCode { get; }

    /// <summary>
    /// Immediately closes the redirected standard input stream of the child process.
    /// </summary>
    void CloseStandardInput();

    /// <summary>
    /// Asynchronously waits for the child process to exit.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel waiting.</param>
    Task WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Terminates the child process, optionally terminating its entire process tree.
    /// </summary>
    /// <param name="entireProcessTree"><see langword="true"/> to terminate all descendant processes as well.</param>
    void Kill(bool entireProcessTree);
}

/// <summary>
/// Internal abstraction responsible for launching Gemini CLI child processes from a prepared
/// <see cref="ProcessStartInfo"/>.
/// </summary>
internal interface IGeminiCliProcessRunner
{
    /// <summary>
    /// Starts a new Gemini CLI child process using the supplied <paramref name="startInfo"/>.
    /// </summary>
    /// <param name="startInfo">Fully configured process start specification.</param>
    /// <returns>A running <see cref="IGeminiCliProcess"/> handle.</returns>
    IGeminiCliProcess Start(ProcessStartInfo startInfo);
}

/// <summary>
/// OS <see cref="Process"/>-backed implementation of <see cref="IGeminiCliProcessRunner"/>.
/// </summary>
internal sealed class SystemGeminiCliProcessRunner : IGeminiCliProcessRunner
{
    public static SystemGeminiCliProcessRunner Instance { get; } = new();

    private SystemGeminiCliProcessRunner()
    {
    }

    public IGeminiCliProcess Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new InvalidOperationException(
                    $"No se pudo iniciar el proceso Gemini CLI '{startInfo.FileName}'.");
            }

            return new SystemGeminiCliProcess(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private sealed class SystemGeminiCliProcess(Process process) : IGeminiCliProcess
    {
        public StreamReader StandardOutput => process.StandardOutput;

        public StreamReader StandardError => process.StandardError;

        public bool HasExited => process.HasExited;

        public int ExitCode => process.ExitCode;

        public void CloseStandardInput() => process.StandardInput.Close();

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            process.WaitForExitAsync(cancellationToken);

        public void Kill(bool entireProcessTree) => process.Kill(entireProcessTree);

        public void Dispose() => process.Dispose();
    }
}
