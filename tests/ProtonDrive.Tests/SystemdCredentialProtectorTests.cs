using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Where systemd-creds is run from: only the trusted folders, or a program the user accepted.</summary>
public sealed class SystemdCredentialProtectorTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-creds-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_trusted_folder_comes_before_PATH()
    {
        var trusted = Folder("trusted", withProgram: true);
        var other = Folder("other", withProgram: true);

        var location = SystemdCredentialProtector.Find([trusted], accepted: null, PathOf(other, trusted));

        Assert.Equal(new ProgramLocation(Path.Join(trusted, "systemd-creds"), Trusted: true), location);
    }

    [Fact]
    public void Found_only_in_PATH_it_is_untrusted()
    {
        var other = Folder("other", withProgram: true);

        var location = SystemdCredentialProtector.Find([Folder("trusted", withProgram: false)], accepted: null, PathOf(Folder("empty", withProgram: false), other));

        Assert.Equal(new ProgramLocation(Path.Join(other, "systemd-creds"), Trusted: false), location);
    }

    [Fact]
    public void An_accepted_program_is_trusted_even_outside_PATH()
    {
        var accepted = Path.Join(Folder("mine", withProgram: true), "systemd-creds");

        var location = SystemdCredentialProtector.Find([Folder("trusted", withProgram: false)], accepted, pathVariable: string.Empty);

        Assert.Equal(new ProgramLocation(accepted, Trusted: true), location);
    }

    [Fact]
    public void Relative_PATH_entries_and_a_missing_accepted_program_are_ignored()
    {
        // A folder relative to the current one, with a systemd-creds in it: still never run from there.
        var relative = $"protondrive-relative-{Guid.NewGuid():N}";
        Directory.CreateDirectory(relative);
        try
        {
            File.WriteAllText(Path.Join(relative, "systemd-creds"), string.Empty);

            Assert.Null(SystemdCredentialProtector.Find([], accepted: Path.Join(_directory, "gone", "systemd-creds"), relative));
        }
        finally
        {
            Directory.Delete(relative, recursive: true);
        }
    }

    [Fact]
    public void Nowhere_to_be_found_it_is_not_the_default()
    {
        var protector = new SystemdCredentialProtector(_directory, [], pathVariable: string.Empty);

        Assert.Null(protector.Locate());
        Assert.False(protector.EncryptsByDefault);
        Assert.Null(protector.UntrustedProgram);
    }

    [UnixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void An_untrusted_program_is_never_run_until_accepted_and_then_remembered()
    {
        var other = Folder("other", withProgram: false);
        var program = FakeSystemdCreds(other);
        var runs = Path.Join(other, "runs");
        var config = Path.Join(_directory, "config");
        var protector = new SystemdCredentialProtector(config, [Folder("trusted", withProgram: false)], other);

        Assert.Equal(program, protector.UntrustedProgram);
        Assert.Equal(OperatingSystem.IsLinux(), protector.EncryptsByDefault);
        var error = Assert.Throws<SessionProtectionException>(() => protector.Protect("secret"u8.ToArray()));
        Assert.Equal(program, error.UntrustedProgram);
        Assert.False(File.Exists(runs));

        protector.AcceptProgram(program);

        Assert.Null(protector.UntrustedProgram);
        Assert.Equal(program, File.ReadAllText(protector.AcceptedProgramFile).Trim());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(protector.AcceptedProgramFile));
        Assert.Equal("secret"u8.ToArray(), protector.Unprotect(protector.Protect("secret"u8.ToArray())));
        Assert.True(File.Exists(runs));

        // A later process with another PATH, such as the background sync, uses the same program.
        var later = new SystemdCredentialProtector(config, [Folder("trusted", withProgram: false)], pathVariable: string.Empty);
        Assert.Equal(new ProgramLocation(program, Trusted: true), later.Locate());
    }

    /// <summary>A stand-in that records each run, reports systemd 257 and passes data through unchanged.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static string FakeSystemdCreds(string folder)
    {
        var path = Path.Join(folder, "systemd-creds");
        File.WriteAllText(path, "#!/bin/sh\necho run >> \"$(dirname \"$0\")/runs\"\nif [ \"$1\" = --version ]; then echo 'systemd 257 (257-test)'; else cat; fi\n", new UTF8Encoding(false));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string Folder(string name, bool withProgram)
    {
        var folder = Directory.CreateDirectory(Path.Join(_directory, name)).FullName;
        if (withProgram)
        {
            File.WriteAllText(Path.Join(folder, "systemd-creds"), string.Empty);
        }

        return folder;
    }

    private static string PathOf(params string[] folders) => string.Join(Path.PathSeparator, folders);
}
