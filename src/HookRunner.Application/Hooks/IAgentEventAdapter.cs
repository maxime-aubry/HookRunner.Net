namespace HookRunner.Application;

/// <summary>Traduit le protocole natif d'un agent en données neutres d'invocation.</summary>
public interface IAgentEventAdapter
{
    /// <summary>Identifiant non vide de l'agent, utilisé tel quel et sensible à la casse.</summary>
    string Agent { get; }

    /// <summary>Valide l'événement natif et le traduit sans exécuter de hook ni modifier son état.</summary>
    /// <param name="json">Texte natif complet reçu sur stdin, à conserver sans modification.</param>
    /// <returns>
    /// Une invocation dont Agent correspond à cet adapter, avec session, événement et dossier absolu existant.
    /// </returns>
    /// <remarks>
    /// OriginalJson conserve exactement le texte reçu. Une entrée inexploitable lève une exception
    /// explicite au lieu de produire une invocation de secours ; son diagnostic est traduit par l'hôte.
    /// </remarks>
    InvocationData Parse(string json);
}
