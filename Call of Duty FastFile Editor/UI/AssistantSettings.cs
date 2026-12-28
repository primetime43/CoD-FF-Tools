using Call_of_Duty_FastFile_Editor.Constants;
using FastFileLib.AI;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed record AssistantSettings(bool Enabled = false, AssistantProvider Provider = AssistantProvider.OpenAI,
    string Model = "", string ProtectedKey = "")
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ApplicationConstants.ProgramName, "assistant.json");

    public static AssistantSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<AssistantSettings>(File.ReadAllText(SettingsPath));
            if (settings is { Enabled: true } && Enum.IsDefined(settings.Provider) &&
                !string.IsNullOrWhiteSpace(settings.Model) && !string.IsNullOrWhiteSpace(settings.ProtectedKey))
                return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save()
    {
        if (!Enabled)
        {
            File.Delete(SettingsPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        string temp = SettingsPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static byte[] Entropy(AssistantProvider provider) => Encoding.UTF8.GetBytes($"FastFileLib.AI/{provider}");

    public static AssistantSettings Create(AssistantProvider provider, string model, string key)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(key) || key.Any(c => c < 33 || c > 126))
            throw new ArgumentException("Enter a model ID and an API key without spaces.");
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy(provider), DataProtectionScope.CurrentUser);
        return new(true, provider, model, Convert.ToBase64String(encrypted));
    }

    public string GetKey()
    {
        if (!Enabled) throw new InvalidOperationException("The assistant is disabled.");
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey),
                Entropy(Provider), DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("Enter your API key again in Options → Settings.");
        }
    }
}
