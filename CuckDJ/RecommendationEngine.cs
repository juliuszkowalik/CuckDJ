namespace CuckDJ
{
    public static class RecommendationEngine
    {
        private const int CamelotPoints = 24;
        private const int GenrePoints = 8;
        private const int RepeatArtistPenalty = 10;

        internal static List<Recommendation> Recommend(IList<TrackRecord> candidates, IList<SetEntry> set,
            int position, bool replace, TrackRecord anchor, bool growing, RecommendationWeights weights)
        {
            var previous = position > 0 ? set[position - 1].Track : null;
            var nextIndex = replace ? position + 1 : position;
            var next = nextIndex < set.Count ? set[nextIndex].Track : null;
            var used = new HashSet<int>(set.Select(e => e.TrackId));
            var usedPaths = new HashSet<string>(set.Where(e => e.Track != null && !String.IsNullOrWhiteSpace(e.Track.FilePath))
                .Select(e => e.Track.FilePath), TrackRecord.FilePathComparer);
            var ranked = new List<(Recommendation Item, double TempoDeviation)>();

            foreach (var candidate in candidates)
            {
                if (candidate == null || used.Contains(candidate.Id) || usedPaths.Contains(candidate.FilePath)) continue;
                var before = previous == null ? null : EvaluateTransition(previous, candidate);
                var after = next == null ? null : EvaluateTransition(candidate, next);
                var comparisons = new[] { before, after }.OfType<TransitionScore>().ToArray();
                var tempoDeviation = TempoDeviation(anchor, candidate, growing);
                var tempo = tempoDeviation is double deviation ? weights.Tempo / (1 + deviation / 10) : (double?)null;
                var key = AveragePoints(comparisons.Select(match => match.Key)) * (weights.Camelot / (double)CamelotPoints);
                var genre = AveragePoints(comparisons.Select(match => match.Genre)) * (weights.Genre / (double)GenrePoints);
                var hasTransitionScore = (weights.Tempo > 0 && tempo.HasValue) ||
                    (weights.Camelot > 0 && key.HasValue) || (weights.Genre > 0 && genre.HasValue);
                var artistPenalty = comparisons.Select(match => match.RepeatedArtist ? RepeatArtistPenalty : 0)
                    .DefaultIfEmpty(0).Average();
                var score = (int)Math.Round(Math.Max(0,
                    ((tempo ?? 0) + (key ?? 0) + (genre ?? 0)) * 100.0 / weights.Total - artistPenalty));
                var breakdown = $"{Points(tempo, weights.Tempo)} · {Points(key, weights.Camelot)} · {Points(genre, weights.Genre)}";
                if (artistPenalty > 0) breakdown += $" · Repeat artist −{artistPenalty:0}";
                var item = new Recommendation
                {
                    Track = candidate, Score = score, HasTransitionScore = hasTransitionScore, ScoreBreakdown = breakdown
                };
                ranked.Add((item, tempoDeviation ?? double.MaxValue));
            }

            return ranked.OrderByDescending(c => c.Item.HasTransitionScore)
                .ThenByDescending(c => c.Item.Score)
                .ThenBy(c => weights.Tempo > 0 ? c.TempoDeviation : 0)
                .ThenBy(c => c.Item.Track.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Item.Track.Id)
                .Select(c => c.Item).ToList();
        }

        private static TransitionScore EvaluateTransition(TrackRecord from, TrackRecord to)
        {
            var fromKey = HarmonicRules.NormalizeCamelot(from.Camelot);
            var toKey = HarmonicRules.NormalizeCamelot(to.Camelot);
            int? key = fromKey == null || toKey == null ? null : HarmonicRules.Score(fromKey, toKey);
            int? genre = string.IsNullOrWhiteSpace(from.Genre) || string.IsNullOrWhiteSpace(to.Genre)
                ? null : GenreScore(from.Genre, to.Genre);
            return new TransitionScore(key, genre, SameArtist(from.Artist, to.Artist));
        }

        private sealed record TransitionScore(int? Key, int? Genre, bool RepeatedArtist);

        private static double? TempoDeviation(TrackRecord anchor, TrackRecord candidate, bool growing)
        {
            if (anchor is not { Bpm: > 0 } || !double.IsFinite(anchor.Bpm) ||
                candidate.Bpm <= 0 || !double.IsFinite(candidate.Bpm)) return null;

            var change = candidate.Bpm - anchor.Bpm;
            var effectiveChange = EffectiveBpmChange(anchor.Bpm, candidate.Bpm);
            var distance = Math.Abs(effectiveChange) + (effectiveChange == change ? 0 : 0.25);
            var againstDirection = growing ? change < 0 : change > 0;
            return distance + (againstDirection ? Math.Min(distance * 0.5, 2) : 0);
        }

        private static int? AveragePoints(IEnumerable<int?> points)
        {
            var average = points.Average();
            return average.HasValue ? (int)Math.Round(average.Value) : null;
        }

        private static string Points(double? value, int maximum) =>
            maximum == 0 ? "Off" : value.HasValue ? $"{value:0.#}/{maximum}" : "—";

        private static double EffectiveBpmChange(double previousBpm, double candidateBpm)
        {
            var direct = candidateBpm - previousBpm;
            var half = candidateBpm / 2.0 - previousBpm;
            var twice = candidateBpm * 2.0 - previousBpm;
            var closest = Math.Abs(half) < Math.Abs(direct) ? half : direct;
            return Math.Abs(twice) < Math.Abs(closest) ? twice : closest;
        }

        private static bool SameArtist(string first, string second)
        {
            if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return false;
            Func<string, HashSet<string>> artists = value => new HashSet<string>(value.ToLowerInvariant()
                .Replace("feat.", ",")
                .Replace("ft.", ",")
                .Replace("featuring", ",")
                .Split(new[] { ',', '&', ';', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);
            var firstArtists = artists(first);
            return artists(second).Any(firstArtists.Contains);
        }

        private static int GenreScore(string first, string second)
        {
            if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return 0;
            if (String.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase)) return GenrePoints;
            return first.IndexOf(second, StringComparison.OrdinalIgnoreCase) >= 0 || second.IndexOf(first, StringComparison.OrdinalIgnoreCase) >= 0 ? GenrePoints / 2 : 0;
        }
    }
}
