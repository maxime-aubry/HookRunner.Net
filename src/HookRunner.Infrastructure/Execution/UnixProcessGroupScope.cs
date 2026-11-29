using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HookRunner.Infrastructure;

/// <summary>Keeps group identity after hook and intermediate parents exit.</summary>
internal sealed partial class UnixProcessGroupScope : ProcessScope
{
    private int processId;
    private readonly Func<int, int, int> signal;

    /// <summary>Prepares the POSIX signal boundary without invoking it during platform selection.</summary>
    /// <param name="signal">kill, or a deterministic native-boundary substitute.</param>
    internal UnixProcessGroupScope(Func<int, int, int>? signal = null) => this.signal = signal ?? Kill;

    /// <inheritdoc />
    public override void Attach(Process process) => processId = process.Id;

    /// <summary>Creates the child's own process group before starting any commands.</summary>
    /// <exception cref="IOException">The kernel refuses group creation.</exception>
    /// <param name="setProcessGroup">POSIX setpgid boundary.</param>
    internal static void InitializeChild(Func<int, int, int> setProcessGroup)
    {
        if (setProcessGroup(0, 0) != 0)
        {
            throw new IOException("Cannot establish the hook process group.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    /// <inheritdoc />
    public override async Task TerminateAsync(CancellationToken cancellationToken)
    {
        if (processId == 0)
        {
            return;
        }

        SignalGroup(9);
        while (SignalGroup(0))
        {
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Signals the family, recovering only from an already absent group.</summary>
    /// <param name="signal">SIGKILL (9), or zero to probe group existence.</param>
    /// <returns>True while the group exists; false only for ESRCH.</returns>
    /// <exception cref="IOException">The signal or probe fails for any other reason.</exception>
    private bool SignalGroup(int signal)
    {
        if (this.signal(-processId, signal) == 0)
        {
            return true;
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == 3)
        {
            return false;
        }

        throw new IOException("Cannot terminate or confirm the hook process group.", new Win32Exception(error));
    }

    /// <inheritdoc />
    public override void Dispose() { }

    /// <summary>Calls POSIX setpgid.</summary>
    /// <param name="pid">Zero for the calling child.</param>
    /// <param name="group">Zero to use the caller's PID.</param>
    /// <returns>Zero on success, otherwise minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "setpgid", SetLastError = true)]
    internal static partial int SetProcessGroup(int pid, int group);

    /// <summary>Signals a POSIX process group.</summary>
    /// <param name="pid">Negative process group identifier.</param>
    /// <param name="signal">Signal number or zero for a probe.</param>
    /// <returns>Zero on success, otherwise minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
