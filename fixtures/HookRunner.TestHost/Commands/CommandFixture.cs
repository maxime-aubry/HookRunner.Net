using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HookRunner.TestHost;

/// <summary>Deterministic local executable modes, without an agent or an external model.</summary>
internal static partial class CommandFixture
{
    /// <summary>Produces large streams or records literal arguments in the chosen directory.</summary>
    /// <param name="args">Fixture mode followed by literal arguments.</param>
    /// <returns>The intentionally nonzero exit code for capture, otherwise zero.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args[0] == "detached-wait" && !OperatingSystem.IsWindows() && CreateSession() == -1)
        {
            throw new IOException("Cannot detach the command fixture session.");
        }

        if (args[0] is "wait" or "detached-wait")
        {
            await File.WriteAllTextAsync(args[1] + ".ready", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            File.Move(args[1] + ".ready", args[1]);
            await Task.Delay(Timeout.Infinite);
        }

        if (args[0] is "orphan" or "job-control-orphan" or "session-orphan")
        {
            await SpawnThroughShellAsync(args[1], args[0]);
            return 0;
        }

        if (args[0] == "capture")
        {
            await File.WriteAllTextAsync("capture.cwd", Environment.CurrentDirectory);
            await Console.Out.WriteAsync(new string('x', 9001) + " stdout-tail");
            await Console.Error.WriteAsync(new string('y', 9001) + " stderr-tail");
            return 17;
        }

        await File.AppendAllTextAsync("order.txt", string.Join('\n', args) + "\n");
        return 0;
    }

    /// <summary>Starts a background descendant through a real shell, then confirms the shell has exited.</summary>
    /// <param name="output">Descendant PID file; the shell exit witness uses the same prefix.</param>
    /// <param name="mode">Whether the child retains its group, uses job control, or creates its own session.</param>
    /// <returns>A task completing once the intermediate shell is gone.</returns>
    private static async Task SpawnThroughShellAsync(string output, string mode)
    {
        string assembly = Assembly.GetEntryAssembly()!.Location;
        ProcessStartInfo start = new() { UseShellExecute = false, CreateNoWindow = true };
        if (OperatingSystem.IsWindows())
        {
            start.FileName = "cmd.exe";
            start.Arguments = $"/d /s /c \"start \"\" /b dotnet \"{assembly}\" --command-fixture wait \"{output}\"\"";
        }
        else
        {
            start.FileName = "/bin/sh";
            string script = "dotnet \"$1\" --command-fixture wait \"$2\" &";
            if (mode == "job-control-orphan")
            {
                start.FileName = "bash";
                script = "set -m; dotnet \"$1\" --command-fixture wait \"$2\" </dev/null >/dev/null 2>&1 &";
            }
            else if (mode == "session-orphan")
            {
                script = "env -i PATH=\"$PATH\" DOTNET_ROOT=\"$DOTNET_ROOT\" dotnet \"$1\" --command-fixture detached-wait \"$2\" </dev/null >/dev/null 2>&1 &";
            }

            foreach (string argument in new[] { "-c", script, "fixture", assembly, output })
            {
                start.ArgumentList.Add(argument);
            }
        }

        using Process shell = Process.Start(start)!;
        await shell.WaitForExitAsync();
        await File.WriteAllTextAsync(output + ".shell-exited", "confirmed");
    }

    /// <summary>Moves the fixture to a new POSIX session before publishing its PID.</summary>
    /// <returns>The session identifier, or minus one on a native failure.</returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static partial int CreateSession();
}
