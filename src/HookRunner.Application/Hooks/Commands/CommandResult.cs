namespace HookRunner.Application;

/// <summary>The complete command output, with no inferred business verdict.</summary>
/// <param name="ExitCode">Native exit code, including nonzero codes.</param>
/// <param name="StandardOutput">Complete standard output.</param>
/// <param name="StandardError">Complete standard error.</param>
public sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);
