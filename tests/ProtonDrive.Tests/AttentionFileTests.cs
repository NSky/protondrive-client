using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Text;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// The "needs attention" summary is printed at login with cat (/etc/profile.d/protondrive.sh), past the app's
/// terminal filter, and the notice file in the synced folder may be printed the same way. Neither may carry anything
/// that controls the terminal, whatever an error message or item name contains.
/// </summary>
public sealed class AttentionFileTests : IDisposable
{
    private const string Hostile = "a \u001b]0;title \u0007 b \u001b[2A c \u202E d \u009B e";

    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-attention-files-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void The_summary_is_one_line_with_control_characters_shown_as_escapes()
    {
        var (attention, pair) = Setup();

        attention.Raise(pair, new AttentionNotice(AttentionKind.Failing) { Reason = Hostile + "\nsecond line", Count = 3 });

        var summary = File.ReadAllText(attention.SummaryPath(pair));
        var line = summary.TrimEnd('\n');
        Assert.DoesNotContain(line, c => VisibleText.NeedsEscape(c, keepLayout: false));
        Assert.Contains("\\x1B]0;title", summary);
        Assert.Contains("\\u202E", summary);
    }

    [Fact]
    public void The_notice_file_keeps_its_lines_and_escapes_the_rest()
    {
        var (attention, pair) = Setup();

        attention.Raise(pair, new AttentionNotice(AttentionKind.Failing) { Reason = Hostile, Count = 3 });

        var notice = File.ReadAllText(SyncAttention.NoticePath(pair));
        Assert.Contains("\n", notice);
        Assert.DoesNotContain(notice, c => VisibleText.NeedsEscape(c, keepLayout: true));
        Assert.Contains("\\x1B[2A", notice);
    }

    [Theory]
    [InlineData("plain name.txt", false, "plain name.txt")]
    [InlineData("tab\tand line", true, "tab\tand line")]
    [InlineData("tab\tand line", false, "tab\\x09and line")]
    [InlineData("\u00ff\u2069", false, "\u00ff\\u2069")]
    [InlineData("windows\r\nline", true, "windows\r\nline")]
    [InlineData("windows\r\nline", false, "windows\\x0D\\x0Aline")]
    [InlineData("over\rwrite\r", true, "over\\x0Dwrite\\x0D")]
    [InlineData("twice\r\r\n", true, "twice\\x0D\r\n")]
    public void Escaping_keeps_ordinary_text_and_shows_the_rest(string text, bool keepLayout, string shown)
    {
        Assert.Equal(shown, VisibleText.Escape(text, keepLayout));
    }

    private (SyncAttention Attention, SyncPair Pair) Setup()
    {
        var options = new ProtonDriveOptions
        {
            ConfigDirectory = Path.Join(_temp, "config"),
            StateDirectory = Path.Join(_temp, "state"),
            AppVersion = "test",
            UserAgent = "test",
        };
        var local = Directory.CreateDirectory(Path.Join(_temp, "local")).FullName;
        var pair = new SyncPair { Id = "p1", LocalPath = local, RemotePath = "/Docs", RemoteRootUid = "vol~docs" };
        return (new SyncAttention(options), pair);
    }
}
