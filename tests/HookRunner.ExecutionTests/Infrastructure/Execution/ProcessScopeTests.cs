using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HookRunner.Infrastructure;
using Microsoft.Win32.SafeHandles;

namespace HookRunner.ExecutionTests;

/// <summary>Deterministic native-boundary contracts, runnable on every supported OS.</summary>
public sealed class ProcessScopeTests
{
    /// <summary>Platform selection does not call a foreign kernel or acquire resources.</summary>
    /// <returns>A task checking empty scopes can be safely cleaned up.</returns>
    [Fact]
    public async Task SelectionDoesNotInvokeNativeApis()
    {
        using ProcessScope windows = ProcessScope.Create(true);
        using ProcessScope unix = ProcessScope.Create(false);
        Assert.IsType<WindowsJobScope>(windows);
        Assert.IsType<UnixProcessSessionScope>(unix);
        await windows.TerminateAsync(TestContext.Current.CancellationToken);
        await unix.TerminateAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Job cleanup waits for zero active processes instead of assuming termination is synchronous.</summary>
    /// <returns>A task checking native accounting and ownership.</returns>
    [Fact]
    public async Task WindowsJobConfirmsEveryMemberHasExited()
    {
        using SafeFileHandle handle = new(new IntPtr(42), ownsHandle: false);
        using Process process = Process.GetCurrentProcess();
        int queries = 0;
        using WindowsJobScope scope = new((attributes, name) =>
        {
            Assert.Equal(IntPtr.Zero, attributes);
            Assert.Equal(IntPtr.Zero, name);
            return handle;
        }, (job, child) =>
        {
            Assert.Same(handle, job);
            Assert.Equal(process.Handle, child);
            return true;
        }, (job, exit) =>
        {
            Assert.Same(handle, job);
            Assert.Equal(1u, exit);
            return true;
        }, (job, informationClass, buffer, size, length) =>
        {
            Assert.Same(handle, job);
            Assert.Equal(1, informationClass);
            Assert.Equal(48, size);
            Assert.Equal(IntPtr.Zero, length);
            queries++;
            if (queries == 1)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40), 2);
            }

            return true;
        });
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);
        scope.Dispose();

        Assert.Equal(2, queries);
        Assert.True(handle.IsClosed);
    }

    /// <summary>Every failed Windows operation preserves the native error and closes its handle.</summary>
    /// <param name="operation">Native operation to fail.</param>
    /// <returns>A task verifying observable technical failures.</returns>
    [Theory]
    [InlineData("create")]
    [InlineData("assign")]
    [InlineData("terminate")]
    [InlineData("query")]
    public async Task WindowsFailuresAreObservable(string operation)
    {
        IntPtr value = new(42);
        if (operation == "create")
        {
            value = new IntPtr(-1);
        }

        using SafeFileHandle handle = new(value, ownsHandle: false);
        using Process process = Process.GetCurrentProcess();
        using WindowsJobScope scope = new((attributes, name) =>
        {
            Marshal.SetLastPInvokeError(5);
            return handle;
        }, (job, child) => NativeOutcome(operation != "assign"),
            (job, exit) => NativeOutcome(operation != "terminate"),
            (job, informationClass, buffer, size, length) => NativeOutcome(operation != "query"));

        IOException failure = await Assert.ThrowsAsync<IOException>(async () =>
        {
            scope.Attach(process);
            await scope.TerminateAsync(TestContext.Current.CancellationToken);
        });
        scope.Dispose();

        Assert.Equal(5, Assert.IsType<Win32Exception>(failure.InnerException).NativeErrorCode);
        Assert.True(handle.IsClosed);
    }

    /// <summary>An active family cannot be reported as confirmed after the technical deadline.</summary>
    /// <returns>A task verifying cancellation remains observable.</returns>
    [Fact]
    public async Task WindowsConfirmationHasABoundedDeadline()
    {
        using SafeFileHandle handle = new(new IntPtr(42), ownsHandle: false);
        using Process process = Process.GetCurrentProcess();
        using CancellationTokenSource deadline = new();
        deadline.Cancel();
        using WindowsJobScope scope = new((attributes, name) => handle, (job, child) => true, (job, exit) => true,
            (job, informationClass, buffer, size, length) =>
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40), 1);
                return true;
            });
        scope.Attach(process);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.TerminateAsync(deadline.Token));
    }

    /// <summary>POSIX cleanup confirms that all session members have exited, regardless of their group.</summary>
    /// <returns>A task checking cleanup waits for an empty session inventory.</returns>
    [Fact]
    public async Task UnixSessionConfirmsAbsenceRatherThanOnlySendingKill()
    {
        using Process process = Process.GetCurrentProcess();
        List<int> signals = [];
        int inventories = 0;
        using UnixProcessSessionScope scope = new((pid, signal) =>
        {
            Assert.Equal(42, pid);
            signals.Add(signal);
            return 0;
        }, () =>
        {
            inventories++;
            if (inventories < 3)
            {
                return [42];
            }

            return [];
        }, pid => process.Id);
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.Equal([9, 9], signals);
        Assert.Equal(3, inventories);
    }

    /// <summary>Permission errors cannot be confused with an already absent process family.</summary>
    /// <param name="operation">Whether membership lookup or SIGKILL fails.</param>
    /// <returns>A task checking the original errno remains available.</returns>
    [Theory]
    [InlineData("membership")]
    [InlineData("kill")]
    public async Task UnixNativeFailuresAreTechnical(string operation)
    {
        using Process process = Process.GetCurrentProcess();
        using UnixProcessSessionScope scope = new((pid, signal) =>
        {
            Marshal.SetLastPInvokeError(13);
            return -1;
        }, () => [42], pid =>
        {
            if (operation == "membership")
            {
                Marshal.SetLastPInvokeError(13);
                return -1;
            }

            return process.Id;
        });
        scope.Attach(process);

        IOException failure = await Assert.ThrowsAsync<IOException>(() => scope.TerminateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(13, Assert.IsType<Win32Exception>(failure.InnerException).NativeErrorCode);
    }

    /// <summary>Discovery and signalling races cannot cause another invocation's processes to be killed.</summary>
    /// <returns>A task checking unrelated, exited and reassigned process identifiers are ignored.</returns>
    [Fact]
    public async Task UnixSessionOnlyTerminatesItsOwnMembers()
    {
        using Process process = Process.GetCurrentProcess();
        List<int> killed = [];
        int inventories = 0;
        int reassignedLookups = 0;
        using UnixProcessSessionScope scope = new((pid, signal) =>
        {
            Assert.Equal(9, signal);
            killed.Add(pid);
            return 0;
        }, () =>
        {
            if (inventories++ == 0)
            {
                return [42, 43, 44, 45];
            }

            return [];
        }, pid =>
        {
            if (pid == 43 || (pid == 45 && reassignedLookups++ > 0))
            {
                return process.Id + 1;
            }

            if (pid == 44)
            {
                Marshal.SetLastPInvokeError(3);
                return -1;
            }

            return process.Id;
        });
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.Equal([42], killed);
    }

    /// <summary>An exit immediately before SIGKILL is expected recovery, not a technical failure.</summary>
    /// <returns>A task checking ESRCH from signalling is confirmed by a fresh inventory.</returns>
    [Fact]
    public async Task UnixSessionConfirmsMembersThatExitBeforeSignalling()
    {
        using Process process = Process.GetCurrentProcess();
        bool exited = false;
        using UnixProcessSessionScope scope = new((pid, signal) =>
        {
            exited = true;
            Marshal.SetLastPInvokeError(3);
            return -1;
        }, () =>
        {
            if (exited)
            {
                return [];
            }

            return [42];
        }, pid => process.Id);
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.True(exited);
    }

    /// <summary>A parent disappearing during discovery can leave a child absent from the captured inventory.</summary>
    /// <returns>A task verifying a fresh inventory finds and terminates that descendant before confirmation.</returns>
    [Fact]
    public async Task UnixSessionFindsDescendantsBornDuringDiscovery()
    {
        using Process process = Process.GetCurrentProcess();
        bool descendantTerminated = false;
        int inventories = 0;
        using UnixProcessSessionScope scope = new((pid, signal) =>
        {
            Assert.Equal(43, pid);
            Assert.Equal(9, signal);
            descendantTerminated = true;
            return 0;
        }, () =>
        {
            inventories++;
            if (inventories == 1)
            {
                return [42];
            }

            if (!descendantTerminated)
            {
                return [43];
            }

            return [];
        }, pid =>
        {
            if (pid == 42)
            {
                Marshal.SetLastPInvokeError(3);
                return -1;
            }

            return process.Id;
        });
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.True(descendantTerminated, "The descendant born during discovery survived a confirmed cleanup.");
    }

    /// <summary>System inventory handles are released without signalling processes from other sessions.</summary>
    /// <returns>A task verifying the real process inventory can be filtered through the native boundary.</returns>
    [Fact]
    public async Task UnixSessionIgnoresUnrelatedSystemProcesses()
    {
        using Process process = Process.GetCurrentProcess();
        List<int> observed = [];
        using UnixProcessSessionScope scope = new((pid, signal) => throw new InvalidOperationException("Unrelated process signalled."),
            getSessionId: pid =>
            {
                observed.Add(pid);
                return process.Id + 1;
            });
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.Contains(process.Id, observed);
    }

    /// <summary>A persistent Unix session cannot be confirmed after the independent cleanup deadline.</summary>
    /// <returns>A task checking the original technical deadline token remains observable.</returns>
    [Fact]
    public async Task UnixSessionConfirmationHasABoundedDeadline()
    {
        using Process process = Process.GetCurrentProcess();
        using CancellationTokenSource deadline = new();
        deadline.Cancel();
        using UnixProcessSessionScope scope = new((pid, signal) => 0, () => [42], pid => process.Id);
        scope.Attach(process);

        OperationCanceledException failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.TerminateAsync(deadline.Token));

        Assert.Equal(deadline.Token, failure.CancellationToken);
    }

    /// <summary>The child cannot run hooks until group setup and supervisor authorization both succeed.</summary>
    /// <param name="authorization">Supervisor input, possibly absent or invalid.</param>
    /// <param name="valid">Whether the authorization is accepted.</param>
    /// <returns>A task checking both native setup and the startup gate.</returns>
    [Theory]
    [InlineData("go\n", true)]
    [InlineData("", false)]
    [InlineData("unexpected\n", false)]
    public async Task ChildStartupRequiresAuthorization(string authorization, bool valid)
    {
        using StringReader input = new(authorization);
        bool initialized = false;
        Task startup = ChildProcessIsolation.AuthorizeAsync(input, false, TestContext.Current.CancellationToken, () =>
        {
            initialized = true;
            return 42;
        });
        if (valid)
        {
            await startup;
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => startup);
        }

        Assert.True(initialized);
    }

    /// <summary>Session initialization failure is technical, before the authorization is consumed.</summary>
    /// <returns>A task checking the native cause is preserved.</returns>
    [Fact]
    public async Task ChildCannotStartWithoutItsProcessSession()
    {
        using StringReader input = new("go\n");
        IOException failure = await Assert.ThrowsAsync<IOException>(() => ChildProcessIsolation.AuthorizeAsync(input, false,
            TestContext.Current.CancellationToken, () =>
            {
                Marshal.SetLastPInvokeError(1);
                return -1;
            }));

        Assert.Equal(1, Assert.IsType<Win32Exception>(failure.InnerException).NativeErrorCode);
        Assert.Equal("go", input.ReadLine());
    }

    /// <summary>Sets a deterministic native error at a simulated boundary.</summary>
    /// <param name="success">Whether the operation succeeds.</param>
    /// <returns>The supplied outcome with errno or last-error set to 5.</returns>
    private static bool NativeOutcome(bool success)
    {
        Marshal.SetLastPInvokeError(5);
        return success;
    }
}
