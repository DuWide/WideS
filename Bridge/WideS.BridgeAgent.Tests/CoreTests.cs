using System.Net;
using System.Net.Http;
using WideS.BridgeAgent.Core;
using Xunit;

namespace WideS.BridgeAgent.Tests;

public class BridgeLinkTests
{
    private static readonly string Key = SessionKey.Generate().Value;

    [Fact]
    public void RoundTrip()
    {
        var link = BridgeLink.Create("https://foo-bar-baz.trycloudflare.com/", Key);
        Assert.Equal($"wides-bridge://foo-bar-baz.trycloudflare.com#{Key}", link.ToString());
        Assert.True(BridgeLink.TryParse(link.ToString(), out var parsed));
        Assert.Equal(link, parsed);
        Assert.Equal("https://foo-bar-baz.trycloudflare.com", parsed!.BaseUrl);
    }

    [Fact]
    public void FindsLinkInsideClipboardNoise()
    {
        Assert.True(BridgeLink.TryParse($"  мусор\r\nwides-bridge://A-b.trycloudflare.com#{Key}\r\n", out var link));
        Assert.Equal("a-b.trycloudflare.com", link!.Host);
        Assert.Equal(Key, link.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://x.trycloudflare.com")]
    [InlineData("wides-bridge://x.trycloudflare.com")]
    [InlineData("wides-bridge://x.trycloudflare.com#")]
    [InlineData("wides-bridge://x.trycloudflare.com#short")]
    [InlineData("wides-bridge://bad host#0123456789012345678901234567890123")]
    [InlineData("wides-bridge://#0123456789012345678901234567890123")]
    public void RejectsInvalid(string? text) => Assert.False(BridgeLink.TryParse(text, out _));
}

public class SessionKeyTests
{
    [Fact]
    public void GeneratedKeysAreUniqueAndWellFormed()
    {
        var a = SessionKey.Generate();
        var b = SessionKey.Generate();
        Assert.NotEqual(a.Value, b.Value);
        Assert.True(SessionKey.IsWellFormed(a.Value));
        Assert.True(a.Value.Length >= 43);
    }

    [Fact]
    public void Matches()
    {
        var k = SessionKey.Generate();
        Assert.True(k.Matches(k.Value));
        Assert.False(k.Matches(null));
        Assert.False(k.Matches(""));
        Assert.False(k.Matches(k.Value + "x"));
        Assert.False(k.Matches(SessionKey.Generate().Value));
    }
}

public class CloudflaredOutputTests
{
    [Fact]
    public void ParsesQuickTunnelBanner()
    {
        var line = "2026-10-02T07:00:00Z INF |  https://shaped-river-alpha-beta.trycloudflare.com                                 |";
        Assert.True(CloudflaredOutput.TryGetTunnelHost(line, out var host));
        Assert.Equal("shaped-river-alpha-beta.trycloudflare.com", host);
    }

    [Theory]
    [InlineData("INF Requesting new quick Tunnel on trycloudflare.com...")]
    [InlineData("ERR failed to request quick Tunnel: Post \"https://api.trycloudflare.com/tunnel\"")]
    [InlineData(null)]
    public void IgnoresOtherLines(string? line) => Assert.False(CloudflaredOutput.TryGetTunnelHost(line, out _));
}

public class ConnectionStringTests
{
    [Fact]
    public void FileBase() =>
        Assert.Equal("File=\"C:\\Base \"\"1\"\"\";Usr=\"Админ\";Pwd=\"p;w\";",
            OneCConnectionString.Build(new BaseConnectionRequest { File = "C:\\Base \"1\"", User = "Админ", Password = "p;w" }));

    [Fact]
    public void ServerBase() =>
        Assert.Equal("Srvr=\"srv:1541\";Ref=\"buh\";",
            OneCConnectionString.Build(new BaseConnectionRequest { Server = "srv:1541", Ref = "buh" }));

    [Fact]
    public void Missing() => Assert.Throws<ArgumentException>(() => OneCConnectionString.Build(new BaseConnectionRequest()));
}

public class MiniHttpServerTests
{
    [Fact]
    public async Task RequiresKey()
    {
        var key = SessionKey.Generate();
        await using var server = new MiniHttpServer(key, (req, _) =>
            Task.FromResult(BridgeResponse.Json(200, "{\"path\":\"" + req.Path + "\",\"len\":" + req.Body.Length + "}")));
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/status")).StatusCode);

        var bad = new HttpRequestMessage(HttpMethod.Get, "/status");
        bad.Headers.Add(SessionKey.HeaderName, SessionKey.Generate().Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(bad)).StatusCode);

        var ok = new HttpRequestMessage(HttpMethod.Post, "/extensions/list?x=1") { Content = new StringContent("{\"file\":\"тест\"}") };
        ok.Headers.Add(SessionKey.HeaderName, key.Value);
        var resp = await http.SendAsync(ok);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("{\"path\":\"/extensions/list\",\"len\":19}", await resp.Content.ReadAsStringAsync());
    }
}
