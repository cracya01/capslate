using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Capslate.Core;
using Xunit;

namespace Capslate.Tests;

public class LineMergerTests
{
    private static LineMerger.Word W(string t, double x, double y = 0, double w = 10, double h = 20) => new(t, x, y, x + w, y + h);

    [Fact]
    public void ChineseCharactersAreJoinedWithoutSpaces()
    {
        // Windows OCR returns every Chinese character as its own word.
        var line = LineMerger.JoinWords(new[] { W("你", 0), W("好", 12), W("，", 24), W("世", 36), W("界", 48) });
        Assert.Equal("你好，世界", line.Text);
    }

    [Fact]
    public void LatinWordsGetSpacesButNotBeforePunctuation()
    {
        var line = LineMerger.JoinWords(new[] { W("Hello", 0), W(",", 50), W("world", 60), W("!", 110) });
        Assert.Equal("Hello, world!", line.Text);
    }

    [Fact]
    public void MixedChineseAndEnglish()
    {
        var line = LineMerger.JoinWords(new[] { W("使", 0), W("用", 12), W("Visual", 30), W("Studio", 90), W("编", 160), W("译", 172) });
        Assert.Equal("使用Visual Studio编译", line.Text);
    }

    [Fact]
    public void KoreanKeepsSpaces()
    {
        var line = LineMerger.JoinWords(new[] { W("안녕하세요", 0), W("세계", 80) });
        Assert.Equal("안녕하세요 세계", line.Text);
    }

    private static LineMerger.Line L(string t, double top, double right = 500, double left = 0, double h = 20) =>
        new(t, left, top, right, top + h);

    [Fact]
    public void WrappedParagraphIsMergedWithSpaces()
    {
        var text = LineMerger.Merge(new[]
        {
            L("The quick brown fox jumps over", 0),
            L("the lazy dog and keeps on", 24),
            L("running.", 48, right: 120),
        });
        Assert.Equal("The quick brown fox jumps over the lazy dog and keeps on running.", text);
    }

    [Fact]
    public void ChineseParagraphIsMergedWithoutSpaces()
    {
        var text = LineMerger.Merge(new[] { L("这是一段被截图拆成", 0), L("两行的中文。", 24, right: 300) });
        Assert.Equal("这是一段被截图拆成两行的中文。", text);
    }

    [Fact]
    public void SentenceEndShortLineAndGapStartNewLines()
    {
        var text = LineMerger.Merge(new[]
        {
            L("First sentence ends here.", 0),
            L("Short line", 24, right: 200),
            L("after a short line", 48),
            L("far below", 120),
        });
        Assert.Equal("First sentence ends here.\nShort line\nafter a short line\nfar below", text);
    }

    [Fact]
    public void HyphenatedWordIsRejoined()
    {
        var text = LineMerger.Merge(new[] { L("this is an extra-", 0), L("ordinary line", 24, right: 300) });
        Assert.Equal("this is an extraordinary line", text);
    }

    [Fact]
    public void PlainKeepsLines()
    {
        Assert.Equal("a\nb", LineMerger.Plain(new[] { L("a", 0), L("", 10), L("b", 24) }));
    }
}

public class LangTests
{
    [Theory]
    [InlineData("你好，世界", "中文(简体)")]
    [InlineData("這個問題我們來說說", "中文(繁体)")]
    [InlineData("Hello world", "英语")]
    [InlineData("こんにちは世界", "日语")]
    [InlineData("안녕하세요", "韩语")]
    [InlineData("Привет мир", "俄语")]
    [InlineData("12345", null)]
    public void Detect(string text, string? expected) => Assert.Equal(expected, Lang.Detect(text));

    [Fact]
    public void AutoTargetIsChineseEnglishFlip()
    {
        Assert.Equal("英语", Lang.AutoTargetFor("你好"));
        Assert.Equal("中文(简体)", Lang.AutoTargetFor("hello"));
        Assert.Equal("中文(简体)", Lang.AutoTargetFor("こんにちは"));
    }

    [Fact]
    public void Codes()
    {
        Assert.Equal("zh-CN", Lang.GoogleCode("中文(简体)"));
        Assert.Equal("auto", Lang.GoogleCode(Lang.AutoSource));
        Assert.Equal("ZH-HANS", Lang.DeeplTargetCode("中文(简体)"));
        Assert.Equal("EN-US", Lang.DeeplTargetCode("英语"));
        Assert.Null(Lang.DeeplSourceCode(Lang.AutoSource));
    }
}

public class TextCaseTests
{
    [Fact]
    public void CamelAndSnake()
    {
        Assert.Equal("helloWorldAgain", TextCase.Camel("Hello world, again!"));
        Assert.Equal("hello_world_again", TextCase.Snake("Hello world, again!"));
        Assert.Equal("", TextCase.Camel("  ,, "));
    }

    [Fact]
    public void IsEnglish()
    {
        Assert.True(TextCase.IsEnglish("Get user name"));
        Assert.False(TextCase.IsEnglish("获取 user"));
        Assert.False(TextCase.IsEnglish("123"));
    }
}

public class ModelTests
{
    [Fact]
    public void ShortcutDisplay()
    {
        Assert.Equal("Alt+W", new Shortcut(Shortcut.Alt, 'W').Display);
        Assert.Equal("Ctrl+Alt+Shift+F5", new Shortcut(Shortcut.Ctrl | Shortcut.Alt | Shortcut.Shift, 0x74).Display);
        Assert.Equal("Alt+Space", new Shortcut(Shortcut.Alt, 0x20).Display);
    }

    [Fact]
    public void DefaultShortcutsAreDistinct()
    {
        var d = HotActions.Defaults();
        Assert.Equal(4, d.Count);
        Assert.Equal(d.Count, new HashSet<Shortcut>(d.Values).Count);
    }

    [Fact]
    public void SettingsRoundTripThroughJson()
    {
        var map = HotActions.Defaults();
        var json = System.Text.Json.JsonSerializer.Serialize(map);
        Assert.Contains("Screenshot", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<Dictionary<HotAction, Shortcut>>(json)!;
        Assert.Equal(map[HotAction.Screenshot], back[HotAction.Screenshot]);

        var p = Provider.DeepSeek();
        var pj = System.Text.Json.JsonSerializer.Serialize(p);
        Assert.Contains("\"OpenAI\"", pj);
        Assert.DoesNotContain("KeyAccount", pj);
        var pb = System.Text.Json.JsonSerializer.Deserialize<Provider>(pj)!;
        Assert.Equal(p.Id, pb.Id);
        Assert.Equal(ProviderKind.OpenAI, pb.Kind);
    }
}

public class EngineParsingTests
{
    [Fact]
    public void SseLines()
    {
        Assert.Equal("你好", Engines.ParseSseLine("data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}", out var done));
        Assert.False(done);
        Assert.Null(Engines.ParseSseLine("data: [DONE]", out done));
        Assert.True(done);
        Assert.Null(Engines.ParseSseLine(": keep-alive", out done));
        Assert.Null(Engines.ParseSseLine("data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}", out done));
        Assert.Null(Engines.ParseSseLine("data: not json", out done));
    }

    [Fact]
    public void Google()
    {
        var json = "[[[\"你好，\",\"Hello, \",null,null,10],[\"世界\",\"world\",null,null,10]],null,\"en\"]";
        Assert.Equal("你好，世界", Engines.ParseGoogle(json));
        Assert.Throws<AppError>(() => Engines.ParseGoogle("{}"));
    }

    [Fact]
    public void DeepL()
    {
        Assert.Equal("你好", Engines.ParseDeepL("{\"translations\":[{\"detected_source_language\":\"EN\",\"text\":\"你好\"}]}"));
        Assert.Throws<AppError>(() => Engines.ParseDeepL("{\"message\":\"x\"}"));
    }

    [Fact]
    public void Prompt()
    {
        var p = Provider.DeepSeek();
        Assert.Contains("翻译成英语", Engines.BuildPrompt(p, Lang.AutoSource, "英语"));
        p.Prompt = "from {source_lang} to {target_lang}";
        Assert.Equal("from 日语 to 中文(简体)", Engines.BuildPrompt(p, "日语", "中文(简体)"));
    }

    [Fact]
    public void TrimBase()
    {
        Assert.Equal("https://api.deepseek.com", Engines.TrimBase(" https://api.deepseek.com// "));
    }
}

/// <summary>End-to-end request against a local fake server (no internet needed).</summary>
public class EngineHttpTests
{
    private static (HttpListener, string) StartServer(Func<HttpListenerContext, Task> handle)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            int port = Random.Shared.Next(20000, 60000);
            var l = new HttpListener();
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { l.Start(); }
            catch (HttpListenerException) { continue; }
            _ = Task.Run(async () =>
            {
                while (l.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await l.GetContextAsync(); } catch { return; }
                    await handle(ctx);
                }
            });
            return (l, $"http://127.0.0.1:{port}");
        }
        throw new InvalidOperationException("no free port");
    }

    [Fact]
    public async Task OpenAIStreamsDeltas()
    {
        string? body = null, auth = null, path = null;
        var (server, url) = StartServer(async ctx =>
        {
            path = ctx.Request.Url!.AbsolutePath;
            auth = ctx.Request.Headers["Authorization"];
            using (var r = new System.IO.StreamReader(ctx.Request.InputStream)) body = await r.ReadToEndAsync();
            ctx.Response.ContentType = "text/event-stream";
            var sse = "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
                      "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n" +
                      "data: {\"choices\":[{\"delta\":{\"content\":\"，世界\"}}]}\n\n" +
                      "data: [DONE]\n\n";
            var bytes = Encoding.UTF8.GetBytes(sse);
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        using var _ = server;
        var p = Provider.DeepSeek();
        p.BaseUrl = url + "/v1/";
        var pieces = new List<string>();
        await Engines.RunAsync(p, "sk-test", "Hello, world", Lang.AutoSource, "中文(简体)", pieces.Add, CancellationToken.None);
        Assert.Equal(new[] { "你好", "，世界" }, pieces);
        Assert.Equal("/v1/chat/completions", path);
        Assert.Equal("Bearer sk-test", auth);
        Assert.Contains("\"stream\":true", body);
        Assert.Contains("deepseek-chat", body);
    }

    [Fact]
    public async Task HttpErrorsAreReported()
    {
        var (server, url) = StartServer(async ctx =>
        {
            ctx.Response.StatusCode = 401;
            var bytes = Encoding.UTF8.GetBytes("{\"error\":\"bad key\"}");
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        using var _ = server;
        var p = Provider.DeepLApi();
        p.BaseUrl = url;
        var e = await Assert.ThrowsAsync<AppError>(() =>
            Engines.RunAsync(p, "k:fx", "hi", Lang.AutoSource, "中文(简体)", _ => { }, CancellationToken.None));
        Assert.StartsWith("HTTP 401：", e.Message);
        Assert.Contains("bad key", e.Message);
    }

    [Fact]
    public async Task GoogleFormEncodesPlus()
    {
        string? body = null, query = null;
        var (server, url) = StartServer(async ctx =>
        {
            query = ctx.Request.Url!.Query;
            using (var r = new System.IO.StreamReader(ctx.Request.InputStream)) body = await r.ReadToEndAsync();
            var bytes = Encoding.UTF8.GetBytes("[[[\"一加一\",\"1+1\",null,null,1]],null,\"en\"]");
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        using var _ = server;
        var p = Provider.GoogleFree();
        p.BaseUrl = url;
        string result = "";
        await Engines.RunAsync(p, "", "1+1 a&b", "英语", "中文(简体)", s => result += s, CancellationToken.None);
        Assert.Equal("一加一", result);
        Assert.Equal("q=1%2B1+a%26b", body);
        Assert.Contains("sl=en", query);
        Assert.Contains("tl=zh-CN", query);
    }

    [Fact]
    public async Task MissingKeyAndModelMessages()
    {
        var p = Provider.DeepSeek();
        var e = await Assert.ThrowsAsync<AppError>(() => Engines.RunAsync(p, "", "x", Lang.AutoSource, "英语", _ => { }, CancellationToken.None));
        Assert.Contains("API Key", e.Message);
        p.Model = "";
        e = await Assert.ThrowsAsync<AppError>(() => Engines.RunAsync(p, "k", "x", Lang.AutoSource, "英语", _ => { }, CancellationToken.None));
        Assert.Contains("模型", e.Message);
    }
}
