using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellywatch.Api.Tests;

public class UpcomingSeasonReleaseTests
{
    [Theory]
    [InlineData(8, true)]
    [InlineData(10, false)]
    public async Task Batch_UsesEpisodeOneAndOnlyLabelsCompleteSeasons(int expectedCount, bool complete)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var profile = new Profile { JellyfinUserId = "test", DisplayName = "Test" };
        var media = new MediaItem { Title = "The Diplomat", MediaType = MediaType.Series };
        var series = new Series { MediaItem = media };
        var season = new Season { Series = series, SeasonNumber = 4, EpisodeCount = expectedCount };
        var date = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd");
        for (var number = 1; number <= 8; number++)
            season.Episodes.Add(new Episode { EpisodeNumber = number, AirDate = date,
                AirTimeUtc = number == 1 ? date + "T23:00:00Z" : null });
        var otherSeason = new Season { Series = series, SeasonNumber = 5, EpisodeCount = 2 };
        otherSeason.Episodes.Add(new Episode { EpisodeNumber = 1, AirDate = date });
        db.AddRange(profile, season, otherSeason);
        await db.SaveChangesAsync();
        db.ProfileWatchStates.Add(new ProfileWatchState { ProfileId = profile.Id, MediaItemId = media.Id, State = WatchState.Seen });
        await db.SaveChangesAsync();

        var result = await new StatsService(db).GetUpcomingAsync(profile.Id, 30, null);
        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Count);
        var batch = Assert.Single(result.Data, item => item.SeasonNumber == 4);
        Assert.Equal(1, batch.EpisodeNumber);
        Assert.Equal(8, batch.BatchCount);
        Assert.Equal(complete, batch.IsFullSeasonRelease);
    }
}
