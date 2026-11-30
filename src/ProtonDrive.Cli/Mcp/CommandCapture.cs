using System.Text;

namespace NSkyLabs.ProtonDrive.Cli.Mcp;

/// <summary>
/// Runs a CLI command for a tool call and collects what it prints, so the tools reuse the commands' checks and
/// messages unchanged.
/// </summary>
/// <remarks>
/// In <c>protondrive mcp</c>, stdout carries the protocol, and a stray line there would break it. The transport
/// writes to the raw stdout stream, while the commands write to <see cref="Console.Out"/> and
/// <see cref="Console.Error"/>; while a command runs, both point at a buffer instead. Outside a command they point
/// at stderr, which MCP clients keep as the server's log. Commands run one at a time, which the swap needs, and which
/// also keeps two tool calls from changing the same folder at once.
/// </remarks>
internal static class CommandCapture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Keeps anything printed outside a command (the SDK, a stray write) off stdout.</summary>
    public static void ProtectStdout() => Console.SetOut(Console.Error);

    public static async Task<(int ExitCode, string Output)> RunAsync(Func<Task<int>> command, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        var buffer = new StringWriter(new StringBuilder());
        var synchronized = TextWriter.Synchronized(buffer);
        var (output, error) = (Console.Out, Console.Error);
        Console.SetOut(synchronized);
        Console.SetError(synchronized);

        try
        {
            var exitCode = await command().ConfigureAwait(false);
            return (exitCode, buffer.ToString().TrimEnd());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            synchronized.WriteLine(Describe(ex));
            return (1, buffer.ToString().TrimEnd());
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            Gate.Release();
        }
    }

    /// <summary>A failure as the CLI would print it (see Program.cs), for errors the commands leave to their caller.</summary>
    internal static string Describe(Exception ex)
    {
        return ex switch
        {
            Proton.Sdk.Api.ProtonApiException api when api.Code == 10013 =>
                $"The Proton session has expired. Run '{AppInfo.CommandName} login' in a terminal, then restart this server.",
            Proton.Sdk.Api.ProtonApiException api => $"Proton API error {api.Code}: {api.Message?.TrimEnd('.')}.",
            NotLoggedInException => $"Not logged in. Run '{AppInfo.CommandName} login' in a terminal, then restart this server.",
            { InnerException: { } inner } when ex is HttpRequestException or InvalidOperationException => $"Error: {ex.Message} ({inner.Message})",
            _ => $"Error: {ex.Message}",
        };
    }
}
