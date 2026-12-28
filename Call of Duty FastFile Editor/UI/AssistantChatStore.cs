using Call_of_Duty_FastFile_Editor.Constants;
using FastFileLib.AI;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class AssistantChatStore
{
    private readonly string _path;
    private readonly byte[] _entropy;
    public ScriptChat Chat { get; } = new();
    public string? Warning { get; private set; }

    public AssistantChatStore(string fastFile, AssistantProvider provider, int? port)
    {
        string server = provider.IsLocal() ? $"{provider}:{port ?? provider.DefaultPort()}" : provider.ToString();
        _entropy = SHA256.HashData(Encoding.UTF8.GetBytes($"{server}\n{Path.GetFullPath(fastFile).ToUpperInvariant()}"));
        _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ApplicationConstants.ProgramName, "Chats", Convert.ToHexString(_entropy) + ".bin");
        if (!File.Exists(_path)) return;
        try
        {
            var json = ProtectedData.Unprotect(File.ReadAllBytes(_path), _entropy, DataProtectionScope.CurrentUser);
            Chat = new(JsonSerializer.Deserialize<ChatTurn[]>(json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            Warning = "Could not open saved chat. Start a new chat to resume saving.";
        }
    }

    public void Add(ChatTurn turn)
    {
        Chat.Add(turn);
        if (Warning != null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(Chat.Turns), _entropy, DataProtectionScope.CurrentUser);
            string temp = _path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, _path, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Warning = "Chat could not be saved. It is only available in this window.";
        }
    }

    public void Clear()
    {
        if (Directory.Exists(Path.GetDirectoryName(_path))) File.Delete(_path);
        Chat.Clear();
        Warning = null;
    }
}
