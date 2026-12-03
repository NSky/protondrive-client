using System.Globalization;
using System.Text;

namespace NSkyLabs.ProtonDrive.Cli.Service;

/// <summary>
/// The background sync's log on Windows, where there is no journal: one timestamped line per output line. When the
/// file passes <see cref="MaxBytes"/> it becomes <c>&lt;name&gt;.1</c> (replacing the one before) and a new file
/// starts, so at most two files are kept.
/// </summary>
internal sealed class BackgroundLog : IDisposable
{
    public const long MaxBytes = 5 * 1024 * 1024;

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly Func<DateTimeOffset> _now;
    private readonly Lock _lock = new();
    private StreamWriter _writer;

    public BackgroundLog(string path, long maxBytes = MaxBytes, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _maxBytes = maxBytes;
        _now = now ?? (() => DateTimeOffset.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _writer = Open();
    }

    public void WriteLine(string line)
    {
        lock (_lock)
        {
            if (_writer.BaseStream.Length >= _maxBytes)
            {
                _writer.Dispose();
                File.Move(_path, _path + ".1", overwrite: true);
                _writer = Open();
            }

            _writer.Write(_now().ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture));
            _writer.WriteLine(line);
        }
    }

    /// <summary>The last <paramref name="count"/> lines of the log; none when it does not exist yet.</summary>
    public static IReadOnlyList<string> Tail(string path, int count)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new Queue<string>(count + 1);
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > count)
                {
                    lines.Dequeue();
                }
            }

            return [.. lines];
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer.Dispose();
        }
    }

    // Others may read it while it is written (service status); every line is flushed at once.
    private StreamWriter Open() =>
        new(new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };
}
