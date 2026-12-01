using System.Text.RegularExpressions;
using NSkyLabs.ProtonDrive.Cli;
using NSkyLabs.ProtonDrive.Cli.Sync;
using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>
/// The libraries report problems as data and in neutral words; what to run or press is up to the app. The CLI's
/// wording is pinned here so moving it out of the libraries changed nothing for its users.
/// </summary>
public sealed class AttentionTextTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-attention-tests-").FullName;

    private static readonly SyncPair Pair = new() { Id = "p1", LocalPath = "/home/me/Docs", RemotePath = "/Docs", RemoteRootUid = "vol~docs" };

    public static TheoryData<string> Kinds() => [.. Enum.GetNames<AttentionKind>()];

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void The_cli_words_held_deletions_as_before()
    {
        var notice = new AttentionNotice(AttentionKind.DeletionsHeld)
        {
            Reason = "60 deletions is more than the limit of 50.",
            Items = ["/Docs/a.txt", "/Docs/b.txt"],
            Count = 60,
        };

        Assert.Equal("60 local deletion(s) wait for confirmation before being applied on Proton Drive", CliAttentionText.Default.Summary(Pair, notice));
        Assert.Equal(
            """
            60 deletions is more than the limit of 50.
            That many deletions could be an accident, so they were not applied on Proton Drive.
            Everything else keeps syncing.

            Deleted locally, still on Proton Drive:
              /Docs/a.txt
              /Docs/b.txt

            - To delete them on Proton Drive too (they go to its trash), run:
              protondrive sync --force /home/me/Docs
            - To get them back locally instead, download them again, e.g.:
              protondrive download <remote-path> <local-folder>
            """,
            CliAttentionText.Default.Details(Pair, notice));
    }

    [Fact]
    public void The_cli_words_an_ended_session_and_a_failing_folder_as_before()
    {
        Assert.Equal(
            """
            The Proton session has ended (it was signed out, or it expired), so nothing is synced.

            Log in again and restart background sync:
              protondrive login
              protondrive service enable
            """,
            CliAttentionText.Default.Details(Pair, SyncAttention.SessionEndedNotice));

        var failing = new AttentionNotice(AttentionKind.Failing) { Reason = "Network is unreachable.", Count = 3, FailingSince = "2026-11-30 14:05" };
        Assert.Equal("sync is failing: Network is unreachable", CliAttentionText.Default.Summary(Pair, failing));
        Assert.Contains("failed 3 times in a row since 2026-11-30 14:05.", CliAttentionText.Default.Details(Pair, failing));
        Assert.Contains("journalctl --user -u protondrive-sync-watch", CliAttentionText.Default.Details(Pair, failing));
    }

    [Fact]
    public void Long_lists_are_cut_after_fifty_items()
    {
        var items = Enumerable.Range(1, 53).Select(i => $"/Docs/{i}.txt").ToList();

        var list = AttentionText.ListItems(items).Split('\n');

        Assert.Equal(AttentionText.MaxListedItems + 1, list.Length);
        Assert.Equal("  ... and 3 more", list[^1]);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_library_s_own_wording_names_no_command(string kindName)
    {
        var notice = new AttentionNotice(Enum.Parse<AttentionKind>(kindName)) { Reason = "Something happened.", Items = ["/Docs/a.txt"], Count = 1, FailingSince = "today" };
        var text = AttentionText.Default.Summary(Pair, notice) + AttentionText.Default.Details(Pair, notice) + AttentionText.Default.Footer;

        Assert.DoesNotContain("protondrive ", text);
        Assert.DoesNotContain("--", text);
        Assert.DoesNotContain("journalctl", text);
        Assert.False(string.IsNullOrWhiteSpace(AttentionText.Default.Details(Pair, notice)));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_cli_and_the_library_share_their_summaries(string kindName)
    {
        var notice = new AttentionNotice(Enum.Parse<AttentionKind>(kindName)) { Reason = "Why.", Count = 2 };

        Assert.Equal(AttentionText.Default.Summary(Pair, notice), CliAttentionText.Default.Summary(Pair, notice));
    }

    [Fact]
    public void The_notice_file_uses_the_app_s_wording()
    {
        var options = new ProtonDriveOptions { ConfigDirectory = Path.Join(_temp, "config"), StateDirectory = Path.Join(_temp, "state"), AppVersion = "test", UserAgent = "test" };
        var local = Directory.CreateDirectory(Path.Join(_temp, "local")).FullName;
        var pair = Pair with { LocalPath = local };

        new SyncAttention(options, text: CliAttentionText.Default).Raise(pair, SyncAttention.SessionEndedNotice);
        var cli = File.ReadAllText(SyncAttention.NoticePath(pair));

        new SyncAttention(options).Raise(pair, SyncAttention.SessionEndedNotice);
        var neutral = File.ReadAllText(SyncAttention.NoticePath(pair));

        Assert.Contains("Problem: sync stopped: the Proton session has ended, log in again", cli);
        Assert.Contains("  protondrive login", cli);
        Assert.EndsWith("Current state: protondrive sync status\n\nThis file was created by protondrive. It is not synced, and it is removed automatically once the\nproblem is resolved.\n", cli);
        Assert.DoesNotContain("protondrive login", neutral);
        Assert.EndsWith("This file is not synced, and it is removed automatically once the problem is resolved.\n", neutral);
    }

    [Fact]
    public void Not_being_logged_in_is_neutral_and_the_cli_adds_the_command()
    {
        Assert.Equal("Not logged in.", new NotLoggedInException().Message);
        Assert.Equal("Not logged in. Run 'protondrive login' first.", CliMessages.NotLoggedIn);
        Assert.Equal(CliMessages.NotLoggedIn, CliMessages.Describe(new NotLoggedInException()));
        Assert.Equal("boom", CliMessages.Describe(new IOException("boom")));
    }

    /// <summary>
    /// Keeps CLI wording out of the libraries: commands, options and the command name belong to the app. Comments
    /// may mention them.
    /// </summary>
    [Fact]
    public void The_libraries_name_no_cli_command_or_option()
    {
        Assert.Empty(LibraryLinesMatching(new Regex(@"AppInfo\.CommandName|journalctl|""[^""]*\s--(force|parents|recursive|permanent|yes|max-read|local-dir)\b", RegexOptions.CultureInvariant)));
    }

    /// <summary>Everything the user sees is the app's to show: the libraries report through events, results and options.</summary>
    [Fact]
    public void The_libraries_never_write_to_the_console()
    {
        Assert.Empty(LibraryLinesMatching(new Regex(@"\bConsole\.", RegexOptions.CultureInvariant)));
    }

    /// <summary>Lines of code (not comments) in Core and Sync that match <paramref name="pattern"/>.</summary>
    private static List<string> LibraryLinesMatching(Regex pattern)
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();

        foreach (var project in new[] { "ProtonDrive.Core", "ProtonDrive.Sync" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Join(root, "src", project), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var code = lines[i].TrimStart();
                    if (!code.StartsWith("//", StringComparison.Ordinal) && pattern.IsMatch(code))
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {code}");
                    }
                }
            }
        }

        return offenders;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Join(directory.FullName, "ProtonDrive.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (ProtonDrive.slnx) was not found above the test binaries.");
    }
}
