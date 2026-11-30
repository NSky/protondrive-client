using System.Text;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>
/// Runs a command and collects what it prints to stdout and stderr, in order. The console is shared by the whole
/// process, so the classes that use this are in <see cref="ConsoleCollection"/>, which runs them one at a time.
/// </summary>
internal static class ConsoleCapture
{
    public static async Task<(int ExitCode, string Output)> RunAsync(Func<Task<int>> command)
    {
        var text = new StringWriter(new StringBuilder());
        var buffer = TextWriter.Synchronized(text);
        var (output, error) = (Console.Out, Console.Error);
        Console.SetOut(buffer);
        Console.SetError(buffer);

        try
        {
            var exitCode = await command().ConfigureAwait(false);
            return (exitCode, text.ToString().TrimEnd());
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
        }
    }
}
