using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>A classic Windows console gets plain ASCII instead of symbols its code page and fonts lack.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class GlyphsTests
{
    [Fact]
    public void Without_symbols_every_glyph_is_ascii()
    {
        var before = ConsoleSupport.Symbols;
        try
        {
            ConsoleSupport.Symbols = false;
            string[] glyphs = [Glyphs.Sync, Glyphs.Download, Glyphs.Upload, Glyphs.Ellipsis, Glyphs.Separator, .. Glyphs.Spinner];
            Assert.All(glyphs, glyph => Assert.True(glyph.All(char.IsAscii), glyph));
            Assert.Equal("<->", Glyphs.Sync);
            Assert.Equal("...", Glyphs.Ellipsis);

            ConsoleSupport.Symbols = true;
            Assert.Equal("⇄", Glyphs.Sync);
            Assert.Equal("…", Glyphs.Ellipsis);
        }
        finally
        {
            ConsoleSupport.Symbols = before;
        }
    }
}
