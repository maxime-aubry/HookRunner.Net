using System.ComponentModel;
using System.Runtime.InteropServices;

namespace HookRunner.Infrastructure;

/// <summary>Separates the isolated hook from the caller's terminal session before startup authorization.</summary>
internal static partial class UnixProcessSession
{
    /// <summary>Creates the child's session without using session membership as a containment guarantee.</summary>
    /// <param name="createSession">POSIX setsid boundary.</param>
    /// <exception cref="IOException">The kernel refuses session creation.</exception>
    internal static void InitializeChild(Func<int> createSession)
    {
        if (createSession() == -1)
        {
            throw new IOException("Cannot establish the hook process session.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    /// <summary>Creates a new POSIX session and its initial process group.</summary>
    /// <returns>The new session identifier, or minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "setsid", SetLastError = true)]
    internal static partial int CreateSession();
}
