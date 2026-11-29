using System.Diagnostics;

namespace HookRunner.Infrastructure;

/// <summary>Creates the common launch configuration for captured commands and isolated hooks.</summary>
internal static class RedirectedProcessStartInfo
{
    /// <summary>Preserves literal arguments while redirecting all standard streams without a shell.</summary>
    /// <param name="fileName">Executable to start.</param>
    /// <param name="arguments">Literal arguments in consumer-defined order.</param>
    /// <param name="workingDirectory">Directory selected for this process.</param>
    /// <returns>Launch settings whose streams are owned by the process runner.</returns>
    public static ProcessStartInfo Create(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
    {
        ProcessStartInfo start = new(fileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}
