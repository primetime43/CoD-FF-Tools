using System.Runtime.InteropServices;
using System.Text;

namespace Call_of_Duty_FastFile_Editor.Services;

internal sealed class SoundPreviewPlayer : IDisposable
{
    private readonly string _alias = "WaW" + Guid.NewGuid().ToString("N");
    private string? _path;

    public bool IsPlaying
    {
        get
        {
            if (_path == null)
                return false;
            var result = new StringBuilder(32);
            return MciSendString($"status {_alias} mode", result, result.Capacity, 0) == 0 &&
                result.ToString().Equals("playing", StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Play(ReadOnlySpan<byte> data)
    {
        Stop();
        if (!LooksLikeMp3(data))
            throw new InvalidDataException("This audio payload is not a recognized MP3 stream.");

        string path = Path.Combine(Path.GetTempPath(), _alias + ".mp3");
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                _path = path;
                stream.Write(data);
            }
            Send($"open \"{path}\" type mpegvideo alias {_alias}");
            Send($"play {_alias}");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        if (_path is not { } path)
            return;

        MciSendString($"close {_alias}", null, 0, 0);
        _path = null;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => Stop();

    private static bool LooksLikeMp3(ReadOnlySpan<byte> data) => data.Length >= 4 &&
        (data.StartsWith("ID3"u8) || data[0] == 0xFF && (data[1] & 0xE6) == 0xE2 &&
            (data[1] & 0x18) != 0x08 && (data[2] & 0x0C) != 0x0C);

    private static void Send(string command)
    {
        uint code = MciSendString(command, null, 0, 0);
        if (code == 0)
            return;
        var error = new StringBuilder(256);
        throw new InvalidOperationException(MciGetErrorString(code, error, error.Capacity)
            ? error.ToString() : $"Windows audio error {code}.");
    }

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MciSendString(string command, StringBuilder? result, int resultLength, nint callback);

    [DllImport("winmm.dll", EntryPoint = "mciGetErrorStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool MciGetErrorString(uint code, StringBuilder result, int resultLength);
}
