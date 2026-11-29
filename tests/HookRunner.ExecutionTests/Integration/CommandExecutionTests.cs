using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Contracts for commands composed by a consumer hook through the real host.</summary>
[Collection("Processes")]
public sealed class CommandExecutionTests
{
    /// <summary>Native integration requires an available strict containment backend.</summary>
    public CommandExecutionTests()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Strict native macOS containment is unavailable; the refusal path is tested separately.");
    }

    /// <summary>Family cleanup survives shell exit and distinguishes timeout from premature hook death.</summary>
    /// <param name="killHook">Whether to kill the hook before the unexpired deadline.</param>
    /// <param name="mode">Shell fixture, including job control that creates a separate process group on Unix.</param>
    /// <returns>A task checking confirmed termination and the corresponding public outcome.</returns>
    [Theory]
    [InlineData(false, "command-orphans")]
    [InlineData(true, "command-orphans")]
    [InlineData(false, "command-job-control-orphans")]
    [InlineData(true, "command-job-control-orphans")]
    [InlineData(false, "command-session-orphans")]
    [InlineData(true, "command-session-orphans")]
    public async Task FamilyTerminatesAfterTimeoutOrUnexpectedHookExit(bool killHook, string mode)
    {
        using SolutionFixture fixture = new();
        string output = Path.Combine(fixture.Root, "descendant.pid");
        ChildProcessCommand command = ConsumerProgram.Command;
        command = command with { Arguments = [.. command.Arguments, "--test-mode", mode, ""] };
        ManualTimeProvider clock = new();
        using StringWriter diagnostics = new();
        Context context = new(new ProcessHookExecutor(command), diagnostics, new FileHookStateStore(), clock);
        context.SetStrategy(new SentinelStrategy(), fixture.Invocation with
        {
            OriginalJson = JsonSerializer.Serialize(new { observation_path = output }),
        }, new HookOptions(120, fixture.Root, fixture.Root, [], Path.Combine(fixture.Root, "state.json")));
        await using RunningInvocation<int> running = new(context.ExecuteAsync, TestContext.Current.CancellationToken);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        int descendantId = await ConsumerProcessObservation.WaitForProcessIdAsync(output, running.Execution, watchdog.Token);
        using Process descendant = Process.GetProcessById(descendantId);
        await AssertTerminationAsync(running.Execution, descendant, output, clock, diagnostics, killHook, watchdog.Token);
    }

    /// <summary>Checks termination and guarantees cleanup even while the implementation is still failing.</summary>
    /// <param name="execution">Supervised invocation.</param>
    /// <param name="descendant">Observed live descendant to clean up.</param>
    /// <param name="output">Witness paths for the exited shell and hook PID.</param>
    /// <param name="clock">Clock controlling the invocation deadline.</param>
    /// <param name="diagnostics">Captured supervisor diagnostics.</param>
    /// <param name="killHook">Whether to kill the hook before the timeout.</param>
    /// <param name="cancellationToken">Test watchdog.</param>
    /// <returns>A task asserting the public outcome and actual descendant exit.</returns>
    private static async Task AssertTerminationAsync(Task<int> execution, Process descendant, string output,
        ManualTimeProvider clock, StringWriter diagnostics, bool killHook, CancellationToken cancellationToken)
    {
        try
        {
            while (!File.Exists(output + ".shell-exited"))
            {
                await Task.Delay(10, cancellationToken);
            }

            if (killHook)
            {
                using Process hook = Process.GetProcessById(int.Parse(File.ReadAllText(output + ".hook"), CultureInfo.InvariantCulture));
                hook.Kill();
                await hook.WaitForExitAsync(cancellationToken);
            }

            int expectedCode = 2;
            string expectedDiagnostic = "terminated unexpectedly";
            if (!killHook)
            {
                clock.Advance(TimeSpan.FromSeconds(120));
                expectedCode = 0;
                expectedDiagnostic = "timed out";
            }

            int actualCode = await execution.WaitAsync(cancellationToken);
            Assert.True(expectedCode == actualCode, $"Exit {actualCode}: {diagnostics}");
            Assert.Contains(expectedDiagnostic, diagnostics.ToString(), StringComparison.Ordinal);
            Assert.True(descendant.HasExited, "The orphaned descendant survived the confirmed timeout.");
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

    /// <summary>Supervisor selection only; execution must happen in the consumer process.</summary>
    private sealed class SentinelStrategy : HookStrategy
    {
        /// <inheritdoc />
        public override string Name => "commands";

        /// <inheritdoc />
        public override Task ExecuteAsync(InvocationData invocation, HookOptions options, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Execute in the child only.");
    }

    /// <summary>Only explicitly included raw streams are capped; complete instructions survive.</summary>
    /// <returns>A task checking the business failure reported by the real host.</returns>
    [Fact]
    public async Task HookCanIncludeBoundedRawOutputWithoutTruncatingInstructions()
    {
        using SolutionFixture fixture = new();
        string instructions = new string('i', 9001) + " fix every violation";
        string json = JsonSerializer.Serialize(new
        {
            session_id = "commands-session",
            hook_event_name = "Stop",
            cwd = fixture.Root,
            observation_path = Path.Combine(fixture.Root, "commands.json"),
        });
        ConsumerHost host = new(fixture.Root);

        HostResult result = await host.RunAsync(["execute", "commands", "--agent", "codex"], json,
            new HostSimulation("command-validation", instructions));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(instructions, result.Error, StringComparison.Ordinal);
        Assert.Contains(new string('x', 8000), result.Error, StringComparison.Ordinal);
        Assert.Contains(new string('y', 8000), result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 8001), result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('y', 8001), result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("stdout-tail", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("stderr-tail", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Output);
    }

    /// <summary>The hook chooses command order, arguments and directories and interprets a nonzero exit.</summary>
    /// <returns>A task checking the complete results observed by the consumer.</returns>
    [Fact]
    public async Task HookReceivesCompleteResultsAndChoosesItsVerdict()
    {
        using SolutionFixture fixture = new();
        string observation = Path.Combine(fixture.Root, "commands.json");
        string json = JsonSerializer.Serialize(new
        {
            session_id = "commands-session",
            hook_event_name = "Stop",
            cwd = fixture.Root,
            observation_path = observation,
        });
        ConsumerHost host = new(fixture.Root);

        HostResult result = await host.RunAsync(["execute", "commands", "--agent", "codex"], json);

        Assert.True(result.ExitCode == 0, result.Error);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(observation));
        JsonElement root = document.RootElement;
        Assert.Equal(17, root.GetProperty("ExitCode").GetInt32());
        Assert.Equal(Path.Combine(fixture.Root, "agent"), File.ReadAllText(Path.Combine(fixture.Root, "agent", "capture.cwd")));
        Assert.Equal(new string('x', 9001) + " stdout-tail", root.GetProperty("StandardOutput").GetString());
        Assert.Equal(new string('y', 9001) + " stderr-tail", root.GetProperty("StandardError").GetString());
        Assert.Equal("first\nargument with spaces\nquote\"value\n", File.ReadAllText(Path.Combine(fixture.Root, "order.txt")));
        Assert.Empty(result.Output);
        Assert.DoesNotContain("stdout-tail", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("stderr-tail", result.Error, StringComparison.Ordinal);
    }
}
