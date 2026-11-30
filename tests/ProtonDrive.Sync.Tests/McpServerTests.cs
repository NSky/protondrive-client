using System.Text;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class McpServerTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-mcp-tests-").FullName;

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

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--root")]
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

    [Fact]
    public async Task A_command_s_output_is_captured_and_the_console_restored()
    {
        var (output, error) = (Console.Out, Console.Error);

        var (exitCode, text) = await CommandCapture.RunAsync(
            () =>
            {
                Console.WriteLine("to stdout");
                Console.Error.WriteLine("to stderr");
                return Task.FromResult(3);
            },
            CancellationToken.None);

        Assert.Equal(3, exitCode);
        Assert.Equal($"to stdout{Environment.NewLine}to stderr", text);
        Assert.Same(output, Console.Out);
        Assert.Same(error, Console.Error);
    }

    [Fact]
    public async Task A_command_that_throws_becomes_an_error_message()
    {
        var (exitCode, text) = await CommandCapture.RunAsync(() => throw new InvalidOperationException("boom"), CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("Error: boom", text);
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

    private static List<string> Names(McpOptions options, McpPaths paths)
    {
        return McpServerCommand.CreateTools(null!, options, paths).Select(t => t.ProtocolTool.Name).ToList();
    }
}
