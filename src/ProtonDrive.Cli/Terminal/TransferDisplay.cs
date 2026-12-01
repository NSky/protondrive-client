using System.Collections.Concurrent;

namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>
/// Shows an upload or download on the terminal: the skipped items once the plan is made, then a line per file in
/// progress (<see cref="TransferProgress"/>) and the log lines. The display starts when the library reports the plan.
/// </summary>
internal sealed class TransferDisplay(string verb, bool showProgress) : ITransferEvents, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TransferProgress.FileTransfer> _files = new(StringComparer.Ordinal);
    private TransferProgress? _progress;

    /// <summary>The plan, once the transfer started; null when it was refused before (an upload with conflicts).</summary>
    public TransferPlan? Plan { get; private set; }

    public long TransferredBytes => _progress?.TransferredBytes ?? 0;

    public TimeSpan Elapsed => _progress?.Elapsed ?? TimeSpan.Zero;

    public void Planned(TransferPlan plan)
    {
        foreach (var skipped in plan.Skipped)
        {
            Console.Error.WriteLine($"Skipping {skipped}");
        }

        Plan = plan;
        _progress = new TransferProgress(verb, plan.FileCount, plan.TotalBytes, showProgress);
    }

    public void FoldersCreated(int count) => WriteLine($"Created {count} folder(s).");

    public void FileStarted(string remotePath, long size) => _files[remotePath] = _progress!.StartFile(remotePath, size);

    public void FileProgress(string remotePath, long bytesSoFar) => _files[remotePath].Report(bytesSoFar);

    public void Retrying(string remotePath, TimeSpan delay, string reason) =>
        WriteLine($"Retrying {remotePath} in {delay.TotalSeconds:0}s ({reason})");

    public void FileFinished(string remotePath, TransferFailure? failure)
    {
        if (_files.TryRemove(remotePath, out var transfer))
        {
            _progress!.FinishFile(transfer, succeeded: failure is null);
        }

        if (failure is not null)
        {
            WriteLine($"Failed {remotePath}: {failure.Message}");
        }
    }

    /// <summary>A line above the progress display (or on stderr before it started).</summary>
    public void WriteLine(string message)
    {
        if (_progress is { } progress)
        {
            progress.WriteLine(message);
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }

    /// <summary>The summary line, such as <c>Uploaded 3 of 4 file(s), 1.2 MB in 3s to /Docs; 1 failed</c>.</summary>
    public string Summary(TransferOutcome outcome)
    {
        var failed = outcome.Files.Count(f => !f.Succeeded);
        var summary = $"{verb} {outcome.Files.Count - failed} of {Plan!.FileCount} file(s), {TransferProgress.FormatBytes(TransferredBytes)} " +
            $"in {TransferProgress.FormatDuration(Elapsed)} to {Plan.Destination}";
        if (Plan.Skipped.Count > 0)
        {
            summary += $"; skipped {Plan.Skipped.Count}";
        }

        if (failed > 0)
        {
            summary += $"; {failed} failed";
        }

        return summary;
    }

    public ValueTask DisposeAsync() => _progress?.DisposeAsync() ?? ValueTask.CompletedTask;
}
