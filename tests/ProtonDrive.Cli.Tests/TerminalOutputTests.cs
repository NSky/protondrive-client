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
}
