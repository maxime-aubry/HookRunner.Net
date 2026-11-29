namespace HookRunner.Infrastructure;

/// <summary>Startup handshake used before composing any child hook services.</summary>
public static class ChildProcessIsolation
{
    internal const string StartupGate = "HOOKRUNNER_CHILD_START_GATE";

    /// <summary>Establishes Unix group membership and waits for supervisor authorization.</summary>
    /// <param name="cancellationToken">Startup cancellation.</param>
    /// <returns>A task completing when containment is established.</returns>
    /// <remarks>Independently invoked consumers do not wait. The marker is removed before starting commands.</remarks>
    /// <exception cref="IOException">Startup authorization is missing or invalid.</exception>
    public static async Task WaitForSupervisorAsync(CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable(StartupGate) != "1")
        {
            return;
        }

        Environment.SetEnvironmentVariable(StartupGate, null);
        await AuthorizeAsync(Console.In, OperatingSystem.IsWindows(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Initializes containment before reading the supervisor's startup authorization.</summary>
    /// <param name="input">Supervisor's input pipe.</param>
    /// <param name="windows">Whether the supervisor has already assigned a Windows job.</param>
    /// <param name="cancellationToken">Startup cancellation.</param>
    /// <param name="initializeGroup">Optional POSIX boundary used to verify initialization failure.</param>
    /// <returns>A task completing once the startup authorization is read.</returns>
    internal static async Task AuthorizeAsync(TextReader input, bool windows, CancellationToken cancellationToken,
        Func<int, int, int>? initializeGroup = null)
    {
        Func<int, int, int> setProcessGroup = initializeGroup ?? UnixProcessGroupScope.SetProcessGroup;
        if (!windows)
        {
            UnixProcessGroupScope.InitializeChild(setProcessGroup);
        }

        string? authorization = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (authorization != "go")
        {
            throw new IOException("Missing supervised child startup authorization.");
        }
    }
}
