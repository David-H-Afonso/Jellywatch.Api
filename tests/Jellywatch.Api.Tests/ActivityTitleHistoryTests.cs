using Jellywatch.Api.Controllers;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Common;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellywatch.Api.Tests;

public class ActivityTitleHistoryTests
{
    [Fact]
    public async Task TitleHistoryGroupsSeriesAndMoviesByTheirLatestFinishedEvent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(
            new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();

        var user = new User { Username = "viewer", JellyfinUserId = "jf-viewer" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var profile = new Profile { UserId = user.Id, DisplayName = "Main", JellyfinUserId = "jf-viewer" };
        db.Profiles.Add(profile);
        var seriesMedia = new MediaItem { Title = "Series A", MediaType = MediaType.Series };
        var movieMedia = new MediaItem { Title = "Movie B", MediaType = MediaType.Movie };
        db.MediaItems.AddRange(seriesMedia, movieMedia);
        await db.SaveChangesAsync();

        var series = new Series { MediaItemId = seriesMedia.Id, TotalSeasons = 2, TotalEpisodes = 4 };
        var movie = new Movie { MediaItemId = movieMedia.Id };
        db.AddRange(series, movie);
        await db.SaveChangesAsync();

        var seasonOne = new Season { SeriesId = series.Id, SeasonNumber = 1, EpisodeCount = 2 };
        var seasonTwo = new Season { SeriesId = series.Id, SeasonNumber = 2, EpisodeCount = 2 };
        db.Seasons.AddRange(seasonOne, seasonTwo);
        await db.SaveChangesAsync();

        var episodeOne = new Episode { SeasonId = seasonOne.Id, EpisodeNumber = 1, Name = "First" };
        var episodeTwo = new Episode { SeasonId = seasonTwo.Id, EpisodeNumber = 1, Name = "Earlier" };
        var episodeThree = new Episode { SeasonId = seasonTwo.Id, EpisodeNumber = 2, Name = "Last" };
        var movieEvent = new WatchEvent
        {
            ProfileId = profile.Id,
            MediaItemId = movieMedia.Id,
            MovieId = movie.Id,
            EventType = WatchEventType.Finished,
            Source = SyncSource.Manual,
            Timestamp = new DateTime(2025, 1, 2, 20, 0, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2025, 1, 2, 20, 0, 0, DateTimeKind.Utc),
        };
        db.Episodes.AddRange(episodeOne, episodeTwo, episodeThree);
        await db.SaveChangesAsync();

        db.WatchEvents.AddRange(
            new WatchEvent
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                EpisodeId = episodeOne.Id,
                EventType = WatchEventType.Finished,
                Source = SyncSource.Manual,
                Timestamp = new DateTime(2025, 1, 1, 20, 0, 0, DateTimeKind.Utc),
                CreatedAt = new DateTime(2025, 1, 1, 20, 0, 0, DateTimeKind.Utc),
            },
            new WatchEvent
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                EpisodeId = episodeThree.Id,
                EventType = WatchEventType.Finished,
                Source = SyncSource.Manual,
                Timestamp = new DateTime(2025, 1, 3, 20, 0, 0, DateTimeKind.Utc),
                CreatedAt = new DateTime(2025, 1, 3, 20, 0, 0, DateTimeKind.Utc),
            },
            movieEvent);
        db.ProfileWatchStates.AddRange(
            new ProfileWatchState
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                SeasonId = seasonOne.Id,
                State = WatchState.Unseen,
                UserRating = 8m,
            },
            new ProfileWatchState
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                EpisodeId = episodeOne.Id,
                State = WatchState.Unseen,
                UserRating = 6m,
            },
            new ProfileWatchState
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                EpisodeId = episodeTwo.Id,
                State = WatchState.Unseen,
                UserRating = 10m,
            },
            new ProfileWatchState
            {
                ProfileId = profile.Id,
                MediaItemId = seriesMedia.Id,
                EpisodeId = episodeThree.Id,
                State = WatchState.Unseen,
                UserRating = 6m,
            });
        await db.SaveChangesAsync();

        var controller = new ProfileController(db, null!, null!, new ActivityHistoryService(db));
        var action = await controller.GetActivityTitles(profile.Id, new ActivityTitleQueryParameters());
        var response = Assert.IsType<OkObjectResult>(action.Result);
        var page = Assert.IsType<PagedResult<ActivityTitleDto>>(response.Value);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(seriesMedia.Id, page.Data.First().MediaItemId);
        Assert.Equal(episodeThree.Id, page.Data.First().LastEpisodeId);
        Assert.Equal("Last", page.Data.First().LastEpisodeName);
        Assert.Equal(RatingCoverageCalculator.Rated, page.Data.First().RatingStatus);
        Assert.Equal(movieMedia.Id, page.Data.Last().MediaItemId);
        Assert.Equal(RatingCoverageCalculator.Unrated, page.Data.Last().RatingStatus);
    }
}
