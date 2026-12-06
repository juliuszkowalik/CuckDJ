namespace CuckDJ
{
    public static class RecommendationEngine
    {
        public static List<Recommendation> Recommend(IList<TrackRecord> candidates, IList<SetEntry> set,
            double bpmLimit)
        {
            return set == null || set.Count == 0 ? [] : Recommend(candidates, set, set.Count, false, bpmLimit).Take(5).ToList();
        }

        internal static List<Recommendation> Recommend(IList<TrackRecord> candidates, IList<SetEntry> set,
            int position, bool replace, double bpmLimit, bool allowSameArtist = false, bool showAll = false)
        {
            return Recommend(candidates, set, position, replace, new BpmRange(-bpmLimit, bpmLimit), allowSameArtist, showAll);
        }

        internal static List<Recommendation> Recommend(IList<TrackRecord> candidates, IList<SetEntry> set,
            int position, bool replace, BpmRange range, bool allowSameArtist = false, bool showAll = false)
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
                var before = previous == null ? null : EvaluateTransition(previous, candidate, range, allowSameArtist);
                var after = next == null ? null : EvaluateTransition(candidate, next, range, allowSameArtist);
                var comparisons = new[] { before, after }.OfType<TransitionScore>().ToArray();
                var hasTransitionScore = comparisons.Any(match => match.TempoDeviation.HasValue || match.Key.HasValue);
                if (!showAll && (!hasTransitionScore || comparisons.Any(match => !match.Allowed))) continue;

                var tempo = AveragePoints(comparisons.Select(match => match.Tempo));
                var key = AveragePoints(comparisons.Select(match => match.Key));
                var genre = AveragePoints(comparisons.Select(match => match.Genre));
                var score = (int)Math.Round(((tempo ?? 0) + (key ?? 0) + (genre ?? 0)) * 100.0 / 72);
                var breakdown = $"{Points(tempo, 40)} · {Points(key, 24)} · {Points(genre, 8)}";
                var tempoDeviation = comparisons.Select(match => match.TempoDeviation)
                    .OfType<double>().DefaultIfEmpty(double.MaxValue).Average();
                var item = new Recommendation
                {
                    Track = candidate, Score = score, HasTransitionScore = hasTransitionScore, ScoreBreakdown = breakdown
                };
                ranked.Add((item, tempoDeviation));
            }

            return ranked.OrderByDescending(c => c.Item.HasTransitionScore)
                .ThenByDescending(c => c.Item.Score)
                .ThenBy(c => c.TempoDeviation)
                .ThenBy(c => c.Item.Track.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Item.Track.Id)
                .Select(c => c.Item).ToList();
        }

        private static TransitionScore EvaluateTransition(TrackRecord from, TrackRecord to, BpmRange range, bool allowSameArtist)
        {
            var fromKey = HarmonicRules.NormalizeCamelot(from.Camelot);
            var toKey = HarmonicRules.NormalizeCamelot(to.Camelot);
            int? key = fromKey == null || toKey == null ? null : HarmonicRules.Score(fromKey, toKey);
            double? change = double.IsFinite(from.Bpm) && from.Bpm > 0 && double.IsFinite(to.Bpm) && to.Bpm > 0
                ? EffectiveBpmChange(from.Bpm, to.Bpm) : null;
            double? deviation = change is double delta ? Math.Abs(delta - range.Midpoint) : null;
            int? tempo = deviation is double value ? (int)Math.Max(0, 40 - Math.Round(value * 4)) : null;
            int? genre = string.IsNullOrWhiteSpace(from.Genre) || string.IsNullOrWhiteSpace(to.Genre)
                ? null : GenreScore(from.Genre, to.Genre);
            var inRange = change is not double known || range.Includes(known);
            return new TransitionScore(deviation, tempo, key, genre,
                inRange && key != 0 && (allowSameArtist || !SameArtist(from.Artist, to.Artist)));
        }

        private sealed record TransitionScore(double? TempoDeviation, int? Tempo, int? Key, int? Genre, bool Allowed);

        private static int? AveragePoints(IEnumerable<int?> points)
        {
            var average = points.Average();
            return average.HasValue ? (int)Math.Round(average.Value) : null;
        }

        private static string Points(int? value, int maximum) => value.HasValue ? $"{value}/{maximum}" : "—";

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
                .Split(new[] { ',', '&', ';', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);
            var firstArtists = artists(first);
            return artists(second).Any(firstArtists.Contains);
        }

        private static int GenreScore(string first, string second)
        {
            if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return 0;
            if (String.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase)) return 8;
            return first.IndexOf(second, StringComparison.OrdinalIgnoreCase) >= 0 || second.IndexOf(first, StringComparison.OrdinalIgnoreCase) >= 0 ? 4 : 0;
        }
    }
}
