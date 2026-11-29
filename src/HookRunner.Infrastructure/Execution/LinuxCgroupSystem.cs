using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace HookRunner.Infrastructure;

/// <summary>Implements cgroup v2 operations without inferring process exit from parent or session exit.</summary>
/// <param name="inspectFileSystem">statfs boundary, used to reject ordinary directories and foreign filesystems.</param>
internal sealed partial class LinuxCgroupSystem(Func<string, byte[], int>? inspectFileSystem = null) : ILinuxCgroupSystem
{
    private readonly Func<string, byte[], int> inspect = inspectFileSystem ?? StatFileSystem;

    /// <inheritdoc />
    public void Create(string directory)
    {
        string root = Path.GetDirectoryName(directory)!;
        ValidateDelegatedRoot(root);
        Directory.CreateDirectory(directory);
    }

    /// <summary>Rejects missing delegation and ordinary directories before creating a family.</summary>
    /// <param name="root">Configured delegated cgroup root.</param>
    /// <exception cref="IOException">The kernel cannot inspect the root or cgroup v2 killing is unavailable.</exception>
    private void ValidateDelegatedRoot(string root)
    {
        byte[] information = new byte[256];
        if (inspect(root, information) != 0)
        {
            throw new IOException("Cannot inspect the delegated cgroup v2 directory.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        if (BinaryPrimitives.ReadInt64LittleEndian(information) != 0x63677270 || !File.Exists(Path.Combine(root, "cgroup.kill")))
        {
            throw new IOException("Strict Linux process containment requires a delegated cgroup v2 directory with cgroup.kill support.");
        }
    }

    /// <inheritdoc />
    public void Assign(string directory, int processId)
        => File.WriteAllText(Path.Combine(directory, "cgroup.procs"), processId.ToString(CultureInfo.InvariantCulture));

    /// <inheritdoc />
    public void Kill(string directory) => File.WriteAllText(Path.Combine(directory, "cgroup.kill"), "1");

    /// <inheritdoc />
    public bool IsPopulated(string directory)
    {
        string[] events = File.ReadAllLines(Path.Combine(directory, "cgroup.events"));
        if (events.Contains("populated 0", StringComparer.Ordinal))
        {
            return false;
        }

        if (events.Contains("populated 1", StringComparer.Ordinal))
        {
            return true;
        }

        throw new IOException("Cannot confirm cgroup termination: missing or invalid populated state.");
    }

    /// <inheritdoc />
    public void Remove(string directory)
    {
        foreach (string descendant in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
        {
            Directory.Delete(descendant);
        }

        Directory.Delete(directory);
    }

    /// <summary>Reads Linux filesystem metadata to verify the kernel-owned cgroup v2 mount.</summary>
    /// <param name="path">Delegated root to inspect.</param>
    /// <param name="information">Buffer large enough for the native statfs structure on supported 64-bit platforms.</param>
    /// <returns>Zero on success, otherwise minus one with errno.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "statfs", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int StatFileSystem(string path, [Out] byte[] information);
}
