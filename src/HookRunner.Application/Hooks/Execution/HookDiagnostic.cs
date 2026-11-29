namespace HookRunner.Application;

/// <summary>Builds an explicit diagnostic from intact instructions and bounded raw output.</summary>
public static class HookDiagnostic
{
    /// <summary>Appends only the first 8,000 characters of each explicitly selected raw output.</summary>
    /// <param name="instructions">Business instructions, preserved in full.</param>
    /// <param name="rawOutputs">Raw command or prompt outputs deliberately included by the strategy.</param>
    /// <returns>Instructions followed by bounded raw outputs, separated by newlines.</returns>
    /// <remarks>Original results remain unchanged. Context never attempts to parse this text.</remarks>
    public static string Create(string instructions, params string[] rawOutputs)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(rawOutputs);
        IEnumerable<string> bounded = rawOutputs.Select(output => output[..Math.Min(output.Length, 8000)]);
        return string.Join(Environment.NewLine, new[] { instructions }.Concat(bounded));
    }
}
