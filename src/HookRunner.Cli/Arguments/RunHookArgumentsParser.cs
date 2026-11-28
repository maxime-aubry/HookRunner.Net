using HookRunner.Application;

namespace HookRunner.Cli;

/// <summary>Analyse des arguments applicatifs de la commande execute.</summary>
internal static class RunHookArgumentsParser
{
    /// <summary>Analyse execute, le nom du hook et les options explicites de l'invocation.</summary>
    /// <param name="args">Arguments applicatifs, sans les options du lanceur dotnet.</param>
    /// <returns>Les arguments typés et l'agent ; timeout absent à null et projets absents sous forme de liste vide.</returns>
    /// <remarks>
    /// Les noms de projets sont séparés sur les virgules et leurs espaces périphériques retirés. Leur résolution
    /// reste à la charge du préparateur.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// La commande, le nom, l'agent, le timeout ou une option est absent, répété ou invalide.
    /// </exception>
    public static ParsedRunHookArguments Parse(string[] args)
    {
        string hookName = ParseHookName(args);
        Dictionary<string, string> options = ParseOptions(args);
        string agent = ParseAgent(options);
        int? timeoutSeconds = ParseTimeout(options);
        string[] projectNames = ParseProjectNames(options);
        RunHookArgs hookArgs = new(hookName, timeoutSeconds, projectNames);
        return new ParsedRunHookArguments(hookArgs, agent);
    }

    /// <summary>Valide la forme de la commande execute et lit le nom du hook.</summary>
    /// <param name="args">Commande complète, commençant par execute et le nom du hook.</param>
    /// <returns>Le nom du hook tel que fourni, sans résolution de stratégie.</returns>
    /// <exception cref="ArgumentException">La commande ou le nom du hook est absent ou invalide.</exception>
    private static string ParseHookName(string[] args)
    {
        if (args.Length < 2 || args[0] != "execute"
            || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Usage: execute <hook-name> --agent <codex|claude> [--timeout <seconds>] [--projects <names>].");
        }

        return args[1];
    }

    /// <summary>Lit et valide l'agent explicitement sélectionné pour l'invocation.</summary>
    /// <param name="options">Options collectées depuis la commande.</param>
    /// <returns>Le nom d'agent codex ou claude, sensible à la casse.</returns>
    /// <exception cref="ArgumentException">L'agent est absent ou inconnu.</exception>
    private static string ParseAgent(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--agent", out string? agent) || agent is not ("codex" or "claude"))
        {
            throw new ArgumentException("An explicit --agent codex or --agent claude is required.");
        }

        return agent;
    }

    /// <summary>Convertit la surcharge facultative du timeout.</summary>
    /// <param name="options">Options collectées depuis la commande.</param>
    /// <returns>Le timeout positif en secondes, ou null en l'absence de surcharge.</returns>
    /// <exception cref="ArgumentException">Le timeout fourni n'est pas un entier strictement positif.</exception>
    private static int? ParseTimeout(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--timeout", out string? timeoutValue))
        {
            return null;
        }

        return TimeoutSecondsParser.Parse(timeoutValue);
    }

    /// <summary>Sépare les noms de projets et retire leurs espaces périphériques.</summary>
    /// <param name="options">Options collectées depuis la commande.</param>
    /// <returns>Les noms demandés, y compris les entrées vides ; une liste vide si l'option est absente.</returns>
    /// <remarks>La validation et la résolution des projets restent à la charge du préparateur.</remarks>
    private static string[] ParseProjectNames(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--projects", out string? projectSelection))
        {
            return [];
        }

        return projectSelection.Split(',', StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Collecte les paires nom-valeur suivant le nom du hook en refusant les options inconnues ou répétées.
    /// </summary>
    /// <param name="args">Commande complète dont les options commencent au troisième argument.</param>
    /// <returns>
    /// Un dictionnaire sensible à la casse contenant agent, timeout et projets lorsqu'ils sont fournis.
    /// </returns>
    /// <exception cref="ArgumentException">Une option est inconnue, répétée ou dépourvue de valeur.</exception>
    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        Dictionary<string, string> options = [with(StringComparer.Ordinal)];
        for (int index = 2; index < args.Length; index += 2)
        {
            string optionName = args[index];
            if (index + 1 >= args.Length || !options.TryAdd(optionName, args[index + 1]))
            {
                throw new ArgumentException($"Missing or repeated option: '{optionName}'.");
            }

            if (optionName is not ("--agent" or "--timeout" or "--projects"))
            {
                throw new ArgumentException($"Unknown option: '{optionName}'.");
            }
        }

        return options;
    }
}
