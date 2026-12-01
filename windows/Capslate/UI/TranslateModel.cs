using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Capslate.Core;
using Capslate.Platform;

namespace Capslate.UI;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One translation service's card in the translate window.</summary>
public sealed class ResultItem : Observable
{
    private static readonly string[] Palette = { "#0A84FF", "#8E5CD9", "#1AA39A", "#E8890C", "#E0457B", "#2EA043", "#5856D6" };

    public string Id { get; }
    public string Name { get; }
    public string Initial => Name.Length > 0 ? Name[..1] : "?";
    public string Tint { get; }

    private string _text = "", _error = "", _target;
    private bool _busy;

    public ResultItem(string id, string name, string target)
    {
        Id = id;
        Name = name;
        _target = target;
        int h = 0;
        foreach (var c in name) h = (h * 31 + c) & 0xFFFF;
        Tint = Palette[h % Palette.Length];
    }

    public string Text { get => _text; set { Set(ref _text, value); Raise(nameof(HasText)); Raise(nameof(IsEnglish)); Raise(nameof(ShowSkeleton)); } }
    public string Error { get => _error; set { Set(ref _error, value); Raise(nameof(HasError)); Raise(nameof(Subtitle)); Raise(nameof(ShowSkeleton)); } }
    public bool Busy { get => _busy; set { Set(ref _busy, value); Raise(nameof(Subtitle)); } }

    public bool HasText => _text.Length > 0;
    public bool HasError => _error.Length > 0;
    public bool ShowSkeleton => _text.Length == 0 && _error.Length == 0;
    public bool IsEnglish => HasText && TextCase.IsEnglish(_text);
    public string Subtitle => _busy ? "翻译中…" : (_error.Length == 0 ? _target : "失败");
}

/// <summary>State of the translate window: source text, languages, per-service results. Port of TranslateModel.</summary>
public sealed class TranslateModel : Observable
{
    private readonly AppSettings _s = AppSettings.Shared;
    private CancellationTokenSource? _cts;
    private string _source = "", _status = "", _target = "";
    private bool _isError, _pinned, _busy;

    public ObservableCollection<ResultItem> Results { get; } = new();

    public TranslateModel()
    {
        _s.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.SourceLang) or nameof(AppSettings.TargetLang))
            {
                Raise(nameof(SourceLang));
                Raise(nameof(TargetLang));
                if (_source.Trim().Length > 0) Translate();
            }
        };
    }

    public string Source { get => _source; set { Set(ref _source, value); Raise(nameof(CharCount)); Raise(nameof(HasSource)); } }
    public string Status { get => _status; private set { Set(ref _status, value); Raise(nameof(HasStatus)); } }
    public bool IsError { get => _isError; private set => Set(ref _isError, value); }
    public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Target { get => _target; private set => Set(ref _target, value); }

    public bool HasSource => _source.Length > 0;
    public bool HasStatus => _status.Length > 0;
    public bool HasResults => Results.Count > 0;
    public string CharCount => _source.Length > 0 ? $"{_source.Length} 字" : "";

    public string[] SourceOptions { get; } = new[] { Lang.AutoSource }.Concat(Lang.All).ToArray();
    public string[] TargetOptions { get; } = new[] { Lang.AutoTarget }.Concat(Lang.All).ToArray();
    public string SourceLang { get => _s.SourceLang; set => _s.SourceLang = value; }
    public string TargetLang { get => _s.TargetLang; set => _s.TargetLang = value; }

    public void Reset()
    {
        _cts?.Cancel();
        Source = "";
        Results.Clear();
        Raise(nameof(HasResults));
        Target = "";
        Busy = false;
        SetStatus("");
    }

    public void SetStatus(string s, bool error = false)
    {
        Status = s;
        IsError = error;
    }

    public void SwapLangs()
    {
        var text = _source.Trim();
        var newSource = _s.TargetLang == Lang.AutoTarget ? Lang.AutoSource : _s.TargetLang;
        string newTarget = _s.SourceLang == Lang.AutoSource
            ? (text.Length == 0 ? Lang.AutoTarget : Lang.Detect(text) ?? Lang.AutoTarget)
            : _s.SourceLang;
        // Each change re-translates (see the constructor); the first run is cancelled by the second.
        _s.SourceLang = newSource;
        _s.TargetLang = newTarget;
    }

    public void Translate()
    {
        _cts?.Cancel();
        var text = _source.Trim();
        if (text.Length == 0) { SetStatus("没有要翻译的文字", true); return; }
        var providers = _s.Providers.Where(p => p.Enabled).Select(p => p.Clone()).ToList();
        if (providers.Count == 0) { SetStatus("没有启用的翻译源：设置 → 翻译源", true); return; }

        var src = _s.SourceLang;
        var tgt = _s.TargetLang == Lang.AutoTarget ? Lang.AutoTargetFor(text) : _s.TargetLang;
        Target = tgt;
        Results.Clear();
        var items = providers.Select(p => new ResultItem(p.Id, p.Name, tgt)).ToList();
        foreach (var i in items) Results.Add(i);
        Raise(nameof(HasResults));
        Busy = true;
        SetStatus("");

        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = RunAllAsync(providers, items, text, src, tgt, cts);
    }

    /// <summary>Fills the cards with fixed content (self-test snapshots; no network).</summary>
    public void ShowSample()
    {
        _cts?.Cancel();
        Target = "中文(简体)";
        Results.Clear();
        Results.Add(new ResultItem("a", "DeepSeek", Target) { Text = "敏捷的棕色狐狸跳过了那只懒狗。" });
        Results.Add(new ResultItem("b", "谷歌翻译", Target) { Busy = true });
        Results.Add(new ResultItem("c", "DeepL", "英语") { Text = "The quick brown fox" });
        Results.Add(new ResultItem("d", "OpenAI 兼容", Target) { Error = "HTTP 401：{\"error\":\"invalid api key\"}" });
        Raise(nameof(HasResults));
    }

    private async Task RunAllAsync(System.Collections.Generic.List<Provider> providers,
                                   System.Collections.Generic.List<ResultItem> items,
                                   string text, string src, string tgt, CancellationTokenSource cts)
    {
        var jobs = providers.Zip(items, (p, item) => RunOneAsync(p, KeyStore.Read(p.KeyAccount), item, text, src, tgt, cts.Token));
        await Task.WhenAll(jobs);
        if (cts.IsCancellationRequested) return;
        Busy = false;
        var done = items.Where(i => i.HasText).ToList();
        if (done.Count > 0)
            History.Shared.Add(new HistoryEntry
            {
                Date = DateTime.Now, Source = text, Target = tgt,
                Results = done.Select(i => new HistoryResult { Name = i.Name, Text = i.Text }).ToList(),
            });
    }

    private static async Task RunOneAsync(Provider p, string key, ResultItem item, string text, string src, string tgt, CancellationToken ct)
    {
        item.Busy = true;
        try
        {
            await Engines.RunAsync(p, key, text, src, tgt, piece =>
            {
                if (!ct.IsCancellationRequested) item.Text += piece;
            }, ct);
            if (!ct.IsCancellationRequested && !item.HasText) item.Error = "没有返回译文";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) item.Error = e.Message;
        }
        item.Busy = false;
    }
}
