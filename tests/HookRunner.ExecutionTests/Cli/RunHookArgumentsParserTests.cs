using HookRunner.Cli;

namespace HookRunner.ExecutionTests;

/// <summary>Contrat du parseur de commande, sans lecture de stdin ni préparation de l'environnement.</summary>
public sealed class RunHookArgumentsParserTests
{
    /// <summary>Les options absentes conservent les valeurs attendues par le préparateur.</summary>
    /// <param name="agent">Agent explicite reconnu.</param>
    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void ParsePreservesDefaults(string agent)
    {
        ParsedRunHookArguments result = RunHookArgumentsParser.Parse(["execute", "HOOK", "--agent", agent]);

        Assert.Equal(agent, result.Agent);
        Assert.Equal("HOOK", result.Args.HookName);
        Assert.Null(result.Args.TimeoutSeconds);
        Assert.Empty(result.Args.Projects);
    }

    /// <summary>Les options explicites sont converties quel que soit leur ordre.</summary>
    /// <param name="agentFirst">Place l'agent avant les autres options plutôt qu'après.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseReadsExplicitOptionsInEitherOrder(bool agentFirst)
    {
        string[] options;
        if (agentFirst)
        {
            options = ["--agent", "codex", "--timeout", "19", "--projects", " Api , Worker "];
        }
        else
        {
            options = ["--projects", " Api , Worker ", "--timeout", "19", "--agent", "codex"];
        }

        ParsedRunHookArguments result = RunHookArgumentsParser.Parse(["execute", "hook", .. options]);

        Assert.Equal("codex", result.Agent);
        Assert.Equal("hook", result.Args.HookName);
        Assert.Equal(19, result.Args.TimeoutSeconds);
        Assert.Equal(["Api", "Worker"], result.Args.Projects);
    }

    /// <summary>Une sélection contenant une entrée vide reste distincte de l'absence de sélection.</summary>
    [Fact]
    public void ParsePreservesEmptyProjectNamesForPreparation()
    {
        ParsedRunHookArguments result = RunHookArgumentsParser.Parse(
            ["execute", "hook", "--agent", "codex", "--projects", "Api, ,Worker"]);

        Assert.Equal(["Api", "", "Worker"], result.Args.Projects);
    }
}
