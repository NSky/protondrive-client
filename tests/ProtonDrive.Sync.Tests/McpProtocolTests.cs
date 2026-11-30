using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using NSkyLabs.ProtonDrive.Cli.Mcp;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

/// <summary>Talks JSON-RPC to the real server over pipes, as an MCP client would over stdio.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class McpProtocolTests
{
    [Fact]
    public async Task A_client_can_initialize_list_tools_and_gets_errors_as_tool_results()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var toServer = new Pipe();
        var toClient = new Pipe();

        var options = new McpServerOptions
        {
            ServerInfo = new() { Name = "protondrive", Version = "test" },
            ToolCollection = [.. McpServerCommand.CreateTools(null!, new McpOptions { ReadOnly = false }, new McpPaths("/Work", null))],
        };

        await using var transport = new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "protondrive");
        await using var server = McpServer.Create(transport, options);
        var running = server.RunAsync(timeout.Token);

        var input = toServer.Writer.AsStream();
        using var output = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);

        async Task Send(string json)
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), timeout.Token);
            await input.FlushAsync(timeout.Token);
        }

        async Task<JsonElement> Response(int id)
        {
            while (true)
            {
                var line = await output.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
                var message = JsonDocument.Parse(line).RootElement;
                if (message.TryGetProperty("id", out var messageId) && messageId.GetInt32() == id)
                {
                    return message;
                }
            }
        }

        await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        var initialized = await Response(1);
        Assert.Equal("protondrive", initialized.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

        await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = (await Response(2)).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Contains(tools, t => t.GetProperty("name").GetString() == "rename");
        var trash = tools.Single(t => t.GetProperty("name").GetString() == "trash");
        Assert.True(trash.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());

        // Renaming the root of the server's scope is refused before anything reaches Proton Drive.
        await Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"rename","arguments":{"path":"/","newName":"x"}}}""");
        var result = (await Response(3)).GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("/Work", result.GetProperty("content")[0].GetProperty("text").GetString());

        await toServer.Writer.CompleteAsync();
        await running;
    }
}
