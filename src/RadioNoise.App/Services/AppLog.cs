using System.Globalization;
using System.Text;

namespace RadioNoise.App.Services;

/// <summary>日付ごとのログ。まとめて書き、書き出しは 1 分に 1 回までにする(仕様 9 章、10.1 節)。</summary>
internal sealed class AppLog : IDisposable
{
    private const int FlushDelayMs = 60_000;
    private const int KeepDays = 7;

    private readonly string _directory;
    private readonly StringBuilder _pending = new();
    private readonly Timer _timer;
    private bool _scheduled;

    public AppLog(string directory)
    {
        _directory = directory;
        _timer = new Timer(_ => Flush());
        try
        {
            Directory.CreateDirectory(directory);
            foreach (string file in Directory.GetFiles(directory, "*.log"))
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-KeepDays))
                    File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // ログが書けなくても、本体は動かす。
        }
    }

    public void Write(string message)
    {
        lock (_pending)
        {
            _pending.Append(DateTime.Now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture)).AppendLine(message);
            if (_scheduled)
                return;
            _scheduled = true;
            _timer.Change(FlushDelayMs, Timeout.Infinite);
        }
    }

    public void Flush()
    {
        lock (_pending)
        {
            _scheduled = false;
            if (_pending.Length == 0)
                return;
            try
            {
                string name = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log";
                File.AppendAllText(Path.Combine(_directory, name), _pending.ToString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            _pending.Clear();
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Flush();
    }
}
