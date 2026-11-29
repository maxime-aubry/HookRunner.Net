using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HookRunner.Infrastructure;

/// <summary>Owns a non-breakaway Windows job whose membership survives parent exit.</summary>
internal sealed partial class WindowsJobScope : ProcessScope
{
    private SafeFileHandle? job;
    private readonly Func<IntPtr, IntPtr, SafeFileHandle> create;
    private readonly Func<SafeFileHandle, IntPtr, bool> assign;
    private readonly Func<SafeFileHandle, uint, bool> terminate;
    private readonly QueryJob query;

    /// <summary>Prepares the native job boundary; no kernel call occurs during platform selection.</summary>
    /// <param name="create">Job creation boundary.</param>
    /// <param name="assign">Process assignment boundary.</param>
    /// <param name="terminate">Family termination boundary.</param>
    /// <param name="query">Active-process accounting boundary.</param>
    internal WindowsJobScope(Func<IntPtr, IntPtr, SafeFileHandle>? create = null, Func<SafeFileHandle, IntPtr, bool>? assign = null,
        Func<SafeFileHandle, uint, bool>? terminate = null, QueryJob? query = null)
    {
        this.create = create ?? CreateJobObjectW;
        this.assign = assign ?? AssignProcessToJobObject;
        this.terminate = terminate ?? TerminateJobObject;
        this.query = query ?? QueryInformationJobObject;
    }

    /// <summary>Creates a native job only after a hook child has started.</summary>
    /// <returns>An owned valid job handle.</returns>
    /// <exception cref="IOException">Job creation fails; the invalid handle is disposed.</exception>
    private SafeFileHandle OpenJob()
    {
        SafeFileHandle handle = create(IntPtr.Zero, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException("Cannot create the hook process job.", new Win32Exception(error));
        }

        return handle;
    }

    /// <inheritdoc />
    public override void Attach(Process process)
    {
        job = OpenJob();
        if (!assign(job, process.Handle))
        {
            throw new IOException("Cannot assign the hook to its process job.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    /// <inheritdoc />
    public override async Task TerminateAsync(CancellationToken cancellationToken)
    {
        if (job is null)
        {
            return;
        }

        if (!terminate(job, 1))
        {
            throw new IOException("Cannot terminate the hook process job.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        while (HasActiveProcesses())
        {
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Queries family accounting instead of inferring descendant exit from parent exit.</summary>
    /// <returns>True while any process remains active in the job.</returns>
    /// <exception cref="IOException">The kernel cannot query accounting.</exception>
    private bool HasActiveProcesses()
    {
        // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION: four LARGE_INTEGERs followed by four DWORDs.
        byte[] accounting = new byte[48];
        if (!query(job!, 1, accounting, accounting.Length, IntPtr.Zero))
        {
            throw new IOException("Cannot confirm hook process job termination.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(accounting.AsSpan(40)) != 0;
    }

    /// <inheritdoc />
    public override void Dispose() => job?.Dispose();

    /// <summary>Reads Windows job accounting at the native boundary.</summary>
    /// <param name="job">Job handle.</param>
    /// <param name="informationClass">Accounting information class.</param>
    /// <param name="information">Accounting destination.</param>
    /// <param name="size">Destination size.</param>
    /// <param name="returnedLength">Unused null length pointer.</param>
    /// <returns>True on success, false with a native error otherwise.</returns>
    internal delegate bool QueryJob(SafeFileHandle job, int informationClass, byte[] information, int size, IntPtr returnedLength);

    /// <summary>Creates an unnamed job without an inheritable handle.</summary>
    /// <param name="attributes">Null security attributes.</param>
    /// <param name="name">Null name.</param>
    /// <returns>An owned kernel handle, invalid on failure.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObjectW(IntPtr attributes, IntPtr name);

    /// <summary>Assigns the gated hook before it can create descendants.</summary>
    /// <param name="job">Owned job.</param>
    /// <param name="process">Hook process handle.</param>
    /// <returns>True on success, false with a native error otherwise.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    /// <summary>Forces every associated process to terminate.</summary>
    /// <param name="job">Owned job.</param>
    /// <param name="exitCode">Forced exit code.</param>
    /// <returns>True when the termination request succeeds.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    /// <summary>Reads the job accounting and active process count.</summary>
    /// <param name="job">Owned job.</param>
    /// <param name="informationClass">Basic accounting (1).</param>
    /// <param name="information">48-byte accounting buffer.</param>
    /// <param name="size">Buffer size.</param>
    /// <param name="returnedLength">Null unused length pointer.</param>
    /// <returns>True on success, false with a native error otherwise.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int informationClass,
        [Out] byte[] information, int size, IntPtr returnedLength);
}
