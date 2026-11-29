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
    /// <param name="windows">Whether the host uses Windows process jobs.</param>
    public static ProcessScope Create(bool windows)
    {
        if (windows)
        {
            return new WindowsJobScope();
        }

        return new UnixProcessSessionScope();
    }
}
