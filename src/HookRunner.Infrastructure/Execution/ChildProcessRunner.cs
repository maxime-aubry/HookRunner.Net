using System.Diagnostics;

namespace HookRunner.Infrastructure;

/// <summary>Possède le processus enfant, draine ses flux et confirme son arrêt avant de terminer.</summary>
/// <param name="command">Exécutable du consommateur et arguments initiaux de son lanceur.</param>
/// <param name="scopeFactory">Optional native-family boundary for deterministic cleanup failure verification.</param>
internal sealed class ChildProcessRunner(ChildProcessCommand command, Func<ProcessScope>? scopeFactory = null)
{
    private readonly Func<ProcessScope> createScope = scopeFactory ?? CreateNativeScope;

    /// <summary>Selects the native process-family implementation without exposing platform details to callers.</summary>
    /// <returns>A new scope owned by the invocation.</returns>
    private static ProcessScope CreateNativeScope() => ProcessScope.Create(OperatingSystem.IsWindows());

    /// <summary>Lance le consommateur en mode enfant et attend sa terminaison avec drainage des flux.</summary>
    /// <param name="workingDirectory">Dossier de travail du processus enfant.</param>
    /// <param name="requestPath">Chemin de la requête JSON préparée.</param>
    /// <param name="resultPath">Chemin où l'enfant doit écrire son résultat.</param>
    /// <param name="cancellationToken">Annulation empêchant le lancement ou demandant l'arrêt de l'enfant.</param>
    /// <returns>Une tâche donnant le code de sortie du processus terminé.</returns>
    /// <remarks>Après le lancement, toute interruption déclenche une tentative d'arrêt de l'arbre des processus.</remarks>
    public async Task<int> RunAsync(string workingDirectory, string requestPath, string resultPath, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = CreateStartInfo(workingDirectory, requestPath, resultPath);
        cancellationToken.ThrowIfCancellationRequested();
        using ProcessScope scope = createScope();
        using Process process = Process.Start(start)!;
        await RunStartedProcessAsync(process, scope, cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>Ajoute les arguments du protocole enfant à la commande du consommateur sans passer par un shell.</summary>
    /// <param name="workingDirectory">Dossier de travail à affecter au processus.</param>
    /// <param name="requestPath">Chemin de la requête transmis comme argument distinct.</param>
    /// <param name="resultPath">Chemin du résultat transmis comme argument distinct.</param>
    /// <returns>Les paramètres de lancement avec les trois flux standard redirigés et sans fenêtre.</returns>
    private ProcessStartInfo CreateStartInfo(string workingDirectory, string requestPath, string resultPath)
    {
        ProcessStartInfo start = new(command.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in command.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.ArgumentList.Add(ChildHookProtocol.Command);
        start.ArgumentList.Add(requestPath);
        start.ArgumentList.Add(resultPath);
        start.Environment[ChildProcessIsolation.StartupGate] = "1";
        return start;
    }

    /// <summary>Attend les flux et le processus en garantissant une tentative de terminaison dans tous les cas.</summary>
    /// <param name="process">Processus enfant déjà démarré.</param>
    /// <param name="cancellationToken">Annulation de l'attente et du drainage.</param>
    /// <returns>Une tâche terminée après confirmation de l'arrêt, ou en échec si celle-ci échoue.</returns>
    /// <param name="scope">Supervisor-owned process family.</param>
    private static async Task RunStartedProcessAsync(Process process, ProcessScope scope, CancellationToken cancellationToken)
    {
        using CancellationTokenSource drainage = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task output = DrainAsync(process.StandardOutput.BaseStream, drainage.Token);
        Task error = DrainAsync(process.StandardError.BaseStream, drainage.Token);
        Task execution = SuperviseAndCancelDrainOnFailureAsync(process, scope, drainage, cancellationToken);
        await Task.WhenAll(execution, output, error).ConfigureAwait(false);
    }

    /// <summary>Drains a stream until EOF or supervised cleanup cancels this reader.</summary>
    /// <param name="source">Redirected output stream owned by the process.</param>
    /// <param name="cancellationToken">Reader cancellation owned by supervision.</param>
    /// <returns>A completed drain; execution separately preserves the original failure or invocation token.</returns>
    /// <remarks>Reader cancellation is expected cleanup, not a competing invocation outcome.</remarks>
    private static async Task DrainAsync(Stream source, CancellationToken cancellationToken)
    {
        try
        {
            await source.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    /// <summary>Cancels inherited stream reads when execution or bounded family cleanup fails.</summary>
    /// <param name="process">Gated hook process.</param>
    /// <param name="scope">Supervisor-owned family.</param>
    /// <param name="drainage">Cancellation source for both output readers.</param>
    /// <param name="cancellationToken">Original invocation cancellation, preserved when rethrowing.</param>
    /// <returns>A task completing after supervision, propagating its original failure.</returns>
    private static async Task SuperviseAndCancelDrainOnFailureAsync(Process process, ProcessScope scope,
        CancellationTokenSource drainage, CancellationToken cancellationToken)
    {
        try
        {
            await RunWithinScopeAsync(process, scope, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Release readers even if a surviving descendant still owns an inherited pipe handle.
            drainage.Cancel();
            throw;
        }
    }

    /// <summary>Owns family cleanup independently of inherited stream EOF or child startup failures.</summary>
    /// <param name="process">Gated hook process.</param>
    /// <param name="scope">Supervisor-owned family.</param>
    /// <param name="cancellationToken">Invocation cancellation.</param>
    /// <returns>A task completing after the hook and its family have terminated.</returns>
    private static async Task RunWithinScopeAsync(Process process, ProcessScope scope, CancellationToken cancellationToken)
    {
        try
        {
            scope.Attach(process);
            await AuthorizeAndWaitAsync(process, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await TerminateScopeAsync(process, scope).ConfigureAwait(false);
        }
    }

    /// <summary>Releases the startup gate, closes stdin and waits for the direct hook process.</summary>
    /// <param name="process">Enfant dont les flux standard sont redirigés.</param>
    /// <param name="cancellationToken">Original invocation cancellation for startup and direct-process waiting.</param>
    /// <returns>A task completing when the direct hook exits, independently of inherited stream EOF.</returns>
    private static async Task AuthorizeAndWaitAsync(Process process, CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync("go".AsMemory(), cancellationToken).ConfigureAwait(false);
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops the original child before confirming all remaining family members have exited.</summary>
    /// <param name="process">Original hook process, which may already have exited.</param>
    /// <param name="scope">Supervisor-owned family identity.</param>
    /// <returns>A task completing only after family termination, within five seconds.</returns>
    private static async Task TerminateScopeAsync(Process process, ProcessScope scope)
    {
        using CancellationTokenSource termination = new(TimeSpan.FromSeconds(5));
        await TerminateParentAndFamilyAsync(process, scope, termination.Token).ConfigureAwait(false);
    }

    /// <summary>Always attempts family termination, including after a parent termination failure.</summary>
    /// <param name="process">Original child, possibly already gone.</param>
    /// <param name="scope">Native family, independent of the parent.</param>
    /// <param name="cancellationToken">Shared five-second technical deadline.</param>
    /// <returns>A task completing only after both termination operations succeed.</returns>
    private static async Task TerminateParentAndFamilyAsync(Process process, ProcessScope scope, CancellationToken cancellationToken)
    {
        try
        {
            await TerminateParentAsync(process, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await scope.TerminateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Stops and reaps the parent so it cannot create a process session after cleanup.</summary>
    /// <param name="process">Hook or command process.</param>
    /// <param name="cancellationToken">Technical termination deadline.</param>
    /// <returns>A task completing when the direct process exits.</returns>
    private static async Task TerminateParentAsync(Process process, CancellationToken cancellationToken)
    {
        if (!process.HasExited)
        {
            process.Kill();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Force l'arrêt de l'arbre si l'enfant est encore actif, puis attend sa terminaison au plus cinq secondes.</summary>
    /// <param name="process">Processus enfant dont l'arrêt doit être confirmé.</param>
    /// <returns>Une tâche terminée dès que la sortie de l'enfant est confirmée.</returns>
    /// <exception cref="OperationCanceledException">La confirmation dépasse le délai technique de cinq secondes.</exception>
    internal static async Task EnsureTerminatedAsync(Process process)
    {
        if (!process.HasExited)
        {
            using CancellationTokenSource termination = new(TimeSpan.FromSeconds(5));
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(termination.Token).ConfigureAwait(false);
        }
    }
}
