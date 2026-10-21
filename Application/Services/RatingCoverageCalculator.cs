using System.Globalization;

namespace Jellywatch.Api.Application.Services;

public sealed record SeasonRatingCalculation(
    decimal? Rating,
    bool IsAutomatic,
    bool IsComplete,
    bool IsEligible,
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
        decimal? explicitSeasonRating,
        bool hasAiredEpisode = true)
    {
        var episodes = episodeIds.Distinct().ToArray();
        var expectedCount = Math.Max(episodes.Length, Math.Max(expectedEpisodeCount ?? 0, 0));
        var ratedEpisodeIds = episodes.Where(episodeRatings.ContainsKey).ToArray();
        var hasAnyRating = explicitSeasonRating.HasValue || ratedEpisodeIds.Length > 0;
        var isEligible = hasAiredEpisode || hasAnyRating;
        var hasCompleteEpisodeRatings = expectedCount > 0
            && episodes.Length >= expectedCount
            && ratedEpisodeIds.Length >= expectedCount;

        if (explicitSeasonRating.HasValue)
        {
            return new SeasonRatingCalculation(
                Rating: explicitSeasonRating,
                IsAutomatic: false,
                IsComplete: true,
                IsEligible: true,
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
                IsEligible: true,
                HasAnyRating: true,
                RatedEpisodeCount: ratedEpisodeIds.Length,
                ExpectedEpisodeCount: expectedCount);
        }

        return new SeasonRatingCalculation(
            Rating: null,
            IsAutomatic: false,
            IsComplete: false,
            IsEligible: isEligible,
            HasAnyRating: hasAnyRating,
            RatedEpisodeCount: ratedEpisodeIds.Length,
            ExpectedEpisodeCount: expectedCount);
    }

    public static bool HasAiredEpisode(
        string? seasonAirDate,
        IEnumerable<string?> episodeAirDates,
        DateOnly? today = null)
    {
        var currentDate = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        return IsAired(seasonAirDate, currentDate)
            || episodeAirDates.Any(airDate => IsAired(airDate, currentDate));
    }

    public static string GetSeriesStatus(
        IEnumerable<SeasonRatingCalculation> seasonRatings,
        bool hasDirectSeriesRating)
    {
        var seasons = seasonRatings.Where(season => season.IsEligible).ToArray();
        if (seasons.Length == 0)
            return hasDirectSeriesRating ? Rated : Unrated;

        if (seasons.All(season => season.IsComplete))
            return Rated;

        return hasDirectSeriesRating || seasons.Any(season => season.HasAnyRating)
            ? Pending
            : Unrated;
    }

    private static bool IsAired(string? airDate, DateOnly today) =>
        !string.IsNullOrWhiteSpace(airDate)
        && DateOnly.TryParse(airDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
        && parsed <= today;
}
