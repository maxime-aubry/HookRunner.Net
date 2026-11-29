namespace HookRunner.Application;

/// <summary>A local executable, its separate arguments and its working directory, chosen by the hook.</summary>
/// <param name="FileName">Executable path or name resolved through PATH.</param>
/// <param name="Arguments">Arguments passed literally, without shell expansion.</param>
/// <param name="WorkingDirectory">Directory in which to run the executable.</param>
public sealed record CommandRequest(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory);
