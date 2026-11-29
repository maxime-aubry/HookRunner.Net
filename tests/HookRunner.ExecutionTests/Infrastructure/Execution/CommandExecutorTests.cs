using System.ComponentModel;
using System.Diagnostics;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Public command boundary failures and cancellation, using deterministic processes.</summary>
[Collection("Processes")]
public sealed class CommandExecutorTests
{
    /// <summary>Caller cancellation stops a running command and remains distinct from a native exit code.</summary>
    /// <returns>A task checking actual termination and cancellation.</returns>
    [Fact]
    public async Task CancellationStopsAndConfirmsTheRunningCommand()
    {
        using SolutionFixture fixture = new();
        ChildProcessCommand consumer = ConsumerProgram.Command;
        string output = Path.Combine(fixture.Root, "command.pid");
        ProcessCommandExecutor executor = new();
        CommandRequest request = new(consumer.FileName, [.. consumer.Arguments, "--command-fixture", "wait", output], fixture.Root);
        await using RunningInvocation<bool> running = new(token => ExecuteUntilCancelledAsync(executor, request, token), TestContext.Current.CancellationToken);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        int pid = await ConsumerProcessObservation.WaitForProcessIdAsync(output, running.Execution, watchdog.Token);
        using Process process = Process.GetProcessById(pid);

        running.Cancel();
        Assert.True(await running.Execution);

        Assert.True(process.HasExited);
    }

    /// <summary>Converts only the expected caller cancellation into an observable test outcome.</summary>
    /// <param name="executor">Real command adapter.</param>
    /// <param name="request">Deterministic waiting executable.</param>
    /// <param name="cancellationToken">Caller cancellation whose identity must be preserved.</param>
    /// <returns>True on the expected cancellation, false on an unexpected normal command result.</returns>
    private static async Task<bool> ExecuteUntilCancelledAsync(ProcessCommandExecutor executor, CommandRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await executor.ExecuteAsync(request, cancellationToken);
            return false;
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == cancellationToken)
        {
            return true;
        }
    }

    /// <summary>A pre-cancelled command never attempts to start an executable.</summary>
    /// <returns>A task checking cancellation wins over an invalid executable.</returns>
    [Fact]
    public async Task CancellationBeforeLaunchPreventsStartingTheCommand()
    {
        ProcessCommandExecutor executor = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(
            new CommandRequest("missing-hookrunner-test-executable", [], Path.GetTempPath()), cancellation.Token));
    }

    /// <summary>A missing executable is a technical launch failure rather than a command result.</summary>
    /// <returns>A task checking the native launch error propagates.</returns>
    [Fact]
    public async Task LaunchFailureDoesNotFabricateAnExitCode()
    {
        using SolutionFixture fixture = new();
        ProcessCommandExecutor executor = new();

        await Assert.ThrowsAsync<Win32Exception>(() => executor.ExecuteAsync(
            new CommandRequest(Path.Combine(fixture.Root, "missing-executable"), [], fixture.Root), TestContext.Current.CancellationToken));
    }
}
