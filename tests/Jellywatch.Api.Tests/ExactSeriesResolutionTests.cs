using System.Reflection;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class ExactSeriesResolutionTests
{
    [Fact]
    public async Task A_series_chosen_by_its_tmdb_id_is_never_replaced_by_a_search_by_name()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var service = new MetadataResolutionService(db,
            DispatchProxy.Create<ITmdbApiClient, NoTmdb>(), null!,
            DispatchProxy.Create<ITvMazeApiClient, Unexpected>(), null!, null!,
            NullLogger<MetadataResolutionService>.Instance);

        Assert.Null(await service.ResolveSeriesAsync("manual_series_7", "Manual", tmdbId: 7, onlyTmdb: true));
        Assert.Empty(await db.MediaItems.ToListAsync());
    }

    public class NoTmdb : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "get_IsConfigured" ? false : throw new InvalidOperationException(method.Name);
    }

    public class Unexpected : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new InvalidOperationException($"Unexpected {method!.Name}");
    }
}
