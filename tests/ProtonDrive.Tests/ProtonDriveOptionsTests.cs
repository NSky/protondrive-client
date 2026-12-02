using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// The libraries keep their data where <see cref="ProtonDriveOptions"/> says, so another app (or a test) can use its
/// own folders without touching the command-line client's.
/// </summary>
public sealed class ProtonDriveOptionsTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-options-tests-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void An_app_s_user_folders_are_named_after_it_and_it_gives_its_own_identity()
    {
        var options = ProtonDriveOptions.ForUser("my-app", "external-drive-myapp@1.0.0-stable", "my-app/1.0");

        Assert.Equal("my-app", Path.GetFileName(options.ConfigDirectory));

        // Linux: ~/.config/my-app and $XDG_STATE_HOME/my-app. Elsewhere: <local application data>/my-app and its
        // state folder; on Windows never the roaming %APPDATA%.
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal("my-app", Path.GetFileName(options.StateDirectory));
        }
        else
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Assert.Equal(Path.Join(local, "my-app"), options.ConfigDirectory);
            Assert.Equal(Path.Join(local, "my-app", "state"), options.StateDirectory);
        }

        if (OperatingSystem.IsWindows())
        {
            Assert.False(options.ConfigDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StringComparison.OrdinalIgnoreCase));
        }

        if (OperatingSystem.IsMacOS())
        {
            Assert.EndsWith(Path.Join("Library", "Application Support", "my-app"), options.ConfigDirectory, StringComparison.Ordinal);
        }

        Assert.NotEqual(options.ConfigDirectory, options.StateDirectory);
        Assert.Equal("external-drive-myapp@1.0.0-stable", options.AppVersion);
        Assert.Equal("my-app/1.0", options.UserAgent);
        Assert.Null(options.HttpLog);
    }

    [Fact]
    public void Sync_state_and_attention_live_under_the_state_folder()
    {
        var options = Options("app");

        Assert.Equal(Path.Join(_temp, "app", "state", "sync"), options.SyncStateDirectory);
        Assert.Equal(Path.Join(_temp, "app", "state", "attention"), options.AttentionDirectory);
    }

    [Fact]
    public void Sync_pairs_are_kept_in_the_given_config_folder()
    {
        var store = new SyncPairStore(Options("app"));

        store.Update(pairs =>
        {
            pairs.Add(Pair("p1", "/home/me/Docs"));
            return true;
        });

        Assert.Equal(Path.Join(_temp, "app", "config", "sync.json"), store.FilePath);
        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(["p1"], store.Load().Select(p => p.Id));
    }

    [Fact]
    public void Two_apps_with_their_own_folders_do_not_see_each_other_s_pairs()
    {
        var cli = new SyncPairStore(Options("cli"));
        var desktop = new SyncPairStore(Options("desktop"));

        cli.Update(pairs =>
        {
            pairs.Add(Pair("p1", "/home/me/Docs"));
            return true;
        });

        Assert.Single(cli.Load());
        Assert.Empty(desktop.Load());
    }

    [Fact]
    public void A_pair_s_database_and_lock_are_in_the_sync_state_folder_and_not_saved_in_sync_json()
    {
        var options = Options("app");
        var store = new SyncPairStore(options);
        var pair = Pair("abc123", "/home/me/Docs");

        Assert.Equal(Path.Join(options.SyncStateDirectory, "abc123.db"), store.DatabasePath(pair));
        Assert.Equal(Path.Join(options.SyncStateDirectory, "abc123.lock"), store.LockPath(pair));

        store.Update(pairs =>
        {
            pairs.Add(pair);
            return true;
        });
        var json = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain(options.StateDirectory, json);
        Assert.Contains("\"localPath\": \"/home/me/Docs\"", json);
    }

    [Fact]
    public void Attention_summaries_are_written_to_the_given_state_folder()
    {
        var options = Options("app");
        var local = Directory.CreateDirectory(Path.Join(_temp, "local")).FullName;
        var pair = Pair("p1", local);
        var attention = new SyncAttention(options);

        attention.Raise(pair, SyncAttention.SessionEndedNotice);

        Assert.True(File.Exists(Path.Join(options.AttentionDirectory, "p1")));
        Assert.Contains("the Proton session has ended", attention.GetSummary(pair));
        Assert.True(File.Exists(SyncAttention.NoticePath(pair)));
        Assert.Null(new SyncAttention(Options("other")).GetSummary(pair));

        attention.Clear(pair);
        Assert.Null(attention.GetSummary(pair));
    }

    [Fact]
    public async Task The_login_is_read_from_the_given_config_folder()
    {
        var options = Options("app");
        var auth = new AuthService(new SessionStore(options.ConfigDirectory), options);

        Assert.Same(options, auth.Options);
        await Assert.ThrowsAsync<NotLoggedInException>(() => auth.ResumeAsync(CancellationToken.None));
    }

    private ProtonDriveOptions Options(string app) => new()
    {
        ConfigDirectory = Path.Join(_temp, app, "config"),
        StateDirectory = Path.Join(_temp, app, "state"),
        AppVersion = "external-drive-test@1.0.0-stable",
        UserAgent = "test/1.0",
    };

    private static SyncPair Pair(string id, string localPath) => new()
    {
        Id = id,
        LocalPath = localPath,
        RemotePath = "/Docs",
        RemoteRootUid = "vol~docs",
    };
}
