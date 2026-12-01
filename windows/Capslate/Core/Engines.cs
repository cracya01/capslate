using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Capslate.Core;

/// <summary>
/// The three translation services. Continuations are not forced off the caller's context, so
/// <c>onDelta</c> runs on the UI thread when called from it.
/// </summary>
public static class Engines
{
    // Uses the system proxy settings, like a browser would.
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task RunAsync(Provider p, string key, string text, string source, string target,
                                      Action<string> onDelta, CancellationToken ct)
    {
        switch (p.Kind)
        {
            case ProviderKind.OpenAI:
                await OpenAIAsync(p, key, text, source, target, onDelta, ct);
                break;
            case ProviderKind.Google:
                onDelta(await GoogleAsync(p, text, source, target, ct));
                break;
            case ProviderKind.DeepL:
                onDelta(await DeepLAsync(p, key, text, source, target, ct));
                break;
        }
    }

    public static string TrimBase(string s)
    {
        var b = (s ?? "").Trim();
        while (b.EndsWith('/')) b = b[..^1];
        return b;
    }

    private static AppError HttpError(int code, string body) =>
        new($"HTTP {code}：{(body.Length > 500 ? body[..500] : body)}");

    /// <summary>Runs one request with a timeout that covers sending and receiving the response headers.</summary>
    private static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AppError($"请求超时（{(int)timeout.TotalSeconds} 秒没有响应）：{req.RequestUri?.Host}");
        }
        catch (HttpRequestException e)
        {
            throw new AppError($"连不上 {req.RequestUri?.Host}：{e.Message}");
        }
    }

    // MARK: OpenAI-compatible chat completions with SSE streaming (DeepSeek, OpenAI, Ollama /v1, …)

    public static string BuildPrompt(Provider p, string source, string target) =>
        (string.IsNullOrWhiteSpace(p.Prompt) ? Provider.DefaultPrompt : p.Prompt)
            .Replace("{target_lang}", target)
            .Replace("{source_lang}", source);

    private static async Task OpenAIAsync(Provider p, string key, string text, string source, string target,
                                          Action<string> onDelta, CancellationToken ct)
    {
        var baseUrl = TrimBase(p.BaseUrl);
        if (!Uri.TryCreate(baseUrl + "/chat/completions", UriKind.Absolute, out var url))
            throw new AppError("接口地址不对：" + p.BaseUrl);
        bool isLocal = baseUrl.Contains("127.0.0.1") || baseUrl.Contains("localhost");
        if (string.IsNullOrEmpty(key) && !isLocal) throw new AppError("还没填 API Key：设置 → 翻译源");
        if (string.IsNullOrWhiteSpace(p.Model)) throw new AppError("还没填模型名：设置 → 翻译源");

        var body = new Dictionary<string, object>
        {
            ["model"] = p.Model.Trim(),
            ["stream"] = true,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = BuildPrompt(p, source, target) },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = text },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(key)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);

        using var resp = await SendAsync(req, TimeSpan.FromSeconds(60), ct);
        if (resp.StatusCode != HttpStatusCode.OK)
            throw HttpError((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var piece = ParseSseLine(line, out bool done);
            if (done) break;
            if (!string.IsNullOrEmpty(piece)) onDelta(piece);
        }
    }

    /// <summary>One line of an OpenAI-style event stream → the text it adds (or null). Sets done on [DONE].</summary>
    public static string? ParseSseLine(string line, out bool done)
    {
        done = false;
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;
        var payload = line[5..].Trim();
        if (payload == "[DONE]") { done = true; return null; }
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("delta", out var delta)
                && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                return content.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    // MARK: Free Google Translate web endpoint (client=gtx), no key.

    private static async Task<string> GoogleAsync(Provider p, string text, string source, string target, CancellationToken ct)
    {
        var baseUrl = TrimBase(string.IsNullOrWhiteSpace(p.BaseUrl) ? Provider.GoogleFree().BaseUrl : p.BaseUrl);
        var sl = source == Lang.AutoSource ? "auto" : Lang.GoogleCode(source);
        var query = $"/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(Lang.GoogleCode(target))}&dt=t";
        if (!Uri.TryCreate(baseUrl + query, UriKind.Absolute, out var url)) throw new AppError("接口地址不对：" + p.BaseUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", text) }),
        };
        using var resp = await SendAsync(req, TimeSpan.FromSeconds(20), ct);
        var data = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode != HttpStatusCode.OK) throw HttpError((int)resp.StatusCode, data);
        return ParseGoogle(data);
    }

    public static string ParseGoogle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array)
                throw new AppError("谷歌返回的格式无法解析");
            var sb = new StringBuilder();
            foreach (var part in root[0].EnumerateArray())
                if (part.ValueKind == JsonValueKind.Array && part.GetArrayLength() > 0 && part[0].ValueKind == JsonValueKind.String)
                    sb.Append(part[0].GetString());
            return sb.ToString();
        }
        catch (JsonException) { throw new AppError("谷歌返回的格式无法解析"); }
    }

    // MARK: DeepL API (Free keys end with ":fx").

    private static async Task<string> DeepLAsync(Provider p, string key, string text, string source, string target, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key)) throw new AppError("还没填 DeepL API Key：设置 → 翻译源");
        var fallback = key.EndsWith(":fx", StringComparison.Ordinal) ? "https://api-free.deepl.com" : "https://api.deepl.com";
        var baseUrl = TrimBase(string.IsNullOrWhiteSpace(p.BaseUrl) ? fallback : p.BaseUrl);
        if (!Uri.TryCreate(baseUrl + "/v2/translate", UriKind.Absolute, out var url)) throw new AppError("接口地址不对：" + p.BaseUrl);

        var body = new Dictionary<string, object> { ["text"] = new[] { text }, ["target_lang"] = Lang.DeeplTargetCode(target) };
        if (source != Lang.AutoSource && Lang.DeeplSourceCode(source) is { } s) body["source_lang"] = s;
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key);
        using var resp = await SendAsync(req, TimeSpan.FromSeconds(20), ct);
        var data = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode != HttpStatusCode.OK) throw HttpError((int)resp.StatusCode, data);
        return ParseDeepL(data);
    }

    public static string ParseDeepL(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("translations", out var tr) && tr.ValueKind == JsonValueKind.Array
                && tr.GetArrayLength() > 0 && tr[0].TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                return t.GetString() ?? "";
        }
        catch (JsonException) { }
        throw new AppError("DeepL 返回的格式无法解析");
    }
}
