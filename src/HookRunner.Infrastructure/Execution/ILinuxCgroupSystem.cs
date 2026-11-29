namespace HookRunner.Infrastructure;

/// <summary>Kernel cgroup filesystem operations used by one supervised invocation.</summary>
internal interface ILinuxCgroupSystem
{
    /// <summary>Creates an invocation's cgroup inside a verified delegated v2 hierarchy.</summary>
    /// <param name="directory">Unique invocation directory.</param>
    void Create(string directory);

    /// <summary>Assigns the gated hook to its kernel-owned process family.</summary>
    /// <param name="directory">Owned invocation directory.</param>
    /// <param name="processId">Gated hook PID.</param>
    void Assign(string directory, int processId);

    /// <summary>Kills every process in the subtree, independently of Unix sessions and environment.</summary>
    /// <param name="directory">Owned invocation directory.</param>
    void Kill(string directory);

    /// <summary>Reads the kernel's recursive population accounting.</summary>
    /// <param name="directory">Owned invocation directory.</param>
    /// <returns>True while the subtree contains a live process.</returns>
    bool IsPopulated(string directory);

    /// <summary>Removes the now-empty invocation subtree without touching the delegated root.</summary>
    /// <param name="directory">Owned invocation directory.</param>
    void Remove(string directory);
}
