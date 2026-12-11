using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using Microsoft.ML;
using Microsoft.ML.Data;
using Windows.Storage;
using FluentBrowser.Shared;

namespace FluentBrowser;

internal sealed record SuggestionCandidate(
    string Display,
    Uri Target,
    double Score,
    bool IsHistory,
    string? Title = null,
    bool IsBookmark = false);

internal sealed class SuggestionRanker
{
    private const int MaxMlRerankCandidates = 32;
    public sealed record RankedSuggestion(
        string Display,
        Uri Target,
        double Score,
        bool IsHistory,
        bool IsOpenTab);

    private readonly MLContext _mlContext = new(seed: 0);
    private ITransformer? _model;
    private readonly object _lock = new();

    private static readonly string ModelPath =
        Paths.SuggestionsFile("SuggestionRanker.zip");

    public SuggestionRanker()
    {
        TryLoadModel();
        SuggestionModelTrainer.ModelTrained += OnModelTrained;
    }

    public IReadOnlyList<RankedSuggestion> Rank(
        IEnumerable<SuggestionCandidate> candidates,
        string query,
        IReadOnlyCollection<Uri> openTabUris)
    {
        var openSet = new HashSet<Uri>(openTabUris, new UriEqualityComparer());

        var list = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Display))
            .GroupBy(c => c.Display, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.Score).First())
            .ToList();

        // Providers perform broad candidate generation. Apply inexpensive
        // deterministic scoring first, then give ML a small eligible batch to
        // rerank. This keeps a large bookmark set from delaying address input.
        var heuristicTimer = Stopwatch.StartNew();
        var eligible = list
            .Select(candidate =>
            {
                bool isOpen = openSet.Contains(candidate.Target);
                return (Candidate: candidate,
                    Score: HeuristicScore(candidate, isOpen),
                    IsOpen: isOpen);
            })
            .OrderByDescending(item => item.Score)
            .Take(MaxMlRerankCandidates)
            .ToList();
        Debug.WriteLine($"[Autocomplete] heuristic ranking: {heuristicTimer.ElapsedMilliseconds} ms ({query})");

        List<(SuggestionCandidate Candidate, double Score, bool IsOpen)> scored;

        lock (_lock)
        {
            if (_model is not null)
            {
                var mlTimer = Stopwatch.StartNew();
                IDataView data = _mlContext.Data.LoadFromEnumerable(
                    eligible.Select(item => CreateFeatures(
                        item.Candidate, query, item.IsOpen)));
                SuggestionPrediction[] predictions = _mlContext.Data
                    .CreateEnumerable<SuggestionPrediction>(
                        _model.Transform(data), reuseRowObject: false)
                    .ToArray();

                scored = eligible.Select((item, index) =>
                    (item.Candidate, (double)predictions[index].Score, item.IsOpen))
                    .ToList();
                Debug.WriteLine($"[Autocomplete] ML inference ({eligible.Count}): {mlTimer.ElapsedMilliseconds} ms ({query})");
            }
            else
            {
                scored = eligible;
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .Take(8)
            .Select(x => new RankedSuggestion(
                x.Candidate.Display,
                x.Candidate.Target,
                x.Score,
                x.Candidate.IsHistory,
                x.IsOpen))
            .ToList();
    }

    private static SuggestionFeatures CreateFeatures(
        SuggestionCandidate c,
        string query,
        bool isOpenTab)
    {
        string q = query.Trim().ToLowerInvariant();
        string display = c.Display.ToLowerInvariant();
        string host = c.Target.Host.ToLowerInvariant();
        string title = (c.Title ?? string.Empty).ToLowerInvariant();

        return new SuggestionFeatures
        {
            // The persisted LightGBM ranking pipeline retains its training
            // group column. Batch inference still needs a valid group, even
            // though every candidate in this request belongs to one group.
            GroupId = 1,
            Label = 0,
            BaseScore = (float)c.Score,
            IsHistory = c.IsHistory ? 1f : 0f,
            IsOpenTab = isOpenTab ? 1f : 0f,
            DisplayLength = c.Display.Length,
            QueryLength = q.Length,
            ExactMatch = display == q ? 1f : 0f,
            PrefixMatch = display.StartsWith(q, StringComparison.Ordinal) ? 1f : 0f,
            HostPrefix =
                !string.IsNullOrEmpty(q) &&
                host.StartsWith(q, StringComparison.Ordinal)
                    ? 1f
                    : 0f,

            TitleContains =
                !string.IsNullOrEmpty(q) &&
                title.Contains(q, StringComparison.Ordinal)
                    ? 1f
                    : 0f,
        };
    }

    private static double HeuristicScore(
     SuggestionCandidate c,
     bool isOpenTab)
    {
        double score = c.Score;

        if (isOpenTab) score += 800;
        if (c.IsHistory) score += 120;
        if (c.Display.Length < 40) score += 40;

        return score;
    }

    private void TryLoadModel()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(ModelPath))
                {
                    _model = null;
                    return;
                }

                using FileStream stream =
                    File.OpenRead(ModelPath);

                _model = _mlContext.Model.Load(
                    stream,
                    out _);

            }
            catch
            {
                _model = null;
            }
        }
    }

    private void OnModelTrained(object? sender, EventArgs e) => TryLoadModel();

    public sealed class SuggestionFeatures
    {
        public uint GroupId { get; set; }
        public float Label { get; set; }
        public float BaseScore { get; set; }
        public float IsHistory { get; set; }
        public float IsOpenTab { get; set; }
        public float DisplayLength { get; set; }
        public float QueryLength { get; set; }
        public float ExactMatch { get; set; }
        public float PrefixMatch { get; set; }
        public float HostPrefix { get; set; }
        public float TitleContains { get; set; }
    }

    private sealed class SuggestionPrediction
    {
        [ColumnName("Score")]
        public float Score { get; set; }
    }

    private sealed class UriEqualityComparer : IEqualityComparer<Uri>
    {
        public bool Equals(Uri? x, Uri? y) =>
            x is not null && y is not null &&
            Uri.Compare(x, y,
                UriComponents.AbsoluteUri,
                UriFormat.Unescaped,
                StringComparison.OrdinalIgnoreCase) == 0;

        public int GetHashCode(Uri obj) =>
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.AbsoluteUri);
    }
}