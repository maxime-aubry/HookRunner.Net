using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace HookRunner.TestHost;

/// <summary>Deterministic local executable modes, without an agent or an external model.</summary>
internal static class CommandFixture
{
    /// <summary>Produces large streams or records literal arguments in the chosen directory.</summary>
    /// <param name="args">Fixture mode followed by literal arguments.</param>
    /// <returns>The intentionally nonzero exit code for capture, otherwise zero.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args[0] == "wait")
        {
            await File.WriteAllTextAsync(args[1] + ".ready", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            File.Move(args[1] + ".ready", args[1]);
            await Task.Delay(Timeout.Infinite);
        }

        if (args[0] == "orphan")
        {
            await SpawnThroughShellAsync(args[1]);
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
    /// <returns>A task completing once the intermediate shell is gone.</returns>
    private static async Task SpawnThroughShellAsync(string output)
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
            foreach (string argument in new[] { "-c", "dotnet \"$1\" --command-fixture wait \"$2\" &", "fixture", assembly, output })
            {
                start.ArgumentList.Add(argument);
            }
        }

        using Process shell = Process.Start(start)!;
        await shell.WaitForExitAsync();
        await File.WriteAllTextAsync(output + ".shell-exited", "confirmed");
    }
}
