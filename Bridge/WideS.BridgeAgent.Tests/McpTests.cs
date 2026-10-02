using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;
using WideS.BridgeAgent.Core.Mcp;
using Xunit;

namespace WideS.BridgeAgent.Tests;

public class McpTests
{
    private static McpToolRegistry Registry() => new McpToolRegistry()
        .Register(new DelegateMcpTool("bridge_status", "статус", DelegateMcpTool.NoArgs(),
            (_, _) => Task.FromResult(McpToolResult.Json(new JsonObject { ["connected"] = false }))))
        .Register(new DelegateMcpTool("boom", "падает", DelegateMcpTool.NoArgs(),
            (_, _) => throw new InvalidOperationException("сломалось")));

    private static async Task<(HttpStatusCode, JsonNode?)> Post(HttpClient http, string json, string? origin = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (origin is not null) req.Headers.Add("Origin", origin);
        var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        return (resp.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    [Fact]
    public async Task InitializeListCallOverHttp()
    {
        var endpoint = new McpEndpoint(Registry(), "wides-1c-bridge", "1.8.0-dev");
        await using var server = new MiniHttpServer(null, endpoint.HandleAsync, 0, alsoIPv6Loopback: true);
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{server.Port}") };

        var (s1, init) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}");
        Assert.Equal(HttpStatusCode.OK, s1);
        Assert.Equal("2025-03-26", init!["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("wides-1c-bridge", init["result"]!["serverInfo"]!["name"]!.GetValue<string>());

        var (s2, none) = await Post(http, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        Assert.Equal(HttpStatusCode.Accepted, s2);
        Assert.Null(none);

        var (_, list) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        var names = list!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(["boom", "bridge_status"], names);

        var (_, call) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"bridge_status\",\"arguments\":{}}}");
        Assert.False(call!["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("\"connected\": false", call["result"]!["content"]![0]!["text"]!.GetValue<string>());

        var (_, err) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"boom\"}}");
        Assert.True(err!["result"]!["isError"]!.GetValue<bool>());

        var (_, unknown) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"nope\"}}");
        Assert.Equal(-32602, unknown!["error"]!["code"]!.GetValue<int>());

        var (s6, _) = await Post(http, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"ping\"}", origin: "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, s6);
    }
}
