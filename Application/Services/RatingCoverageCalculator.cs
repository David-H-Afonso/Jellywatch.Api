namespace Jellywatch.Api.Application.Services;

public sealed record SeasonRatingCalculation(
    decimal? Rating,
    bool IsAutomatic,
    bool IsComplete,
    bool HasAnyRating,
    int RatedEpisodeCount,
    int ExpectedEpisodeCount);

public static class RatingCoverageCalculator
{
    public const string Rated = "rated";
    public const string Pending = "pending";
    public const string Unrated = "unrated";

    public static SeasonRatingCalculation CalculateSeason(
        int? expectedEpisodeCount,
        IEnumerable<int> episodeIds,
        IReadOnlyDictionary<int, decimal> episodeRatings,
        decimal? explicitSeasonRating)
    {
        var episodes = episodeIds.Distinct().ToArray();
        var expectedCount = Math.Max(episodes.Length, Math.Max(expectedEpisodeCount ?? 0, 0));
        var ratedEpisodeIds = episodes.Where(episodeRatings.ContainsKey).ToArray();
        var hasCompleteEpisodeRatings = expectedCount > 0
            && episodes.Length >= expectedCount
            && ratedEpisodeIds.Length >= expectedCount;

        var hasAnyRating = explicitSeasonRating.HasValue || ratedEpisodeIds.Length > 0;
        if (explicitSeasonRating.HasValue)
        {
            return new SeasonRatingCalculation(
                Rating: explicitSeasonRating,
                IsAutomatic: false,
                IsComplete: true,
                HasAnyRating: hasAnyRating,
                RatedEpisodeCount: ratedEpisodeIds.Length,
                ExpectedEpisodeCount: expectedCount);
        }

        if (hasCompleteEpisodeRatings)
        {
            var average = ratedEpisodeIds
                .Select(id => episodeRatings[id])
                .Average();

            return new SeasonRatingCalculation(
                Rating: average,
                IsAutomatic: true,
                IsComplete: true,
                HasAnyRating: true,
                RatedEpisodeCount: ratedEpisodeIds.Length,
                ExpectedEpisodeCount: expectedCount);
        }

        return new SeasonRatingCalculation(
            Rating: null,
            IsAutomatic: false,
            IsComplete: false,
            HasAnyRating: hasAnyRating,
            RatedEpisodeCount: ratedEpisodeIds.Length,
            ExpectedEpisodeCount: expectedCount);
    }

    public static string GetSeriesStatus(
        IEnumerable<SeasonRatingCalculation> seasonRatings,
        bool hasDirectSeriesRating)
    {
        var seasons = seasonRatings.ToArray();
        if (seasons.Length == 0)
            return hasDirectSeriesRating ? Rated : Unrated;

        if (seasons.All(season => season.IsComplete))
            return Rated;

        return hasDirectSeriesRating || seasons.Any(season => season.HasAnyRating)
            ? Pending
            : Unrated;
    }
}
