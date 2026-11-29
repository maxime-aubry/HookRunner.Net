# Executing a consumer hook from Codex or Claude

Install the stable .NET 11 SDK specified in `global.json`. Your executable
references the `HookRunner.Cli` NuGet package, Scrutor, and
`Microsoft.Extensions.DependencyInjection`. HookRunner's other packages are
transitive dependencies. The repository ships libraries; the executable and
concrete hooks belong to your project.

Use the same entry point for both supervisor and child. For a console project
named `Hooks`, `Program.cs` can contain:

```csharp
using HookRunner.Application;
using HookRunner.Cli;
using Microsoft.Extensions.DependencyInjection;
using MyCompany.Hooks;

return await HookRunnerHost.RunAsync(args, services =>
{
    services.Scan(scan => scan
        .FromAssemblies(typeof(MyHook).Assembly)
        .AddClasses(classes => classes.AssignableTo<HookStrategy>())
        .As<HookStrategy>()
        .WithTransientLifetime());
});
```

Choose the assemblies explicitly; avoid scanning all loaded assemblies or
application dependencies. `MyHook` is your own public, concrete class deriving
from `HookStrategy`, with a nonempty, unique `Name` and this execution contract:

```csharp
public override Task ExecuteAsync(
    InvocationData invocation,
    HookOptions options,
    CancellationToken cancellationToken)
```

Register constructor dependencies in the same callback. It runs in both
processes, so register reproducible services and keep invocation work in
`ExecuteAsync`. Instances and services are never serialized between processes.
Throw `HookRunner.Domain.HookValidationException` to request business corrections. Other unhandled exceptions are technical failures with diagnostic and exit `2`.

Copy your single `appsettings.json` beside the compiled executable:

```json
{
  "HookRunner": {
    "TimeoutSeconds": 120,
    "MaxBlockingRequests": 3,
    "StateFilePath": "Hooks/state.json"
  }
}
```

```xml
<ItemGroup>
  <None Update="appsettings.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

The file is loaded from `AppContext.BaseDirectory`, independently of the launch
directory and the solution under inspection. `StateFilePath` is required and
resolved relative to the solution root. Rooted paths and paths that normalize
outside that root are preparation errors. A missing timeout defaults to 120
seconds; `--timeout` overrides it with a positive integer.

`MaxBlockingRequests` defaults to three and accepts non-negative integers.
Override a hook with `HookRunner:Hooks:my_hook:MaxBlockingRequests`; names are
case insensitive. Zero allows the hook to run without emitting business blocks.
`StateFilePath` remains global and cannot be overridden per hook.

The first three correction requests return `2`; subsequent requests return `0`
with a limit trace. The hook still runs at the limit. A normal completion resets
the counter; technical failures and timeouts preserve it. A `0` exit alone never
means business success. Informational events consume requests as well.

Counters persist in one JSON state file, created automatically if absent. The
identity combines the physical solution root, triggering agent, session, and
case insensitive hook name. Events, projects, and timeout do not change it;
separate worktree directories remain distinct. Unreadable or corrupt state
produces a diagnostic and `2` without starting the hook or replacing the state.
Updates use a temporary file in the same directory, flush it, and atomically
rename it. Adjacent `.lock` files contain no counters and remain in place to
provide stable interprocess locks: one per identity for the complete invocation,
and one short lock for merging updates to the shared document. Keep state and
its lock files out of source control. The configuration is never updated.

For a hook whose `Name` is `my_hook`, launch the consumer from source with:

```text
dotnet run --project ./Hooks -- execute my_hook --agent codex
```

The arguments after `--` belong to the consumer. For an already compiled host,
use `dotnet /absolute/path/to/Hooks.dll execute my_hook --agent codex` in your
native Codex hook command. Codex supplies the event object on stdin, including
`session_id`, `hook_event_name`, and an existing absolute `cwd`. See
[Codex hooks](https://learn.chatgpt.com/docs/hooks) for native event wiring.

`InvocationData` exposes agent, event, session, working directory, optional
project information, and the original JSON unchanged. Neither adapter maps a common
project field, so `Project` is null. Additional fields remain in `OriginalJson`.

For Claude, use the same consumer and registered strategies with an explicit
`--agent claude`:

```text
dotnet run --project ./Hooks -- execute my_hook --agent claude
```

Claude supplies the same required `session_id`, `hook_event_name`, and `cwd`
fields on stdin. The session and event must be nonempty strings and `cwd` an
existing absolute directory. Missing or unknown `--agent`, unreadable JSON or
an unusable session produces a diagnostic on stderr and exit `2`, before any
hook executes or counters change. There is no fallback session.

Wire commands in Claude's native `.claude/settings.json`, for example:

```json
{
  "hooks": {
    "Stop": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "dotnet /absolute/path/to/Hooks.dll execute my_hook --agent claude",
            "timeout": 130
          },
          {
            "type": "command",
            "command": "dotnet /absolute/path/to/Hooks.dll execute another_hook --agent claude",
            "timeout": 130
          }
        ]
      }
    ]
  }
}
```

Replace the executable path and register each named strategy in your consumer.
Quote paths containing spaces for your native shell (and escape quotes in JSON).
Set Claude's timeout above HookRunner's effective budget plus its termination
confirmation time if you need HookRunner's final diagnostic.

Each command starts an independent invocation of one hook. Claude controls
ordering, concurrency and handling of individual results. HookRunner neither
routes events nor aggregates commands. With no HookRunner command configured
for an event, HookRunner does no work and changes no counters.

The adapter preserves event names, including `PreToolUse`, `PostToolUse`,
`UserPromptSubmit`, `SessionStart`, `SessionEnd`, `SubagentStop` and
`Notification`; it is not restricted to `Stop`. HookRunner returns only `0`/`2`
and textual stderr, without structured permission or worktree decisions.
Claude decides what these codes mean for the native event: `PreToolUse` can
block a tool call, while `PostToolUse` cannot undo a completed tool call and
`Notification` ignores exit code and stderr. An informational event remains
informational even when HookRunner returns `2`; its correction request still
consumes the shared counter for that hook, agent and session. Three such
requests exhaust the default budget before a subsequent `Stop` request.
Codex and Claude counters remain separate even with the same session string.
See the [Claude hooks reference](https://code.claude.com/docs/en/hooks) for
native wiring, event input and exit-code behavior.

The first ascending directory from the event's `cwd` containing a `.sln` or
`.slnx` is the solution root. With no project selection, `HookOptions.Projects`
is empty and `DefaultWorkingDirectory` is that root. Use `--projects Api,Worker`
to select exact `.csproj` file names without their extension from all solutions
in that directory. Names are case insensitive, surrounding whitespace is removed,
and repeated requests or references to the same physical file are deduplicated.
The first requested name and path are retained when file aliases select the same
project. The hook receives absolute project and directory paths in a single
execution, even when several projects are selected.

Empty selections or elements, paths, wildcards, partial names, and requested
projects that are ambiguous, missing, unreferenced, non-C#, or outside the solution
root are preparation failures. An ambiguous name that was not requested does not
block execution. All requested names are validated before execution or access to
the counters.

The hook name is selected
case insensitively from all registered strategies; empty, duplicate, and unknown
names are preparation failures. Preparation failures emit stderr and `2`
without executing a hook. A successful invocation emits a trace on stderr
and returns `0`; hook stdout is drained separately from the internal result.

The default child command reopens the current .NET executable or entry assembly.
Hosts needing another launcher can supply a `ChildProcessCommand` to
`HookRunnerHost.RunAsync`, with the executable and its fixed arguments. Both
entry modes must call the same composition callback. HookRunner appends its
internal child arguments; these are separate from native agent commands.

The global timeout defaults to 120 seconds, is configurable through
`HookRunner:TimeoutSeconds`, and can be overridden with `--timeout <seconds>`.
Only strictly positive integers up to `2147483647` are accepted. One budget
covers waiting for the identity lock, child startup and all hook execution. At the deadline, HookRunner
forcibly stops the hook and its tracked command family even if the hook ignores cancellation,
then allows up to five seconds to confirm local termination. Confirmed timeout
emits a trace and returns `0`; failed confirmation or external cancellation
emits a diagnostic and returns `2`. Late hook results are ignored. Forced stop
does not guarantee hook cleanup or roll back file changes.

This milestone implements the Codex execution path (#6), global timeout (#7),
persistent correction counters (#8), project selection (#10), Claude events (#11),
and local commands (#12).
The following capabilities remain in their own tickets:
further concurrency scenarios (#9),
prompts (#13–#14).

Inject `ICommandExecutor` into your strategy to compose C# and local commands:

```csharp
CommandResult result = await commands.ExecuteAsync(
    new CommandRequest("dotnet", ["build", "--no-restore"], options.DefaultWorkingDirectory),
    cancellationToken);
if (result.ExitCode != 0)
{
    throw new HookValidationException(HookDiagnostic.Create(
        "Correct the build errors and rerun the check.", result.StandardOutput, result.StandardError));
}
```

The host registers the process adapter by default. Every call chooses its
executable, separate literal arguments and working directory. Shell expansion
requires explicitly launching a shell. Await commands in the order your hook
needs; the strategy receives complete stdout, stderr and the native exit code.
A nonzero code alone causes no technical failure or correction request.
Launch and capture failures propagate as technical errors.

No raw command output is automatically reported. Use `HookDiagnostic.Create`
when deliberately including raw output in a diagnostic: each supplied output
is capped at its first 8,000 characters; instructions remain intact and the
original command results remain complete. Pass raw outputs separately from
instructions so the builder can distinguish them.

The supervisor uses a Windows Job Object or a Linux cgroup v2 subtree for the
isolated hook and its descendants. A startup handshake establishes membership
before hook composition. Kernel membership survives shell exit, `setsid` and
environment cleanup. Timeout cleanup kills the whole family and confirms it is
empty within a separate five-second technical budget; failure is a technical
error with code `2`, without changing the business counter.

Linux requires a delegated cgroup v2 directory exposing `cgroup.kill`. Set
`HOOKRUNNER_CGROUP_ROOT` to its absolute path and launch the consumer inside that
delegated hierarchy. The account must be permitted to create child cgroups and
move its gated child into them. An administrator or service manager must provide
this delegation; the library does not elevate privileges. Repository validation
uses `bash scripts/with-test-cgroup.sh <command>`, which creates an isolated
temporary delegation using passwordless sudo and removes it afterwards.

**Native hook execution on macOS is currently refused.** No verified strict
containment backend is implemented there. The consumer returns a diagnostic and
code `2` before starting the hook. Missing Linux delegation is also an explicit
technical failure; neither case falls back to session or environment-marker
tracking. macOS native execution requires a future verified containment backend.

`fixtures/HookRunner.TestHost` is a deterministic test consumer, not a production
hook library. After a Release build, run
`./scripts/test-consumer-packages.ps1` to pack all four libraries and build an
independent consumer against the resulting local NuGet feed. CI runs this check
on Windows, Linux, and macOS, alongside the normal build, tests, and coverage gate.
