using Jellywatch.Api.Application.Services;
using Xunit;

namespace Jellywatch.Api.Tests;

public class RatingCoverageCalculatorTests
{
    [Fact]
    public void ExplicitSeasonRatingCompletesSeasonEvenWhenEpisodesAreUnrated()
    {
        var result = RatingCoverageCalculator.CalculateSeason(
            expectedEpisodeCount: 10,
            episodeIds: Enumerable.Range(1, 7),
            episodeRatings: new Dictionary<int, decimal>(),
            explicitSeasonRating: 8m);

        Assert.True(result.IsComplete);
        Assert.False(result.IsAutomatic);
        Assert.Equal(8m, result.Rating);
    }

    [Fact]
    public void EveryExpectedEpisodeRatingProducesAnAutomaticSeasonAverage()
    {
        var ratings = new Dictionary<int, decimal>
        {
            [1] = 8m,
            [2] = 6m,
            [3] = 10m,
        };

        var result = RatingCoverageCalculator.CalculateSeason(
            expectedEpisodeCount: 3,
            episodeIds: new[] { 1, 2, 3 },
            episodeRatings: ratings,
            explicitSeasonRating: null);

        Assert.True(result.IsComplete);
        Assert.True(result.IsAutomatic);
        Assert.Equal(8m, result.Rating);
        Assert.Equal(3, result.RatedEpisodeCount);
    }

    [Fact]
    public void AiredAndRatedEpisodesDoNotCompleteSeasonWhileExpectedEpisodesAreMissing()
    {
        var ratings = Enumerable.Range(1, 7).ToDictionary(id => id, _ => 8m);

        var result = RatingCoverageCalculator.CalculateSeason(
            expectedEpisodeCount: 10,
            episodeIds: Enumerable.Range(1, 7),
            episodeRatings: ratings,
            explicitSeasonRating: null);

        Assert.False(result.IsComplete);
        Assert.False(result.IsAutomatic);
        Assert.Null(result.Rating);
        Assert.True(result.HasAnyRating);
        Assert.Equal(10, result.ExpectedEpisodeCount);
    }

    [Fact]
    public void UnstartedSeasonIsExcludedFromPendingCoverage()
    {
        var result = RatingCoverageCalculator.CalculateSeason(
            expectedEpisodeCount: 10,
            episodeIds: Enumerable.Range(1, 10),
            episodeRatings: new Dictionary<int, decimal>(),
            explicitSeasonRating: null,
            hasAiredEpisode: false);

        Assert.False(result.IsEligible);
        Assert.False(result.HasAnyRating);
        Assert.Equal(
            RatingCoverageCalculator.Rated,
            RatingCoverageCalculator.GetSeriesStatus(
                new[]
                {
                    new SeasonRatingCalculation(8m, false, true, true, true, 0, 10),
                    result,
                },
                hasDirectSeriesRating: false));
    }

    [Fact]
    public void SeriesIsPendingUntilEverySeasonHasRatingCoverage()
    {
        var completeSeason = new SeasonRatingCalculation(8m, false, true, true, true, 0, 10);
        var incompleteSeason = new SeasonRatingCalculation(null, false, false, true, true, 9, 10);

        Assert.Equal(
            RatingCoverageCalculator.Pending,
            RatingCoverageCalculator.GetSeriesStatus(
                new[] { completeSeason, completeSeason, incompleteSeason },
                hasDirectSeriesRating: false));

        Assert.Equal(
            RatingCoverageCalculator.Rated,
            RatingCoverageCalculator.GetSeriesStatus(
                new[] { completeSeason, completeSeason, completeSeason },
                hasDirectSeriesRating: false));

        Assert.Equal(
            RatingCoverageCalculator.Unrated,
            RatingCoverageCalculator.GetSeriesStatus(
                new[] { new SeasonRatingCalculation(null, false, false, true, false, 0, 10) },
                hasDirectSeriesRating: false));
    }
}
