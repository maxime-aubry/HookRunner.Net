using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Kernel filesystem contracts and bounded cgroup confirmation, independent of the host OS.</summary>
public sealed class LinuxCgroupTests
{
    /// <summary>Absent or relative delegation never silently falls back to session tracking.</summary>
    /// <param name="root">Invalid configured delegation.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative-directory")]
    public void DelegationIsRequired(string? root)
    {
        IOException failure = Assert.Throws<IOException>(() => ProcessScope.Create("linux-x64", root));

        Assert.Contains("HOOKRUNNER_CGROUP_ROOT", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>The kernel's population count, rather than parent exit, determines confirmation.</summary>
    /// <returns>A task checking the family remains owned until accounting becomes empty.</returns>
    [Fact]
    public async Task KernelPopulationDeterminesConfirmation()
    {
        using Process process = Process.GetCurrentProcess();
        CgroupBoundary boundary = new();
        using LinuxCgroupScope scope = new(Path.GetTempPath(), boundary);
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);
        scope.Dispose();
        scope.Dispose();

        Assert.Equal(process.Id, boundary.AssignedProcess);
        Assert.True(boundary.Killed);
        Assert.True(boundary.Removed);
        Assert.Equal(2, boundary.PopulationReads);
    }

    /// <summary>Cleanup failure or an expired deadline cannot be converted into confirmed termination.</summary>
    /// <param name="failure">Native boundary at which to fail.</param>
    /// <returns>A task checking failure remains observable.</returns>
    [Theory]
    [InlineData("create")]
    [InlineData("assign")]
    [InlineData("kill")]
    [InlineData("query")]
    [InlineData("remove")]
    [InlineData("deadline")]
    public async Task KernelFailuresRemainObservable(string failure)
    {
        CgroupBoundary boundary = new(failure);
        using Process process = Process.GetCurrentProcess();
        LinuxCgroupScope scope = new(Path.GetTempPath(), boundary);
        using CancellationTokenSource deadline = new();
        if (failure == "deadline")
        {
            deadline.Cancel();
            scope.Attach(process);
            OperationCanceledException cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.TerminateAsync(deadline.Token));
            Assert.Equal(deadline.Token, cancellation.CancellationToken);
        }
        else
        {
            IOException error = await Assert.ThrowsAsync<IOException>(async () =>
            {
                scope.Attach(process);
                await scope.TerminateAsync(deadline.Token);
                scope.Dispose();
            });
            Assert.Equal(failure, error.Message);
        }
    }

    /// <summary>An ordinary directory or unsupported cgroup hierarchy cannot stand in for kernel containment.</summary>
    /// <param name="magic">Filesystem identifier returned by statfs.</param>
    /// <param name="killSupported">Whether the delegated root exposes cgroup.kill.</param>
    [Theory]
    [InlineData(0, true)]
    [InlineData(0x63677270, false)]
    public void RejectsUnverifiedDelegatedRoots(long magic, bool killSupported)
    {
        using SolutionFixture fixture = new();
        if (killSupported)
        {
            File.WriteAllText(Path.Combine(fixture.Root, "cgroup.kill"), "");
        }

        LinuxCgroupSystem system = new((path, information) =>
        {
            BinaryPrimitives.WriteInt64LittleEndian(information, magic);
            return 0;
        });

        Assert.Throws<IOException>(() => system.Create(Path.Combine(fixture.Root, "invocation")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "invocation")));
    }

    /// <summary>A native filesystem inspection failure preserves its original errno.</summary>
    [Fact]
    public void FilesystemInspectionFailurePreservesItsCause()
    {
        LinuxCgroupSystem system = new((path, information) =>
        {
            Marshal.SetLastPInvokeError(13);
            return -1;
        });

        IOException failure = Assert.Throws<IOException>(() => system.Create(Path.Combine(Path.GetTempPath(), "invocation")));

        Assert.Equal(13, Assert.IsType<Win32Exception>(failure.InnerException).NativeErrorCode);
    }

    /// <summary>Reads and writes the documented kernel protocol; missing population is a technical failure.</summary>
    [Fact]
    public void FilesystemProtocolRequiresExplicitPopulationState()
    {
        using SolutionFixture fixture = new();
        File.WriteAllText(Path.Combine(fixture.Root, "cgroup.kill"), "");
        LinuxCgroupSystem system = new((path, information) =>
        {
            BinaryPrimitives.WriteInt64LittleEndian(information, 0x63677270);
            return 0;
        });
        string directory = Path.Combine(fixture.Root, "invocation");
        system.Create(directory);
        system.Assign(directory, 42);
        system.Kill(directory);
        Assert.Equal("42", File.ReadAllText(Path.Combine(directory, "cgroup.procs")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(directory, "cgroup.kill")));
        File.WriteAllText(Path.Combine(directory, "cgroup.events"), "frozen 0\npopulated 1\n");
        Assert.True(system.IsPopulated(directory));
        File.WriteAllText(Path.Combine(directory, "cgroup.events"), "populated 0\nfrozen 0\n");
        Assert.False(system.IsPopulated(directory));
        File.WriteAllText(Path.Combine(directory, "cgroup.events"), "frozen 0\n");
        Assert.Throws<IOException>(() => system.IsPopulated(directory));
        File.Delete(Path.Combine(directory, "cgroup.procs"));
        File.Delete(Path.Combine(directory, "cgroup.kill"));
        File.Delete(Path.Combine(directory, "cgroup.events"));
        Directory.CreateDirectory(Path.Combine(directory, "nested", "leaf"));
        system.Remove(directory);
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>Simulates only kernel operations, leaving lifecycle and confirmation logic under test.</summary>
    /// <param name="failure">Operation that should fail, or null for successful delayed accounting.</param>
    private sealed class CgroupBoundary(string? failure = null) : ILinuxCgroupSystem
    {
        public int AssignedProcess { get; private set; }
        public bool Killed { get; private set; }
        public bool Removed { get; private set; }
        public int PopulationReads { get; private set; }

        /// <inheritdoc />
        public void Create(string directory) => FailIfRequested("create");

        /// <inheritdoc />
        public void Assign(string directory, int processId)
        {
            FailIfRequested("assign");
            AssignedProcess = processId;
        }

        /// <inheritdoc />
        public void Kill(string directory)
        {
            FailIfRequested("kill");
            Killed = true;
        }

        /// <inheritdoc />
        public bool IsPopulated(string directory)
        {
            FailIfRequested("query");
            PopulationReads++;
            return failure == "deadline" || PopulationReads == 1;
        }

        /// <inheritdoc />
        public void Remove(string directory)
        {
            FailIfRequested("remove");
            Removed = true;
        }

        /// <summary>Models an observable failure at the requested native operation.</summary>
        /// <param name="operation">Operation currently being attempted.</param>
        /// <exception cref="IOException">The configured failure matches this operation.</exception>
        private void FailIfRequested(string operation)
        {
            if (failure == operation)
            {
                throw new IOException(operation);
            }
        }
    }
}
