namespace HookRunner.Application;

/// <summary>Runs local commands for a hook without interpreting their results.</summary>
public interface ICommandExecutor
{
    /// <summary>Runs a command and captures both complete output streams.</summary>
    /// <param name="request">Executable, literal arguments and directory selected by the hook.</param>
    /// <param name="cancellationToken">Invocation cancellation; no fresh timeout budget is started.</param>
    /// <returns>The native exit code and unabridged output streams.</returns>
    /// <remarks>Launch, capture and termination failures propagate as technical errors.</remarks>
    Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken cancellationToken);
}
