using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HookRunner.Infrastructure;

/// <summary>Tracks a Unix session, including job-control groups whose parents have exited.</summary>
internal sealed partial class UnixProcessSessionScope : ProcessScope
{
    private int sessionId;
    private readonly Func<int, int, int> signal;
    private readonly Func<int[]> enumerateProcessIds;
    private readonly Func<int, int> getSessionId;

    /// <summary>Prepares native process boundaries without calling a foreign kernel during platform selection.</summary>
    /// <param name="signal">kill, or a deterministic native-boundary substitute.</param>
    /// <param name="enumerateProcessIds">System process inventory, refreshed during termination.</param>
    /// <param name="getSessionId">getsid, used to select only members of the hook's session.</param>
    internal UnixProcessSessionScope(Func<int, int, int>? signal = null, Func<int[]>? enumerateProcessIds = null,
        Func<int, int>? getSessionId = null)
    {
        this.signal = signal ?? Kill;
        this.enumerateProcessIds = enumerateProcessIds ?? EnumerateProcessIds;
        this.getSessionId = getSessionId ?? GetSessionId;
    }

    /// <inheritdoc />
    public override void Attach(Process process) => sessionId = process.Id;

    /// <summary>Creates a dedicated session before the hook can start commands or job-control groups.</summary>
    /// <param name="createSession">POSIX setsid boundary.</param>
    /// <exception cref="IOException">The kernel refuses session creation.</exception>
    internal static void InitializeChild(Func<int> createSession)
    {
        if (createSession() == -1)
        {
            throw new IOException("Cannot establish the hook process session.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    /// <inheritdoc />
    public override async Task TerminateAsync(CancellationToken cancellationToken)
    {
        if (sessionId == 0)
        {
            return;
        }

        (int[] members, bool hasConcurrentExits) = ReadSessionMembers();
        while (members.Length != 0 || hasConcurrentExits)
        {
            foreach (int processId in members)
            {
                TerminateMember(processId);
            }

            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            (members, hasConcurrentExits) = ReadSessionMembers();
        }
    }

    /// <summary>Refreshes membership independently of process groups and parent-child relationships.</summary>
    /// <returns>Observed session members and whether concurrent exits require another inventory before confirmation.</returns>
    private (int[] Members, bool HasConcurrentExits) ReadSessionMembers()
    {
        List<int> members = [];
        bool hasConcurrentExits = false;
        foreach (int processId in enumerateProcessIds())
        {
            int actualSession = ReadSessionId(processId);
            if (actualSession == -1)
            {
                // An exited parent may have forked a child absent from this inventory.
                hasConcurrentExits = true;
            }
            else if (actualSession == sessionId)
            {
                members.Add(processId);
            }
        }

        return ([.. members], hasConcurrentExits);
    }

    /// <summary>Reads membership, treating only ESRCH as an expected concurrent process exit.</summary>
    /// <param name="processId">Process identifier from the system inventory.</param>
    /// <returns>The session identifier, or minus one when the process has exited.</returns>
    /// <exception cref="IOException">The kernel cannot identify a process's session.</exception>
    private int ReadSessionId(int processId)
    {
        int actualSession = getSessionId(processId);
        if (actualSession != -1)
        {
            return actualSession;
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == 3)
        {
            return -1;
        }

        throw new IOException("Cannot identify hook process session members.", new Win32Exception(error));
    }

    /// <summary>Rechecks ownership before signalling a member that may have exited since discovery.</summary>
    /// <param name="processId">Process previously observed in the hook's session.</param>
    /// <exception cref="IOException">SIGKILL fails for a reason other than an already exited process.</exception>
    private void TerminateMember(int processId)
    {
        if (ReadSessionId(processId) != sessionId)
        {
            return;
        }

        if (signal(processId, 9) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != 3)
            {
                throw new IOException("Cannot terminate a hook process session member.", new Win32Exception(error));
            }
        }
    }

    /// <summary>Copies process identifiers while disposing the temporary managed process handles.</summary>
    /// <returns>The current system process inventory.</returns>
    private static int[] EnumerateProcessIds()
    {
        List<int> processIds = [];
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                processIds.Add(process.Id);
            }
        }

        return [.. processIds];
    }

    /// <inheritdoc />
    public override void Dispose() { }

    /// <summary>Creates a new POSIX session and its initial process group.</summary>
    /// <returns>The new session identifier, or minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "setsid", SetLastError = true)]
    internal static partial int CreateSession();

    /// <summary>Reads the session identifier of a process, including after its parents have exited.</summary>
    /// <param name="processId">Process to inspect.</param>
    /// <returns>The session identifier, or minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "getsid", SetLastError = true)]
    private static partial int GetSessionId(int processId);

    /// <summary>Signals one confirmed member of the hook session.</summary>
    /// <param name="processId">Positive process identifier.</param>
    /// <param name="signal">SIGKILL (9).</param>
    /// <returns>Zero on success, otherwise minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int processId, int signal);
}
