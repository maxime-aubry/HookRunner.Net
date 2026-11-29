using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Bounded failure reporting when a tracked orphan retains redirected stream handles.</summary>
[Collection("Processes")]
public sealed class ProcessCleanupFailureTests
{
    private const string FailureMessage = "simulated-native-termination-failure";

    /// <summary>Cleanup failure cannot wait for an unrelated future invocation deadline or stream EOF.</summary>
    /// <returns>A task checking the failure is returned while the orphan is still alive.</returns>
    [Fact]
    public async Task CleanupFailureDoesNotWaitForInheritedStreamEof()
    {
        using SolutionFixture fixture = new();
        string output = Path.Combine(fixture.Root, "orphan.pid");
        string requestPath = Path.Combine(fixture.Root, "request.json");
        IsolatedHookRequest request = new("commands", fixture.Invocation with
        {
            OriginalJson = JsonSerializer.Serialize(new { observation_path = output }),
        }, new HookOptions(120, fixture.Root, fixture.Root, [], Path.Combine(fixture.Root, "state.json")));
        File.WriteAllText(requestPath, JsonSerializer.Serialize(request));
        ChildProcessCommand command = ConsumerProgram.Command;
        command = command with { Arguments = [.. command.Arguments, "--test-mode", "command-orphans", ""] };
        ChildProcessRunner runner = new(command, () => new FailingScope());
        await using RunningInvocation<string> running = new(token => RunUntilCleanupFailureAsync(runner, fixture.Root, requestPath, token),
            TestContext.Current.CancellationToken);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        int pid = await ConsumerProcessObservation.WaitForProcessIdAsync(output, running.Execution, watchdog.Token);
        using Process descendant = Process.GetProcessById(pid);
        await AssertBoundedFailureAsync(running.Execution, descendant, output, watchdog.Token);
    }

    /// <summary>Verifies reporting before EOF and always cleans up the intentionally uncontained orphan.</summary>
    /// <param name="execution">Execution with a substituted native cleanup failure.</param>
    /// <param name="descendant">Observed process retaining the inherited output handles.</param>
    /// <param name="output">Witness prefix containing the hook PID.</param>
    /// <param name="cancellationToken">Technical test watchdog.</param>
    /// <returns>A task asserting the failure is reported within ten seconds without closing descendant handles.</returns>
    private static async Task AssertBoundedFailureAsync(Task<string> execution, Process descendant, string output,
        CancellationToken cancellationToken)
    {
        try
        {
            using Process hook = Process.GetProcessById(int.Parse(File.ReadAllText(output + ".hook"), CultureInfo.InvariantCulture));
            hook.Kill();
            await hook.WaitForExitAsync(cancellationToken);

            Assert.Equal(FailureMessage, await execution.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
            Assert.False(descendant.HasExited);
        }
        finally
        {
            if (!descendant.HasExited)
            {
                descendant.Kill(entireProcessTree: true);
                await descendant.WaitForExitAsync(cancellationToken);
            }
        }
    }

    /// <summary>Converts only the deliberately injected cleanup error into an observable result.</summary>
    /// <param name="runner">Real child runner with a failing native-family boundary.</param>
    /// <param name="directory">Working directory for the consumer.</param>
    /// <param name="requestPath">Prepared child request.</param>
    /// <param name="cancellationToken">Test cancellation, deliberately left unexpired during the assertion.</param>
    /// <returns>The injected error message, or an unexpected-success sentinel.</returns>
    private static async Task<string> RunUntilCleanupFailureAsync(ChildProcessRunner runner, string directory, string requestPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await runner.RunAsync(directory, requestPath, requestPath + ".result", cancellationToken);
            return "unexpected-success";
        }
        catch (IOException exception) when (exception.Message == FailureMessage)
        {
            return exception.Message;
        }
    }

    /// <summary>Simulates failure at the native termination boundary without killing the observed orphan.</summary>
    private sealed class FailingScope : ProcessScope
    {
        /// <inheritdoc />
        public override void Attach(Process process) { }

        /// <inheritdoc />
        public override Task TerminateAsync(CancellationToken cancellationToken) => throw new IOException(FailureMessage);

        /// <inheritdoc />
        public override void Dispose() { }
    }
}
