using HookRunner.Application;

namespace HookRunner.Cli;

/// <summary>Indexe les adapters enregistrés pour sélectionner un protocole explicite sans valeur de secours.</summary>
internal sealed class AgentEventAdapters
{
    private readonly Dictionary<string, IAgentEventAdapter> adapters = [with(StringComparer.Ordinal)];

    /// <summary>Construit l'index en refusant les identifiants vides et les doublons.</summary>
    /// <param name="registrations">Adapters fournis par la composition et le consommateur.</param>
    /// <exception cref="InvalidOperationException">Un identifiant est vide ou enregistré plusieurs fois.</exception>
    public AgentEventAdapters(IEnumerable<IAgentEventAdapter> registrations)
    {
        foreach (IAgentEventAdapter adapter in registrations)
        {
            string agent = adapter.Agent;
            if (string.IsNullOrWhiteSpace(agent))
            {
                throw new InvalidOperationException("An event adapter must have a non-empty agent identifier.");
            }

            if (!adapters.TryAdd(agent, adapter))
            {
                throw new InvalidOperationException($"Multiple event adapters are registered for agent '{agent}'.");
            }
        }
    }

    /// <summary>Résout l'agent demandé par correspondance exacte avant toute lecture de stdin.</summary>
    /// <param name="agent">Identifiant explicitement fourni par la commande.</param>
    /// <returns>L'adapter enregistré pour cet identifiant.</returns>
    /// <exception cref="ArgumentException">Aucun adapter n'est enregistré pour cet identifiant.</exception>
    public IAgentEventAdapter GetRequired(string agent)
    {
        if (!adapters.TryGetValue(agent, out IAgentEventAdapter? adapter))
        {
            throw new ArgumentException($"No event adapter is registered for agent '{agent}'.");
        }

        return adapter;
    }
}
