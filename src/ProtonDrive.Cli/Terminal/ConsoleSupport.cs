using System.Runtime.InteropServices;
using System.Text;

namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>
/// What the console can show: escape codes (colors, the live status line and progress, which move the cursor) and
/// characters beyond ASCII (arrows, the spinner). Linux and macOS terminals do both. A Windows console does escape
/// codes only once a program turns them on, and writes in its legacy code page (437, 1252, ...) unless told to use
/// UTF-8, which turns ⇄ and names in other scripts into "?".
/// </summary>
/// <remarks>
/// <see cref="Initialize"/> runs first in <c>Program.cs</c>, before anything wraps or writes to the console (setting
/// the encoding replaces <see cref="Console.Out"/>), and restores the console's mode and code page at exit, since
/// they belong to the console window, not to this process.
/// </remarks>
internal static class ConsoleSupport
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableProcessedOutput = 0x0001;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    /// <summary>stdout is a terminal that interprets escape codes.</summary>
    public static bool OutputEscapes { get; private set; } = !Console.IsOutputRedirected;

    /// <summary>stderr is a terminal that interprets escape codes.</summary>
    public static bool ErrorEscapes { get; private set; } = !Console.IsErrorRedirected;

    /// <summary>Colors are wanted: not with <c>NO_COLOR</c> set (https://no-color.org) or <c>TERM=dumb</c>.</summary>
    public static bool ColorsAllowed { get; } =
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))
        && Environment.GetEnvironmentVariable("TERM") != "dumb";

    /// <summary>
    /// The console shows faint text (SGR 2). A classic Windows console ignores it, so dim text there uses gray.
    /// </summary>
    public static bool Faint { get; private set; } = !OperatingSystem.IsWindows();

    /// <summary>
    /// The console shows symbols such as ⇄, ↓, … and the braille spinner. False in a classic Windows console (cmd
    /// or PowerShell in their own window), whose fonts lack most of them; Windows Terminal and VS Code have them.
    /// </summary>
    public static bool Symbols { get; internal set; } = !OperatingSystem.IsWindows();

    /// <summary>On Windows, turns on escape codes and UTF-8 output; the result puts both back.</summary>
    public static IDisposable Initialize()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new Restore(null, []);
        }

        var modes = new List<(IntPtr Handle, uint Mode)>();
        OutputEscapes = !Console.IsOutputRedirected && TryEnableEscapes(StdOutputHandle, modes);
        ErrorEscapes = !Console.IsErrorRedirected && TryEnableEscapes(StdErrorHandle, modes);

        // Only for a console: output redirected to a file or another program keeps the encoding it expects.
        Encoding? previous = null;
        if (!Console.IsOutputRedirected)
        {
            try
            {
                previous = Console.OutputEncoding;
                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
            {
                previous = null;
            }
        }

        Symbols = previous is not null && InModernTerminal();
        Faint = InModernTerminal();
        return new Restore(previous, modes);
    }

    /// <summary>Windows Terminal and the VS Code terminal set these; their fonts have the symbols.</summary>
    private static bool InModernTerminal() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION"))
        || Environment.GetEnvironmentVariable("TERM_PROGRAM") == "vscode";

    private static bool TryEnableEscapes(int stdHandle, List<(IntPtr Handle, uint Mode)> modes)
    {
        var handle = GetStdHandle(stdHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1) || !GetConsoleMode(handle, out var mode))
        {
            return false;
        }

        if ((mode & EnableVirtualTerminalProcessing) != 0)
        {
            return true;
        }

        if (!SetConsoleMode(handle, mode | EnableProcessedOutput | EnableVirtualTerminalProcessing))
        {
            // Windows before 10 (1511): no escape codes; colors and the live displays stay off.
            return false;
        }

        modes.Add((handle, mode));
        return true;
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    private sealed class Restore(Encoding? encoding, List<(IntPtr Handle, uint Mode)> modes) : IDisposable
    {
        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            foreach (var (handle, mode) in modes)
            {
                SetConsoleMode(handle, mode);
            }

            if (encoding is not null)
            {
                try
                {
                    Console.Out.Flush();
                    Console.Error.Flush();
                    Console.OutputEncoding = encoding;
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                {
                    // The window keeps UTF-8; nothing else changes.
                }
            }
        }
    }
}
