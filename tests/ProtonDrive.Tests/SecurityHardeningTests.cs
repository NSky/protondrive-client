using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Downloads never write through a planted link, traces hide tokens.</summary>
public sealed class SecurityHardeningTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-tests-").FullName;

    [Fact]
    public void A_partial_file_is_created_new()
    {
        var path = Path.Combine(_directory, "file.protondrive-part");
        File.WriteAllText(path, "left over from an interrupted download");

        using (var stream = PartialFile.Create(path))
        {
            stream.Write("new"u8);
        }

        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void A_planted_link_is_replaced_and_its_target_left_alone()
    {
        var target = Path.Combine(_directory, "victim");
        File.WriteAllText(target, "precious");
        var path = Path.Combine(_directory, "file.protondrive-part");
        File.CreateSymbolicLink(path, target);

        using (var stream = PartialFile.Create(path))
        {
            stream.Write("downloaded"u8);
        }

        Assert.Equal("precious", File.ReadAllText(target));
        Assert.Null(new FileInfo(path).LinkTarget);
        Assert.Equal("downloaded", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("Authorization", true)]
    [InlineData("x-pm-uid", true)]
    [InlineData("Cookie", true)]
    [InlineData("pm-storage-token", true)]
    [InlineData("x-pm-appversion", false)]
    [InlineData("Accept", false)]
    public void The_http_trace_hides_credentials_and_tokens(string header, bool secret)
    {
        Assert.Equal(secret, HttpTrace.IsSecret(header));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
