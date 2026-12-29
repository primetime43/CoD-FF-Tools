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

    public void Play(ReadOnlySpan<byte> data, bool wave)
    {
        Stop();

        string path = Path.Combine(Path.GetTempPath(), _alias + (wave ? ".wav" : ".mp3"));
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                _path = path;
                stream.Write(data);
            }
            Send($"open \"{path}\" type {(wave ? "waveaudio" : "mpegvideo")} alias {_alias}");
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
