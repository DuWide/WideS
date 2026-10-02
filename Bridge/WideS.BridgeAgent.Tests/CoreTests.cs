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

public class DesignerAndOpsTests
{
    [Fact]
    public void DesignerConnection()
    {
        Assert.Equal("/F \"C:\\b \"\"x\"\"\" /N \"Адм\" /P \"p w\"",
            DesignerArgs.Connection(new BaseConnectionRequest { File = "C:\\b \"x\"", User = "Адм", Password = "p w" }));
        Assert.Equal("/S \"srv:1541\\buh\"", DesignerArgs.Connection(new BaseConnectionRequest { Server = "srv:1541", Ref = "buh" }));
    }

    [Theory]
    [InlineData("ТЕСТ", true)]
    [InlineData("Расш1_Лиц", true)]
    [InlineData("a b", false)]
    [InlineData("x\" /Out", false)]
    [InlineData("", false)]
    public void ExtensionNames(string name, bool ok) => Assert.Equal(ok, DesignerArgs.IsValidExtensionName(name));

    [Fact]
    public void LockDetection()
    {
        Assert.True(DesignerArgs.LooksLocked("Ошибка установки монопольного режима"));
        Assert.True(DesignerArgs.LooksLocked("Информационная база заблокирована другим пользователем"));
        Assert.False(DesignerArgs.LooksLocked("Ошибка синтаксиса в модуле"));
    }

    [Fact]
    public void HashDiffZip()
    {
        var root = Path.Combine(Path.GetTempPath(), "wides-t-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "A", "Ext"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, "A", "Ext", "Module.bsl"), "1");
        File.WriteAllText(Path.Combine(root, "Configuration.xml"), "c");
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "x");
        var before = ExtensionOps.HashTree(root);
        Assert.Equal(2, before.Count);
        File.WriteAllText(Path.Combine(root, "A", "Ext", "Module.bsl"), "2");
        File.WriteAllText(Path.Combine(root, "B.xml"), "b");
        File.Delete(Path.Combine(root, "Configuration.xml"));
        var d = ExtensionOps.Diff(before, ExtensionOps.HashTree(root));
        Assert.Equal(["A/Ext/Module.bsl"], d.Changed);
        Assert.Equal(["B.xml"], d.Added);
        Assert.Equal(["Configuration.xml"], d.Deleted);
        var zip = ExtensionOps.ZipFiles(root, d.Changed.Concat(d.Added));
        using var z = new System.IO.Compression.ZipArchive(new MemoryStream(zip));
        Assert.Equal(2, z.Entries.Count);
        Directory.Delete(root, true);
    }

    [Fact]
    public void DeferredQueueOnePendingPerClient()
    {
        var path = Path.Combine(Path.GetTempPath(), "wides-q-" + Guid.NewGuid().ToString("N") + ".json");
        var q = new DeferredQueue(path);
        var id = Guid.NewGuid();
        q.Enqueue(id, "Тест", "ТЕСТ", "push", "занято");
        q.Enqueue(id, "Тест", "ТЕСТ", "apply", "занято снова");
        var items = q.Load();
        Assert.Single(items);
        Assert.Equal("push", items[0].Kind);
        Assert.Equal("занято снова", items[0].LastError);
        File.Delete(path);
    }
}

public class ConfigDumpTests
{
    [Fact]
    public void CacheFolder_IsSafeAndStable()
    {
        var f = WideS.BridgeAgent.Core.ConfigDump.CacheFolder("C:\\c", "Клиент: Тест", "УправлениеТорговлей", "11.5.20.1");
        Xunit.Assert.EndsWith(System.IO.Path.Combine("Клиент__Тест", "УправлениеТорговлей_11.5.20.1"), f);
        Xunit.Assert.EndsWith("_без_версии", WideS.BridgeAgent.Core.ConfigDump.CacheFolder("C:\\c", "a", "b", ""));
    }
}
