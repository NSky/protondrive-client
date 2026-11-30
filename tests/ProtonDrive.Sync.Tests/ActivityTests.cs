using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

/// <summary>Progress is reported per operation: each one's steps go to its own <see cref="ActivityTracker"/>.</summary>
public sealed class ActivityTests
{
    [Fact]
    public void Steps_go_to_the_tracker_of_the_operation_and_nest()
    {
        var tracker = new ActivityTracker();
        using (Activity.Track(tracker))
        {
            using (var outer = Activity.Begin("Listing", "items"))
            {
                outer.Increment(3);
                Assert.Same(outer, tracker.Current);

                using (var inner = Activity.Begin("Saving"))
                {
                    Assert.Same(inner, tracker.Current);
                    Assert.Same(outer, inner.Root);
                }

                Assert.Same(outer, tracker.Current);
                Assert.Equal(3, tracker.Current!.Count);
            }

            Assert.Null(tracker.Current);
        }
    }

    [Fact]
    public void Without_a_tracker_steps_still_work_and_nobody_sees_them()
    {
        Assert.Null(Activity.Tracker);

        using var step = Activity.Begin("Unobserved", "items");
        step.Increment();
        step.SetTotal(10);
        step.SetDetail("x");

        Assert.Equal(1, step.Count);
    }

    [Fact]
    public void Tracking_ends_with_its_scope_and_restores_the_outer_tracker()
    {
        var outer = new ActivityTracker();
        var inner = new ActivityTracker();

        using (Activity.Track(outer))
        {
            using (Activity.Track(inner))
            {
                Assert.Same(inner, Activity.Tracker);
            }

            Assert.Same(outer, Activity.Tracker);
        }

        Assert.Null(Activity.Tracker);
    }

    [Fact]
    public async Task Two_operations_at_once_do_not_see_each_other_s_steps()
    {
        var first = new ActivityTracker();
        var second = new ActivityTracker();
        using var bothStarted = new Barrier(2);
        using var bothChecked = new Barrier(2);

        async Task RunAsync(ActivityTracker tracker, string name)
        {
            await Task.Yield();
            using (Activity.Track(tracker))
            using (Activity.Begin(name))
            {
                bothStarted.SignalAndWait(TimeSpan.FromSeconds(10));
                Assert.Equal(name, tracker.Current?.Description);
                bothChecked.SignalAndWait(TimeSpan.FromSeconds(10));
            }
        }

        var ct = TestContext.Current.CancellationToken;
        await Task.WhenAll(Task.Run(() => RunAsync(first, "Uploading"), ct), Task.Run(() => RunAsync(second, "Downloading"), ct));

        Assert.Null(first.Current);
        Assert.Null(second.Current);
    }

    [Fact]
    public async Task Work_started_inside_an_operation_reports_to_its_tracker()
    {
        var tracker = new ActivityTracker();
        var seen = new List<string?>();

        using (Activity.Track(tracker))
        {
            await Task.Run(() =>
            {
                using var step = Activity.Begin("In a task");
                lock (seen)
                {
                    seen.Add(tracker.Current?.Description);
                }
            }, TestContext.Current.CancellationToken);

            await Parallel.ForEachAsync(Enumerable.Range(0, 4), TestContext.Current.CancellationToken, async (i, ct) =>
            {
                await Task.Yield();
                Assert.Same(tracker, Activity.Tracker);
            });
        }

        Assert.Equal(["In a task"], seen);
    }

    [Fact]
    public async Task A_service_s_steps_reach_the_tracker_of_the_operation()
    {
        var drive = new FakeDrive();
        drive.Folder("/Docs");
        var tracker = new ActivityTracker();
        string? during = null;
        drive.BeforeCreate = (_, _) => during = tracker.Current?.Description;

        using (Activity.Track(tracker))
        {
            await new MkdirService(drive).CreateAsync([RemotePath.Parse("/Docs/New")], parents: false, null, CancellationToken.None);
        }

        Assert.Equal("Creating folders on Proton Drive", during);
        Assert.Null(tracker.Current);
    }
}
