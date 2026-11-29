using System.Net;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

public sealed class SyncWatchServiceTests
{
    [Fact]
    public void A_401_is_recognized_directly_and_when_wrapped()
    {
        var unauthorized = new HttpRequestException("401", null, HttpStatusCode.Unauthorized);

        Assert.True(SyncWatchService.IsUnauthorized(unauthorized));
        Assert.True(SyncWatchService.IsUnauthorized(new InvalidOperationException("outer", unauthorized)));
        Assert.True(SyncWatchService.IsUnauthorized(new AggregateException(new IOException(), unauthorized)));
    }

    [Fact]
    public void Other_failures_are_not_treated_as_a_401()
    {
        Assert.False(SyncWatchService.IsUnauthorized(new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable)));
        Assert.False(SyncWatchService.IsUnauthorized(new HttpRequestException("no network")));
        Assert.False(SyncWatchService.IsUnauthorized(new IOException("disk full")));
    }

    [Fact]
    public void Recovery_after_a_401_says_the_sign_in_works_again()
    {
        Assert.StartsWith("signed in to Proton Drive again", SyncWatchService.RecoveryMessage(SyncWatchService.ReportedFailure.Unauthorized));
        Assert.Equal("sync is working again.", SyncWatchService.RecoveryMessage(SyncWatchService.ReportedFailure.Other));
    }

    [Fact]
    public void The_message_names_the_refresh_failure_when_known()
    {
        var ex = new HttpRequestException("Response status code does not indicate success: 401 (Unauthorized).");

        Assert.Equal(
            "Response status code does not indicate success: 401 (Unauthorized). The access token could not be refreshed: the server answered 503 (Service Unavailable).",
            SyncWatchService.DescribeFailure(ex, "the server answered 503 (Service Unavailable)"));
        Assert.Equal(ex.Message, SyncWatchService.DescribeFailure(ex, null));
    }
}
