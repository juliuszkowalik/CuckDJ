using System.Globalization;

namespace CuckDJ
{
    public static class RecommendationEngine
    {
        public static List<Recommendation> Recommend(IList<TrackRecord> candidates, IList<SetEntry> set, double bpmLimit, int targetMinutes)
        {
            if (set == null || set.Count == 0) return new List<Recommendation>();
            var previous = set[set.Count - 1].Track;
            if (previous == null || previous.Bpm <= 0 || String.IsNullOrWhiteSpace(previous.Camelot)) return new List<Recommendation>();

            var elapsed = set.Sum(e => e.Track == null ? 0 : e.Track.DurationSeconds);
            var energyTarget = EnergyTarget(Math.Min(1.0, elapsed / Math.Max(60.0, targetMinutes * 60.0)));
            var used = new HashSet<int>(set.Select(e => e.TrackId));
            var usedPaths = new HashSet<string>(set.Where(e => e.Track != null && !String.IsNullOrWhiteSpace(e.Track.FilePath))
                .Select(e => e.Track.FilePath), TrackRecord.FilePathComparer);
            var ranked = new List<CandidateScore>();

            foreach (var candidate in candidates)
            {
                if (candidate == null || used.Contains(candidate.Id) || usedPaths.Contains(candidate.FilePath) || candidate.Bpm <= 0) continue;
                if (String.IsNullOrWhiteSpace(candidate.Camelot)) continue;
                if (SameArtist(candidate.Artist, previous.Artist)) continue;
                var gap = EffectiveBpmGap(previous.Bpm, candidate.Bpm);
                if (gap > Math.Max(0, bpmLimit)) continue;
                if (!HarmonicRules.IsCompatible(previous.Camelot, candidate.Camelot)) continue;

                var bpmPoints = Math.Max(0, 40 - (int)Math.Round(gap * 4));
                var keyPoints = HarmonicRules.Score(previous.Camelot, candidate.Camelot);
                var genrePoints = GenreScore(previous.Genre, candidate.Genre);
                var energyPoints = Math.Max(0, 20 - (int)Math.Round(Math.Abs(candidate.Energy - energyTarget) * 3.0));
                var rawScore = bpmPoints + keyPoints + genrePoints + energyPoints;
                var score = (int)Math.Round(rawScore * 100.0 / 92.0);
                var keyRelation = previous.Camelot == candidate.Camelot ? "same key" :
                    previous.Camelot.Substring(previous.Camelot.Length - 1) == candidate.Camelot.Substring(candidate.Camelot.Length - 1) ? "adjacent Camelot key" : "relative major/minor";
                var tempoDescription = Math.Round(gap, 1).ToString("0.#", CultureInfo.InvariantCulture) + " BPM" +
                                       (Math.Abs(previous.Bpm - candidate.Bpm) > gap + 0.1 ? " (½/2×)" : "");
                var reason = "Tempo difference " + tempoDescription + " · " + keyRelation + " · energy " + candidate.Energy + "/10 (target " + energyTarget + ")";
                var breakdown = "Tempo " + bpmPoints + "/40  ·  Key " + keyPoints + "/24  ·  Genre " + genrePoints + "/8  ·  Energy " + energyPoints + "/20\n" +
                    "BPM difference limit ±" + bpmLimit.ToString("0.#", CultureInfo.InvariantCulture) + " with half-time and double-time matching. Compatible keys include the same key, adjacent Camelot keys, and relative major/minor keys.";
                ranked.Add(new CandidateScore
                {
                    BpmGap = gap,
                    Recommendation = new Recommendation { Track = candidate, Score = score, Reason = reason, ScoreBreakdown = breakdown }
                });
            }

            return ranked.OrderByDescending(c => c.Recommendation.Score)
                .ThenBy(c => c.BpmGap)
                .ThenBy(c => c.Recommendation.Track.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Recommendation.Track.Id)
                .Take(5).Select(c => c.Recommendation).ToList();
        }

        public static int EnergyTarget(double progress)
        {
            var p = Math.Max(0, Math.Min(1, progress));
            double target;
            if (p < 0.35) target = 3 + p / 0.35 * 4;
            else if (p < 0.72) target = 7 + (p - 0.35) / 0.37 * 2;
            else target = 9 - (p - 0.72) / 0.28 * 3;
            return (int)Math.Round(target);
        }

        public static double EffectiveBpmGap(double previousBpm, double candidateBpm)
        {
            return new[] { candidateBpm, candidateBpm / 2.0, candidateBpm * 2.0 }
                .Select(bpm => Math.Abs(previousBpm - bpm)).Min();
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

    public sealed class CandidateScore
    {
        public Recommendation Recommendation { get; set; }
        public double BpmGap { get; set; }
    }
}
