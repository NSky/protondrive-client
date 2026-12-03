using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>Names from Proton Drive and the disk cannot control the terminal.</summary>
public sealed class TerminalOutputTests
{
    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("a\u001b]0;owned\u0007b", "a\\x1B]0;owned\\x07b")]
    [InlineData("line\rover", "line\\x0Dover")]
    [InlineData("two\nlines", "two\\x0Alines")]
    [InlineData("tab\there", "tab\\x09here")]
    [InlineData("csi\u009b2J", "csi\\x9B2J")]
    [InlineData("gpj.\u202eexe", "gpj.\\u202Eexe")]
    [InlineData("caf\u00e9 \u65e5\u672c", "caf\u00e9 \u65e5\u672c")]
    public void A_name_is_shown_on_one_line_without_control_characters(string name, string shown)
    {
        Assert.Equal(shown, TerminalOutput.Escape(name, keepLayout: false));
    }

    [Fact]
    public void Messages_keep_line_breaks_and_this_programs_colors_only()
    {
        var colored = "\u001b[1;33mWarning\u001b[0m: two\nlines\tok";
        Assert.Equal(colored, TerminalOutput.Escape(colored, keepLayout: true));

        // Cursor movement, clearing, hidden text and window titles are escaped.
        Assert.Equal("\\x1B[2A\\x1B[J", TerminalOutput.Escape("\u001b[2A\u001b[J", keepLayout: true));
        Assert.Equal("\\x1B[8mhidden", TerminalOutput.Escape("\u001b[8mhidden", keepLayout: true));
        Assert.Equal("\\x1B]0;title\\x07", TerminalOutput.Escape("\u001b]0;title\u0007", keepLayout: true));
        Assert.Equal("end\\x1B", TerminalOutput.Escape("end\u001b", keepLayout: true));
    }

    [Theory]
    [InlineData("1;94")] // help headings
    [InlineData("90")] // dim text on a classic Windows console, which has no faint text
    [InlineData("2")]
    public void The_help_heading_and_dim_colors_get_through(string code)
    {
        var colored = $"\u001b[{code}mtext\u001b[0m";
        Assert.Equal(colored, TerminalOutput.Escape(colored, keepLayout: true));
    }

    [Fact]
    public void Messages_keep_windows_line_breaks_but_not_a_lone_carriage_return()
    {
        // Console.WriteLine adds "\r\n" on Windows: it must stay a line break, not show as \x0D.
        var lines = "User:  me@example.com\r\n\u001b[1mBold\u001b[0m\r\n";
        Assert.Equal(lines, TerminalOutput.Escape(lines, keepLayout: true));

        // A carriage return that is not part of a line break would return to the line start and overwrite it.
        Assert.Equal("100%\\x0Dfake", TerminalOutput.Escape("100%\rfake", keepLayout: true));
        Assert.Equal("end\\x0D", TerminalOutput.Escape("end\r", keepLayout: true));
        Assert.Equal("a\\x0D\r\n", TerminalOutput.Escape("a\r\r\n", keepLayout: true));
    }

    [Fact]
    public void The_terminal_filter_ends_lines_with_the_windows_line_break_unescaped()
    {
        var inner = new StringWriter { NewLine = "\r\n" };
        var writer = new TerminalOutput.FilteringWriter(inner);

        writer.WriteLine("Saved login:   Encrypted with Windows DPAPI");
        writer.WriteLine();
        writer.WriteLine("Logged in at:  {0}", "2026-12-03");
        writer.Write("progress\r");

        Assert.Equal(
            "Saved login:   Encrypted with Windows DPAPI\r\n\r\nLogged in at:  2026-12-03\r\nprogress\\x0D",
            inner.ToString());
    }

    [Fact]
    public void A_name_shows_a_windows_line_break_too()
    {
        Assert.Equal("two\\x0D\\x0Alines", TerminalOutput.Escape("two\r\nlines", keepLayout: false));
    }
}
