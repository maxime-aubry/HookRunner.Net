using HookRunner.Application;

namespace HookRunner.Cli;

/// <summary>Résultat de l'analyse de la commande execute avant lecture de l'événement natif.</summary>
/// <param name="Args">Arguments typés du hook, avant résolution de l'environnement et des projets.</param>
/// <param name="Agent">Agent explicite validé, codex ou claude, déterminant le format de l'événement natif.</param>
internal sealed record ParsedRunHookArguments(RunHookArgs Args, string Agent);
