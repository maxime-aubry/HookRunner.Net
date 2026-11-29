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
        Assert.IsType<UnixProcessGroupScope>(unix);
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

    /// <summary>POSIX cleanup signals the original group even after its leader disappears.</summary>
    /// <returns>A task checking the group probe waits until ESRCH.</returns>
    [Fact]
    public async Task UnixGroupConfirmsAbsenceRatherThanOnlySendingKill()
    {
        using Process process = Process.GetCurrentProcess();
        List<int> signals = [];
        using UnixProcessGroupScope scope = new((pid, signal) =>
        {
            Assert.Equal(-process.Id, pid);
            signals.Add(signal);
            if (signals.Count == 3)
            {
                Marshal.SetLastPInvokeError(3);
                return -1;
            }

            return 0;
        });
        scope.Attach(process);

        await scope.TerminateAsync(TestContext.Current.CancellationToken);

        Assert.Equal([9, 0, 0], signals);
    }

    /// <summary>Permission errors cannot be confused with an already absent process family.</summary>
    /// <param name="failureSignal">Whether kill or the subsequent existence probe fails.</param>
    /// <returns>A task checking the original errno remains available.</returns>
    [Theory]
    [InlineData(9)]
    [InlineData(0)]
    public async Task UnixSignalFailuresAreTechnical(int failureSignal)
    {
        using Process process = Process.GetCurrentProcess();
        using UnixProcessGroupScope scope = new((pid, signal) =>
        {
            if (signal == failureSignal)
            {
                Marshal.SetLastPInvokeError(13);
                return -1;
            }

            return 0;
        });
        scope.Attach(process);

        IOException failure = await Assert.ThrowsAsync<IOException>(() => scope.TerminateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(13, Assert.IsType<Win32Exception>(failure.InnerException).NativeErrorCode);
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
        Task startup = ChildProcessIsolation.AuthorizeAsync(input, false, TestContext.Current.CancellationToken, (pid, group) =>
        {
            Assert.Equal(0, pid);
            Assert.Equal(0, group);
            initialized = true;
            return 0;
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

    /// <summary>Group initialization failure is technical, before the authorization is consumed.</summary>
    /// <returns>A task checking the native cause is preserved.</returns>
    [Fact]
    public async Task ChildCannotStartWithoutItsProcessGroup()
    {
        using StringReader input = new("go\n");
        IOException failure = await Assert.ThrowsAsync<IOException>(() => ChildProcessIsolation.AuthorizeAsync(input, false,
            TestContext.Current.CancellationToken, (pid, group) =>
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
