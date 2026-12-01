namespace NSkyLabs.ProtonDrive.Cli.Mcp;

internal sealed class McpUsageException(string message) : Exception(message);

/// <summary>
/// Options of <c>protondrive mcp</c>. Each one only takes power away: by default the server can read and change
/// everything in My files, but cannot touch the local disk at all.
/// </summary>
internal sealed record McpOptions
{
    /// <summary>Largest file <c>read_text_file</c> returns by default.</summary>
    public const long DefaultMaxReadBytes = 1024 * 1024;

    /// <summary>No tool that changes anything on Proton Drive is offered.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The folder in My files the tools see as "/"; null for all of My files.</summary>
    public string? Root { get; init; }

    /// <summary>The only local folder <c>upload</c> and <c>download</c> may use; null turns both tools off.</summary>
    public string? LocalDirectory { get; init; }

    /// <summary>When false, <c>read_text_file</c> is not offered and file contents never reach the client.</summary>
    public bool AllowContent { get; init; } = true;

    public long MaxReadBytes { get; init; } = DefaultMaxReadBytes;

    public static McpOptions Parse(IReadOnlyList<string> args)
    {
        var options = new McpOptions();

        for (var i = 0; i < args.Count; i++)
        {
            string Value()
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new McpUsageException($"{args[i]} needs a value.");
                }

                return args[++i];
            }

            options = args[i] switch
            {
                "--read-only" => options with { ReadOnly = true },
                "--no-content" => options with { AllowContent = false },
                "--root" => options with { Root = Value() },
                "--local-dir" => options with { LocalDirectory = Value() },
                "--max-read" => options with { MaxReadBytes = ParseSize(Value()) },
                "--no-progress" or "-q" or "--quiet" => options,
                var other => throw new McpUsageException($"Unknown option '{other}'."),
            };
        }

        return options;
    }

    /// <summary>A size such as <c>65536</c>, <c>512K</c> or <c>4M</c> (powers of 1024).</summary>
    internal static long ParseSize(string text)
    {
        var multiplier = 1L;
        var number = text.Trim();
        if (number.Length > 0 && char.ToUpperInvariant(number[^1]) is 'K' or 'M' or 'G')
        {
            multiplier = char.ToUpperInvariant(number[^1]) switch { 'K' => 1024L, 'M' => 1024L * 1024, _ => 1024L * 1024 * 1024 };
            number = number[..^1];
        }

        if (!long.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            || value <= 0
            || value > long.MaxValue / multiplier)
        {
            throw new McpUsageException($"'{text}' is not a size (for example 65536, 512K or 4M).");
        }

        return value * multiplier;
    }
}
