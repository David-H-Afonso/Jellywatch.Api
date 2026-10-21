using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Common;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Jellywatch.Api.Application.Services;

public class ActivityHistoryService : IActivityHistoryService
{
    private readonly JellywatchDbContext _context;

    public ActivityHistoryService(JellywatchDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<ActivityTitleDto>> GetActivityTitlesAsync(
        int profileId,
        ActivityTitleQueryParameters query)
    {
        var events = await _context.WatchEvents
            .AsNoTracking()
            .Where(e => e.ProfileId == profileId
                && e.EventType == WatchEventType.Finished
                && (e.MediaItem.MediaType == MediaType.Series || e.MediaItem.MediaType == MediaType.Movie))
            .Select(e => new
            {
                e.Id,
                e.MediaItemId,
                SeriesId = e.Episode != null
                    ? (int?)e.Episode.Season.SeriesId
                    : e.MediaItem.Series != null ? e.MediaItem.Series.Id : null,
                MovieId = e.MovieId
                    ?? (e.MediaItem.Movie != null ? (int?)e.MediaItem.Movie.Id : null),
                MediaTitle = e.MediaItem.Title,
                MediaType = e.MediaItem.MediaType,
                Timestamp = e.Timestamp,
                EpisodeId = e.EpisodeId,
                EpisodeName = e.Episode != null ? e.Episode.Name : null,
                EpisodeNumber = e.Episode != null ? (int?)e.Episode.EpisodeNumber : null,
                SeasonNumber = e.Episode != null ? (int?)e.Episode.Season.SeasonNumber : null,
                PosterPath = e.MediaItem.PosterPath,
            })
            .ToListAsync();

        var latestByMedia = events
            .GroupBy(e => e.MediaItemId)
            .Select(group => group
                .OrderByDescending(e => e.Timestamp)
                .ThenByDescending(e => e.Id)
                .First())
            .ToList();

        if (!string.IsNullOrWhiteSpace(query.MediaType))
        {
            if (query.MediaType.Equals("movie", StringComparison.OrdinalIgnoreCase))
                latestByMedia = latestByMedia
                    .Where(item => item.MediaType == MediaType.Movie)
                    .ToList();
            else if (query.MediaType.Equals("series", StringComparison.OrdinalIgnoreCase))
                latestByMedia = latestByMedia
                    .Where(item => item.MediaType == MediaType.Series)
                    .ToList();
        }

        if (query.MediaItemId.HasValue)
            latestByMedia = latestByMedia
                .Where(item => item.MediaItemId == query.MediaItemId.Value)
                .ToList();

        if (query.DateFrom.HasValue)
            latestByMedia = latestByMedia
                .Where(item => item.Timestamp >= query.DateFrom.Value)
                .ToList();
        if (query.DateTo.HasValue)
        {
            var endExclusive = query.DateTo.Value.AddDays(1);
            latestByMedia = latestByMedia
                .Where(item => item.Timestamp < endExclusive)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            latestByMedia = latestByMedia
                .Where(item => item.MediaTitle.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (item.EpisodeName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToList();
        }

        var seriesItems = latestByMedia
            .Where(item => item.MediaType == MediaType.Series && item.SeriesId.HasValue)
            .ToList();
        var seriesIds = seriesItems.Select(item => item.SeriesId!.Value).Distinct().ToList();
        var mediaItemIds = latestByMedia.Select(item => item.MediaItemId).Distinct().ToList();

        var seasons = seriesIds.Count == 0
            ? new List<Season>()
            : await _context.Seasons
                .AsNoTracking()
                .Include(season => season.Episodes)
                .Where(season => seriesIds.Contains(season.SeriesId))
                .OrderBy(season => season.SeasonNumber)
                .ToListAsync();

        var ratingRows = mediaItemIds.Count == 0
            ? new List<ProfileWatchState>()
            : await _context.ProfileWatchStates
                .AsNoTracking()
                .Where(state => state.ProfileId == profileId
                    && mediaItemIds.Contains(state.MediaItemId)
                    && state.UserRating.HasValue)
                .ToListAsync();

        var episodeRatingsById = ratingRows
            .Where(state => state.EpisodeId.HasValue)
            .GroupBy(state => state.EpisodeId!.Value)
            .ToDictionary(group => group.Key, group => group.First().UserRating!.Value);
        var seasonRatingsById = ratingRows
            .Where(state => state.SeasonId.HasValue)
            .GroupBy(state => state.SeasonId!.Value)
            .ToDictionary(group => group.Key, group => group.First().UserRating);
        var seriesRatingsByMediaItemId = ratingRows
            .Where(state => state.EpisodeId is null && state.SeasonId is null && state.MovieId is null)
            .GroupBy(state => state.MediaItemId)
            .ToDictionary(group => group.Key, group => group.First().UserRating);
        var movieRatingsById = ratingRows
            .Where(state => state.MovieId.HasValue)
            .GroupBy(state => state.MovieId!.Value)
            .ToDictionary(group => group.Key, group => group.First().UserRating);
        var movieRatingsByMediaItemId = ratingRows
            .Where(state => state.EpisodeId is null && state.SeasonId is null)
            .GroupBy(state => state.MediaItemId)
            .ToDictionary(group => group.Key, group => group.First().UserRating);
        var seasonsBySeriesId = seasons
            .GroupBy(season => season.SeriesId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var summaries = latestByMedia.Select(item =>
        {
            decimal? userRating = null;
            var ratingStatus = RatingCoverageCalculator.Unrated;
            var ratedSeasonCount = 0;
            var totalSeasonCount = 0;

            if (item.MediaType == MediaType.Series && item.SeriesId.HasValue)
            {
                seriesRatingsByMediaItemId.TryGetValue(item.MediaItemId, out userRating);
                var seriesSeasons = (seasonsBySeriesId.GetValueOrDefault(item.SeriesId.Value) ?? new List<Season>())
                    .Where(season => season.Episodes.Count > 0
                        || season.EpisodeCount.GetValueOrDefault() > 0
                        || seasonRatingsById.ContainsKey(season.Id))
                    .ToList();
                var seasonCalculations = seriesSeasons
                    .Select(season => RatingCoverageCalculator.CalculateSeason(
                        season.EpisodeCount,
                        season.Episodes.Select(episode => episode.Id),
                        episodeRatingsById,
                        seasonRatingsById.GetValueOrDefault(season.Id),
                        RatingCoverageCalculator.HasAiredEpisode(
                            season.AirDate,
                            season.Episodes.Select(episode => episode.AirDate))))
                    .ToList();
                var eligibleSeasonCalculations = seasonCalculations
                    .Where(season => season.IsEligible)
                    .ToList();
                ratedSeasonCount = eligibleSeasonCalculations.Count(season => season.IsComplete);
                totalSeasonCount = eligibleSeasonCalculations.Count;
                ratingStatus = RatingCoverageCalculator.GetSeriesStatus(
                    seasonCalculations,
                    userRating.HasValue);
            }
            else if (item.MediaType == MediaType.Movie)
            {
                if (item.MovieId.HasValue)
                    movieRatingsById.TryGetValue(item.MovieId.Value, out userRating);
                if (!userRating.HasValue)
                    movieRatingsByMediaItemId.TryGetValue(item.MediaItemId, out userRating);
                ratingStatus = userRating.HasValue
                    ? RatingCoverageCalculator.Rated
                    : RatingCoverageCalculator.Unrated;
            }

            return new ActivityTitleDto
            {
                MediaItemId = item.MediaItemId,
                SeriesId = item.SeriesId,
                MovieId = item.MovieId,
                MediaTitle = item.MediaTitle,
                MediaType = item.MediaType,
                LastWatchedAt = item.Timestamp,
                LastEpisodeId = item.EpisodeId,
                LastEpisodeName = item.EpisodeName,
                LastEpisodeNumber = item.EpisodeNumber,
                LastSeasonNumber = item.SeasonNumber,
                PosterPath = item.PosterPath,
                UserRating = userRating,
                RatingStatus = ratingStatus,
                RatedSeasonCount = ratedSeasonCount,
                TotalSeasonCount = totalSeasonCount,
            };
        }).ToList();

        if (!string.IsNullOrWhiteSpace(query.RatingStatus))
        {
            var ratingStatus = query.RatingStatus.Trim().ToLowerInvariant();
            if (ratingStatus is RatingCoverageCalculator.Rated
                or RatingCoverageCalculator.Pending
                or RatingCoverageCalculator.Unrated)
            {
                summaries = summaries
                    .Where(item => item.RatingStatus == ratingStatus)
                    .ToList();
            }
        }

        var totalCount = summaries.Count;
        var ordered = query.SortBy?.ToLowerInvariant() switch
        {
            "oldest" => summaries.OrderBy(item => item.LastWatchedAt).ThenBy(item => item.MediaTitle),
            "title" => query.SortDescending
                ? summaries.OrderByDescending(item => item.MediaTitle).ThenByDescending(item => item.LastWatchedAt)
                : summaries.OrderBy(item => item.MediaTitle).ThenByDescending(item => item.LastWatchedAt),
            _ => summaries.OrderByDescending(item => item.LastWatchedAt).ThenBy(item => item.MediaTitle),
        };
        var data = ordered
            .Skip(query.Skip)
            .Take(query.Take)
            .ToList();

        return new PagedResult<ActivityTitleDto>
        {
            Data = data,
            TotalCount = totalCount,
            Page = query.Page,
            PageSize = query.PageSize,
        };
    }
}
