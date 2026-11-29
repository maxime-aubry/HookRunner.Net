using System.Diagnostics;

namespace HookRunner.Infrastructure;

/// <summary>Owns a kernel cgroup whose descendants cannot escape through setsid or environment cleanup.</summary>
internal sealed class LinuxCgroupScope : ProcessScope
{
    internal const string RootVariable = "HOOKRUNNER_CGROUP_ROOT";
    private readonly string directory;
    private readonly ILinuxCgroupSystem system;
    private bool created;

    /// <summary>Prepares a unique family beneath an explicitly delegated cgroup v2 root.</summary>
    /// <param name="delegatedRoot">Absolute delegated root; required rather than falling back to session tracking.</param>
    /// <param name="system">Native filesystem boundary, substitutable for deterministic kernel failure tests.</param>
    /// <exception cref="IOException">The required delegated root is missing or relative.</exception>
    internal LinuxCgroupScope(string? delegatedRoot, ILinuxCgroupSystem? system = null)
    {
        if (string.IsNullOrWhiteSpace(delegatedRoot) || !Path.IsPathFullyQualified(delegatedRoot))
        {
            throw new IOException("Strict Linux process containment requires HOOKRUNNER_CGROUP_ROOT to name an absolute delegated cgroup v2 directory.");
        }

        directory = Path.Combine(delegatedRoot, "hookrunner-" + Guid.NewGuid().ToString("N"));
        this.system = system ?? new LinuxCgroupSystem();
    }

    /// <inheritdoc />
    public override void Attach(Process process)
    {
        system.Create(directory);
        created = true;
        system.Assign(directory, process.Id);
    }

    /// <inheritdoc />
    public override async Task TerminateAsync(CancellationToken cancellationToken)
    {
        if (!created)
        {
            return;
        }

        system.Kill(directory);
        while (system.IsPopulated(directory))
        {
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (created)
        {
            system.Remove(directory);
            created = false;
        }
    }
}
