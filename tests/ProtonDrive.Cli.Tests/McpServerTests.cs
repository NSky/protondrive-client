using System.Text;
using ModelContextProtocol.Protocol;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class McpServerTests : IDisposable
{
    // Resolved, as the server resolves --local-dir: /private/var on macOS, long names on Windows.
    private readonly string _temp = McpPaths.RealPath(Directory.CreateTempSubdirectory("protondrive-mcp-tests-").FullName)!;
    private readonly FakeDrive _drive = new();

    public McpServerTests()
    {
        // /Work/, /Work/Empty/, /Work/notes.txt
        _drive.Folder("/Work");
        _drive.Folder("/Work/Empty");
        _drive.File("/Work/notes.txt", "hello");
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void Options_default_to_no_local_files_and_a_read_limit()
    {
        var options = McpOptions.Parse([]);

        Assert.False(options.ReadOnly);
        Assert.Null(options.LocalDirectory);
        Assert.True(options.AllowContent);
        Assert.Equal(1024 * 1024, options.MaxReadBytes);
    }

    [Fact]
    public void Options_are_parsed()
    {
        var options = McpOptions.Parse(["--read-only", "--root", "/Work", "--local-dir", "/tmp/x", "--no-content", "--max-read", "64K", "-q"]);

        Assert.True(options.ReadOnly);
        Assert.Equal("/Work", options.Root);
        Assert.Equal("/tmp/x", options.LocalDirectory);
        Assert.False(options.AllowContent);
        Assert.Equal(64 * 1024, options.MaxReadBytes);
    }

    [Fact]
    public void Values_can_be_joined_to_their_option_with_an_equals_sign()
    {
        // MCP clients build named arguments from the registry's server.json as --flag=value.
        var options = McpOptions.Parse(["--root=/Shared with AI", "--local-dir=/tmp/a=b", "--max-read=4M"]);

        Assert.Equal("/Shared with AI", options.Root);
        Assert.Equal("/tmp/a=b", options.LocalDirectory);
        Assert.Equal(4 * 1024 * 1024, options.MaxReadBytes);
    }

    [Fact]
    public void Every_argument_the_registry_lists_is_accepted()
    {
        var root = Directory.GetParent(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Join(root.FullName, "server.json")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Join(root.FullName, "server.json")));
        var package = json.RootElement.GetProperty("packages")[0];
        Assert.Equal("@nskylabs/protondrive-cli", package.GetProperty("identifier").GetString());

        var arguments = package.GetProperty("packageArguments").EnumerateArray().ToList();
        Assert.Equal("mcp", arguments[0].GetProperty("value").GetString());

        // What a client runs after "protondrive mcp": every named argument with a value.
        var named = arguments.Skip(1).Select(a => $"{a.GetProperty("name").GetString()}=/value").ToArray();
        Assert.NotEmpty(named);
        McpOptions.Parse(named);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--root")]
    [InlineData("--root=")]
    [InlineData("--read-only=yes")]
    [InlineData("--bogus=1")]
    [InlineData("--root", "--read-only")]
    [InlineData("--max-read", "0")]
    [InlineData("--max-read", "-5")]
    [InlineData("--max-read", "lots")]
    public void Bad_options_are_refused(params string[] args)
    {
        Assert.Throws<McpUsageException>(() => McpOptions.Parse(args));
    }

    [Theory]
    [InlineData(null, "/Work")]
    [InlineData("/", "/Work")]
    [InlineData("Docs/a.txt", "/Work/Docs/a.txt")]
    [InlineData("/../../etc", "/Work/etc")]
    [InlineData("Docs/../../../Private", "/Work/Private")]
    public void Remote_paths_stay_inside_the_root(string? path, string expected)
    {
        Assert.Equal(expected, new McpPaths("/Work", null).Remote(path));
    }

    [Fact]
    public void Without_a_root_paths_are_in_my_files()
    {
        Assert.Equal("/Docs", new McpPaths(null, null).Remote("Docs"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("..")]
    [InlineData("Docs/..")]
    public void The_root_itself_cannot_be_moved_renamed_or_trashed(string path)
    {
        Assert.Throws<McpPathException>(() => new McpPaths("/Work", null).RemoteItem(path));
        Assert.Throws<McpPathException>(() => new McpPaths(null, null).RemoteItem(path));
    }

    [Fact]
    public void Local_files_are_off_without_local_dir()
    {
        var error = Assert.Throws<McpPathException>(() => new McpPaths(null, null).Local("a.txt"));
        Assert.Contains("--local-dir", error.Message);
    }

    [Fact]
    public void Local_paths_resolve_inside_the_local_folder()
    {
        var paths = new McpPaths(null, _temp);

        Assert.Equal(Path.Join(_temp, "a.txt"), paths.Local("a.txt"));
        Assert.Equal(Path.Join(_temp, "new", "deeper"), paths.Local("new/deeper"));
        Assert.Equal(_temp, paths.Local("."));
        Assert.Equal(_temp, paths.Local(""));
        Assert.Equal(Path.Join(_temp, "b"), paths.Local(Path.Join(_temp, "b")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData("/etc/passwd")]
    [InlineData("sub/../../x")]
    public void Local_paths_outside_the_local_folder_are_refused(string path)
    {
        Directory.CreateDirectory(Path.Join(_temp, "sub"));
        Assert.Throws<McpPathException>(() => new McpPaths(null, Path.Join(_temp, "sub")).Local(path));
    }

    [Fact]
    public void A_symbolic_link_that_leads_out_is_refused()
    {
        var inside = Directory.CreateDirectory(Path.Join(_temp, "inside")).FullName;
        var outside = Directory.CreateDirectory(Path.Join(_temp, "outside")).FullName;
        File.WriteAllText(Path.Join(outside, "secret"), "x");
        Directory.CreateSymbolicLink(Path.Join(inside, "escape"), outside);
        File.CreateSymbolicLink(Path.Join(inside, "dangling"), Path.Join(_temp, "nowhere"));

        var paths = new McpPaths(null, inside);

        Assert.Throws<McpPathException>(() => paths.Local("escape/secret"));
        Assert.Throws<McpPathException>(() => paths.Local("escape/new-file"));
        Assert.Throws<McpPathException>(() => paths.Local("dangling"));
    }

    [Fact]
    public void A_link_to_the_local_folder_itself_is_allowed()
    {
        var real = Directory.CreateDirectory(Path.Join(_temp, "real")).FullName;
        var link = Path.Join(_temp, "link");
        Directory.CreateSymbolicLink(link, real);

        var paths = new McpPaths(null, link);

        Assert.Equal(real, paths.LocalDirectory);
        Assert.Equal(Path.Join(real, "a"), paths.Local("a"));
    }

    [Fact(Skip = "Windows paths", SkipUnless = nameof(IsWindows))]
    public void On_Windows_case_is_ignored_and_other_drives_shares_and_junctions_are_refused()
    {
        var inside = Directory.CreateDirectory(Path.Join(_temp, "inside")).FullName;
        var outside = Directory.CreateDirectory(Path.Join(_temp, "outside")).FullName;
        var junction = Path.Join(inside, "junction");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", junction, outside]) { RedirectStandardOutput = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            var paths = new McpPaths(null, inside);

            Assert.Equal(Path.Join(inside, "a.txt"), paths.Local(inside.ToUpperInvariant() + @"\a.txt"), ignoreCase: true);
            Assert.Throws<McpPathException>(() => paths.Local(@"C:\Windows\win.ini"));
            Assert.Throws<McpPathException>(() => paths.Local(@"\\server\share\x"));
            Assert.Throws<McpPathException>(() => paths.Local(@"junction\secret"));
            Assert.Throws<McpUsageException>(() => new McpPaths(null, @"C:\"));
        }
        finally
        {
            // Removes only the junction: a recursive delete of the temporary folder fails on it.
            Directory.Delete(junction);
        }
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    [Fact]
    public void The_local_folder_must_exist_and_not_be_the_file_system_root()
    {
        Assert.Throws<McpUsageException>(() => new McpPaths(null, Path.Join(_temp, "missing")));
        Assert.Throws<McpUsageException>(() => new McpPaths(null, "/"));
    }

    [Fact]
    public void Text_is_returned_and_binary_is_refused()
    {
        Assert.Equal("héllo\n", TextFileReader.Decode(Encoding.UTF8.GetBytes("héllo\n")).Text);
        Assert.Equal("bom", TextFileReader.Decode([0xEF, 0xBB, 0xBF, (byte)'b', (byte)'o', (byte)'m']).Text);
        Assert.Equal(TextReadOutcome.NotUtf8, TextFileReader.Decode([0xFF, 0xFE, 0x00, 0x41]).Outcome);
        Assert.Equal(TextReadOutcome.Binary, TextFileReader.Decode([(byte)'a', 0, (byte)'b']).Outcome);
    }

    [Fact]
    public void The_server_words_read_failures_with_its_own_tools_and_options()
    {
        Assert.Equal(
            "/a.bin looks like a binary file. Use download to save it into the local folder instead.",
            McpServerCommand.DescribeReadFailure("/a.bin", new TextReadResult(TextReadOutcome.Binary), 1024));
        Assert.Equal(
            "/big.txt is 2,048 bytes; this server reads files up to 1,024 bytes (--max-read).",
            McpServerCommand.DescribeReadFailure("/big.txt", new TextReadResult(TextReadOutcome.TooLarge) { Size = 2048 }, 1024));
        Assert.Contains("larger than 1,024 bytes", McpServerCommand.DescribeReadFailure("/big.txt", new TextReadResult(TextReadOutcome.TooLarge), 1024));
    }

    [Fact]
    public void The_read_buffer_stops_at_the_limit()
    {
        using var stream = new TextFileReader.LimitedMemoryStream(4);
        stream.Write([1, 2, 3, 4]);

        Assert.Throws<IOException>(() => stream.Write([5]));
        Assert.True(stream.LimitExceeded);
    }

    // ---- The tools, on the in-memory drive ----

    [Fact]
    public async Task Folders_are_listed_inside_the_root()
    {
        var tools = Tools(root: "/Work");

        var listed = await tools.ListFolderAsync("/", Ct);
        var empty = await tools.ListFolderAsync("Empty", Ct);

        Assert.False(listed.IsError);
        Assert.Matches(@"^d  \S+ \S+     -  Empty/\n-  \S+ \S+   5 B  notes\.txt$", Text(listed));
        Assert.Equal("/Work/Empty: empty folder", Text(empty));
    }

    [Fact]
    public async Task A_missing_path_is_an_error_result_not_an_exception()
    {
        var result = await Tools().ListFolderAsync("/nope", Ct);

        Assert.True(result.IsError);
        Assert.Contains("/nope", Text(result));
    }

    [Fact]
    public async Task Text_is_returned_exactly_and_folders_are_refused_in_the_server_s_words()
    {
        var tools = Tools();

        Assert.Equal("hello", Text(await tools.ReadTextFileAsync("/Work/notes.txt", Ct)));

        var folder = await tools.ReadTextFileAsync("/Work", Ct);
        Assert.True(folder.IsError);
        Assert.Equal("/Work is a folder. Use list_folder to see what is in it.", Text(folder));
    }

    [Fact]
    public async Task Messages_name_the_tools_parameters_not_command_line_options()
    {
        var tools = Tools();

        var trash = await tools.TrashAsync(["/Work/Empty"], recursive: false, Ct);
        var mkdir = await tools.CreateFolderAsync(["/Missing/New"], parents: false, Ct);
        var rename = await tools.RenameAsync("/Work/notes.txt", "a/b", Ct);

        Assert.EndsWith("Nothing was moved to the trash. To trash folders with everything in them, set recursive to true.", Text(trash));
        Assert.Equal("/Missing does not exist. Set parents to true to create missing parent folders.", Text(mkdir));
        Assert.Equal("The new name cannot contain '/'. To move an item to another folder, use the move tool.", Text(rename));
        Assert.All([trash, mkdir, rename], r => Assert.True(r.IsError));
        Assert.DoesNotContain("--", Text(trash) + Text(mkdir) + Text(rename));
        Assert.True(_drive.Exists("/Work/Empty"));
    }

    [Fact]
    public async Task Changes_report_each_item_and_a_taken_name_moves_nothing()
    {
        var tools = Tools();

        var moved = await tools.MoveAsync(["/Work/notes.txt"], "/Work/Empty", Ct);
        _drive.File("/Work/notes.txt", "again");
        var taken = await tools.MoveAsync(["/Work/notes.txt"], "/Work/Empty", Ct);
        var trashed = await tools.TrashAsync(["/Work/Empty/notes.txt"], recursive: false, Ct);

        Assert.Equal("Moved /Work/notes.txt -> /Work/Empty/notes.txt", Text(moved));
        Assert.True(taken.IsError);
        Assert.EndsWith("Nothing was moved.", Text(taken));
        Assert.Equal("Moved /Work/Empty/notes.txt to the trash", Text(trashed));
    }

    [Fact]
    public async Task Files_go_up_and_down_only_through_the_local_folder()
    {
        var tools = Tools();
        File.WriteAllText(Path.Join(_temp, "up.txt"), "up");

        var up = await tools.UploadAsync("up.txt", "/Work", Ct);
        var down = await tools.DownloadAsync("/Work/notes.txt", "saved", Ct);
        var outside = await tools.UploadAsync("/etc/hostname", "/Work", Ct);

        Assert.Equal("Uploaded 1 of 1 file(s), 2 bytes, to /Work.", Text(up));
        Assert.Equal($"Downloaded 1 of 1 file(s), 5 bytes, to {Path.Join(_temp, "saved")}.", Text(down));
        Assert.Equal("hello", File.ReadAllText(Path.Join(_temp, "saved", "notes.txt")));
        Assert.True(outside.IsError);
        Assert.Contains("outside the local folder", Text(outside));
    }

    [Fact]
    public async Task Tools_never_write_to_the_console()
    {
        var tools = Tools();
        var (output, error) = (Console.Out, Console.Error);
        var console = new StringWriter();
        Console.SetOut(console);
        Console.SetError(console);
        try
        {
            await tools.ListFolderAsync("/Work", Ct);
            await tools.CreateFolderAsync(["/Work/New"], parents: false, Ct);
            await tools.TrashAsync(["/Work/New"], recursive: true, Ct);
            await tools.ListFolderAsync("/nope", Ct);
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
        }

        Assert.Equal(string.Empty, console.ToString());
    }

    [Fact]
    public void Read_only_offers_no_tool_that_changes_proton_drive()
    {
        var names = Names(new McpOptions { ReadOnly = true }, new McpPaths(null, _temp));

        Assert.Equal(["list_folder", "get_info", "read_text_file", "download"], names);
    }

    [Fact]
    public void Without_local_dir_or_content_those_tools_are_left_out()
    {
        var names = Names(new McpOptions { AllowContent = false }, new McpPaths(null, null));

        Assert.Equal(["list_folder", "get_info", "create_folder", "move", "rename", "trash"], names);
    }

    [Fact]
    public void Tools_carry_hints_and_trash_is_the_only_destructive_one()
    {
        var tools = McpServerCommand.CreateTools(null!, new McpOptions(), new McpPaths(null, _temp));

        Assert.Equal(["trash"], tools.Where(t => t.ProtocolTool.Annotations?.DestructiveHint == true).Select(t => t.ProtocolTool.Name));
        Assert.All(
            tools.Where(t => t.ProtocolTool.Name is "list_folder" or "get_info" or "read_text_file"),
            t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.DoesNotContain(tools, t => t.ProtocolTool.Name.Contains("delete", StringComparison.Ordinal));
    }

    [Fact]
    public void Optional_parameters_are_not_required_in_the_schema()
    {
        var tools = McpServerCommand.CreateTools(null!, new McpOptions(), new McpPaths(null, _temp));
        var trash = tools.Single(t => t.ProtocolTool.Name == "trash").ProtocolTool.InputSchema;

        var required = trash.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["paths"], required);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private McpTools Tools(string? root = null) =>
        new(new McpDrive(new DriveFiles(_drive), () => [], null), new McpOptions(), new McpPaths(root, _temp));

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static List<string> Names(McpOptions options, McpPaths paths)
    {
        return McpServerCommand.CreateTools(null!, options, paths).Select(t => t.ProtocolTool.Name).ToList();
    }
}
