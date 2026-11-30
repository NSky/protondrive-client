using System.Diagnostics;

namespace NSkyLabs.ProtonDrive.Core.Diagnostics;

/// <summary>
/// What an operation is doing right now, for a status line or a progress bar. Long-running steps (scanning folders,
/// listing the remote tree, saving state) report here; the app decides how to show it. Reporting is cheap (no I/O),
/// so it can be done for every item.
/// </summary>
/// <remarks>
/// <para>Steps go to the <see cref="ActivityTracker"/> of the operation they run in, set with <see cref="Track"/> and
/// carried along with the async flow (into awaited calls, tasks and parallel loops started inside it). Two operations
/// that run at once, each with its own tracker, never see each other's steps. Code that runs without a tracker can
/// still begin steps: nobody sees them.</para>
/// </remarks>
/// <example>
/// <code>
/// var tracker = new ActivityTracker();
/// using (Activity.Track(tracker))
/// {
///     await service.PlanAsync(...);   // its steps show up in tracker.Current
/// }
///
/// // Inside the library:
/// using var step = Activity.Begin("Scanning the local folder", "items");
/// foreach (var entry in entries) { step.Increment(); }
/// </code>
/// </example>
internal static class Activity
{
    private static readonly AsyncLocal<ActivityTracker?> s_tracker = new();

    /// <summary>The tracker steps begun here report to, or <see langword="null"/> when nobody is listening.</summary>
    public static ActivityTracker? Tracker => s_tracker.Value;

    /// <summary>
    /// Reports the steps of the code that runs inside this scope (and of what it starts) to <paramref name="tracker"/>,
    /// until the returned scope is disposed. Dispose it in the same method, as with <c>using</c>.
    /// </summary>
    public static IDisposable Track(ActivityTracker tracker)
    {
        var previous = s_tracker.Value;
        s_tracker.Value = tracker;
        return new TrackingScope(previous);
    }

    /// <summary>Starts a step; it ends when disposed. Steps nest: the previous one is shown again afterwards.</summary>
    /// <param name="description">What is being done, e.g. "Listing the remote folder".</param>
    /// <param name="unit">What <see cref="ActivityStep.Increment"/> counts, e.g. "items"; null for no counter.</param>
    public static ActivityStep Begin(string description, string? unit = null)
    {
        return s_tracker.Value is { } tracker ? tracker.Begin(description, unit) : new ActivityStep(description, unit, parent: null, tracker: null);
    }

    private sealed class TrackingScope(ActivityTracker? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                s_tracker.Value = previous;
            }
        }
    }
}

/// <summary>The steps of one operation (see <see cref="Activity"/>). Thread-safe: parallel work inside it shares it.</summary>
internal sealed class ActivityTracker
{
    private ActivityStep? _current;

    /// <summary>The innermost step in progress, or <see langword="null"/> when idle.</summary>
    public ActivityStep? Current => Volatile.Read(ref _current);

    internal ActivityStep Begin(string description, string? unit)
    {
        var step = new ActivityStep(description, unit, Current, this);
        Volatile.Write(ref _current, step);
        return step;
    }

    internal void End(ActivityStep step)
    {
        Interlocked.CompareExchange(ref _current, step.Parent, step);
    }
}

/// <summary>One step of an operation (see <see cref="Activity"/>). Thread-safe.</summary>
internal sealed class ActivityStep : IDisposable
{
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private long _count;
    private long _total = -1;
    private string? _detail;

    private readonly ActivityTracker? _tracker;

    internal ActivityStep(string description, string? unit, ActivityStep? parent, ActivityTracker? tracker)
    {
        Description = description;
        Unit = unit;
        Parent = parent;
        _tracker = tracker;
    }

    public string Description { get; }

    public string? Unit { get; }

    public ActivityStep? Parent { get; }

    public long Count => Interlocked.Read(ref _count);

    /// <summary>The expected count, or -1 if unknown.</summary>
    public long Total => Interlocked.Read(ref _total);

    /// <summary>The item being worked on, e.g. a folder path.</summary>
    public string? Detail => Volatile.Read(ref _detail);

    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedAt);

    /// <summary>The outermost step this one is part of.</summary>
    public ActivityStep Root
    {
        get
        {
            var step = this;
            while (step.Parent is not null)
            {
                step = step.Parent;
            }

            return step;
        }
    }

    public void Increment(long by = 1) => Interlocked.Add(ref _count, by);

    public void SetTotal(long total) => Interlocked.Exchange(ref _total, total);

    public void SetDetail(string? detail) => Volatile.Write(ref _detail, detail);

    public void Dispose() => _tracker?.End(this);
}
