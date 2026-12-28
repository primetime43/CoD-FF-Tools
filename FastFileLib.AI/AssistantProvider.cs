namespace FastFileLib.AI;

// Numeric values are stored in existing editor settings.
public enum AssistantProvider { OpenAI = 0, Claude = 1, Ollama = 2, LMStudio = 3 }

public static class AssistantProviders
{
    public static bool IsLocal(this AssistantProvider provider) =>
        provider is AssistantProvider.Ollama or AssistantProvider.LMStudio;

    public static string DisplayName(this AssistantProvider provider) =>
        provider == AssistantProvider.LMStudio ? "LM Studio" : provider.ToString();

    public static int DefaultPort(this AssistantProvider provider) => provider switch
    {
        AssistantProvider.Ollama => 11434,
        AssistantProvider.LMStudio => 1234,
        _ => throw new ArgumentException("Choose a local provider.")
    };

    // A signed-in Ollama server can forward cloud model requests even when accessed on loopback.
    public static bool AllowsModel(this AssistantProvider provider, string model) =>
        !string.IsNullOrWhiteSpace(model) && (provider != AssistantProvider.Ollama ||
            !model.Split(':', '-').Contains("cloud", StringComparer.OrdinalIgnoreCase));
}
