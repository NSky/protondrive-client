using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

public sealed class InfoCommandTests
{
    private static readonly Author Alice = new() { EmailAddress = "alice@example.com" };

    [Fact]
    public void A_file_shows_size_checksum_signatures_and_ids()
    {
        var file = File(
            claimedSize: 1_234_567,
            digests: new FileContentDigests { Sha1 = new byte[] { 0xab, 0xcd, 0x01 }, Sha1Verified = true });

        var lines = InfoCommand.Describe(RemotePath.Parse("/Documents/report.pdf"), file, contents: null).ToDictionary();

        Assert.Equal("/Documents/report.pdf", lines["Path"]);
        Assert.Equal("report.pdf", lines["Name"]);
        Assert.Equal("File (application/pdf)", lines["Type"]);
        Assert.Equal("1.2 MB (1,234,567 bytes)", lines["Size"]);
        Assert.Equal("abcd01 (checked by Proton Drive)", lines["SHA-1"]);
        Assert.Equal("thumbnail, preview", lines["Thumbnails"]);
        Assert.Equal("alice@example.com (verified)", lines["Name signed by"]);
        Assert.Equal("not shared", lines["Sharing"]);
        Assert.Equal("vol~link", lines["ID"]);
        Assert.Equal("vol~parent", lines["Parent ID"]);
        Assert.Equal("vol~link~rev", lines["Version ID"]);
        Assert.False(lines.ContainsKey("Trashed"));
        Assert.False(lines.ContainsKey("Shared with you"));
    }

    [Fact]
    public void Missing_claims_are_named_rather_than_left_blank()
    {
        var file = File(claimedSize: null, digests: default);

        var lines = InfoCommand.Describe(RemotePath.Parse("/a.bin"), file, contents: null).ToDictionary();

        Assert.StartsWith("unknown", lines["Size"]);
        Assert.Equal("not recorded", lines["SHA-1"]);
        Assert.False(lines.ContainsKey("Modified"));
    }

    [Fact]
    public void An_unverified_signature_is_flagged_with_the_claimed_author()
    {
        var forged = new UnverifiedAuthor(Alice, new SignatureVerificationException("Signature did not match."));

        Assert.Equal(
            "NOT VERIFIED: claims to be alice@example.com (Signature did not match)",
            InfoCommand.DescribeAuthor(forged));
        Assert.Equal("anonymous", InfoCommand.DescribeAuthor(Author.Anonymous));
    }

    [Fact]
    public void A_folder_shows_what_it_directly_contains()
    {
        var folder = new FolderNode
        {
            Uid = NodeUid.Parse("vol~folder"),
            ParentUid = null,
            Name = "Photos",
            CreationTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            NameAuthor = Alice,
            KeyAuthor = Alice,
            OwnedBy = new OwnedBy(EmailAddress: "alice@example.com"),
            IsShared = true,
            IsSharedByUrl = true,
            DirectRole = MemberRole.Inherited,
            Errors = [],
        };

        var lines = InfoCommand.Describe(RemotePath.Parse("/Photos"), folder, new InfoCommand.FolderContents(1, 2, 2048)).ToDictionary();

        Assert.Equal("Folder", lines["Type"]);
        Assert.Equal("1 folder, 2 files (2.0 KB (2,048 bytes), not counting subfolders)", lines["Contains"]);
        Assert.Equal("shared, also by public link", lines["Sharing"]);
        Assert.Equal("alice@example.com", lines["Owner"]);
        Assert.False(lines.ContainsKey("Parent ID"));
        Assert.False(lines.ContainsKey("Version ID"));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1024, "1.0 KB (1,024 bytes)")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB (5,368,709,120 bytes)")]
    public void Sizes_show_a_rounded_and_an_exact_value(long bytes, string expected)
    {
        Assert.Equal(expected, InfoCommand.FormatBytes(bytes));
    }

    private static FileNode File(long? claimedSize, FileContentDigests digests)
    {
        return new FileNode
        {
            Uid = NodeUid.Parse("vol~link"),
            ParentUid = NodeUid.Parse("vol~parent"),
            Name = "report.pdf",
            CreationTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            NameAuthor = Alice,
            KeyAuthor = Alice,
            OwnedBy = new OwnedBy(EmailAddress: "alice@example.com"),
            IsShared = false,
            IsSharedByUrl = false,
            DirectRole = MemberRole.Inherited,
            Errors = [],
            MediaType = "application/pdf",
            TotalStorageSize = 3_000_000,
            ActiveRevision = new Revision
            {
                Uid = RevisionUid.Parse("vol~link~rev"),
                State = RevisionState.Active,
                CreationTime = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
                StorageSize = 1_300_000,
                ClaimedSize = claimedSize,
                ClaimedDigests = digests,
                Thumbnails = [new ThumbnailHeader("t1", ThumbnailType.Thumbnail), new ThumbnailHeader("t2", ThumbnailType.Preview)],
                ClaimedAdditionalMetadata = null,
                ContentAuthor = Alice,
            },
        };
    }
}
