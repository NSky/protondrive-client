using System.Runtime.CompilerServices;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// A test that runs only on Linux and macOS, which have named pipes, sockets and devices in the file system. It is
/// skipped on Windows and other systems.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = "Needs Linux or macOS";
        SkipType = typeof(UnixFactAttribute);
        SkipUnless = nameof(IsUnix);
    }

    public static bool IsUnix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
}
