using System.Diagnostics;
using HookRunner.Application;

namespace HookRunner.Infrastructure;

/// <summary>Captures a local command; the isolated hook's process scope owns all descendants.</summary>
public sealed class ProcessCommandExecutor : ICommandExecutor
{
    /// <inheritdoc />
    public async Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProcessStartInfo start = new(request.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = request.WorkingDirectory,
        };
        foreach (string argument in request.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using Process process = Process.Start(start)!;
        return await CaptureAsync(process, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Owns command capture and confirms termination if capture is interrupted.</summary>
    /// <param name="process">Started command owned by the caller.</param>
    /// <param name="cancellationToken">Invocation cancellation.</param>
    /// <returns>The complete command result, or a propagated technical failure.</returns>
    private static async Task<CommandResult> CaptureAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadResultAsync(process, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ChildProcessRunner.EnsureTerminatedAsync(process).ConfigureAwait(false);
        }
    }

    /// <summary>Drains both streams concurrently to avoid pipe deadlocks and waits for the command.</summary>
    /// <param name="process">Command with redirected standard streams.</param>
    /// <param name="cancellationToken">Cancellation shared by capture and process waiting.</param>
    /// <returns>The uninterpreted exit code and complete output.</returns>
    private static async Task<CommandResult> ReadResultAsync(Process process, CancellationToken cancellationToken)
    {
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(output, error).ConfigureAwait(false);
        return new CommandResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
