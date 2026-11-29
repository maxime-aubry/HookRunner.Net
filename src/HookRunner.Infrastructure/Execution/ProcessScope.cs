using System.Diagnostics;

namespace HookRunner.Infrastructure;

/// <summary>Owns a process family independently of the original parent.</summary>
internal abstract class ProcessScope : IDisposable
{
    /// <summary>Associates the child before releasing its startup gate.</summary>
    /// <param name="process">Gated child process.</param>
    public abstract void Attach(Process process);

    /// <summary>Forces and confirms family termination within the supplied technical deadline.</summary>
    /// <param name="cancellationToken">Independent cleanup deadline.</param>
    /// <returns>A task completing only after termination is confirmed.</returns>
    public abstract Task TerminateAsync(CancellationToken cancellationToken);

    /// <summary>Releases supervisor-owned native resources.</summary>
    public abstract void Dispose();

    /// <summary>Chooses the operating-system adapter.</summary>
    /// <returns>An owned process-family scope.</returns>
    /// <param name="runtimeIdentifier">Host runtime identifier requiring a verified containment backend.</param>
    /// <param name="delegatedRoot">Linux cgroup v2 delegation; unused by Windows.</param>
    /// <exception cref="PlatformNotSupportedException">No verified strict containment backend exists for the platform.</exception>
    public static ProcessScope Create(string runtimeIdentifier, string? delegatedRoot)
    {
        if (runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal))
        {
            return new WindowsJobScope();
        }

        if (runtimeIdentifier.StartsWith("linux-", StringComparison.Ordinal))
        {
            return new LinuxCgroupScope(delegatedRoot);
        }

        throw new PlatformNotSupportedException("Strict process-family containment is unavailable on this platform. No hook was started. Use Windows Job Objects or Linux with a delegated cgroup v2 directory.");
    }
}
