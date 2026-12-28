using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;

namespace Jellywatch.Api.Application.Interfaces;

public interface IMetadataResolutionService
{
    Task<MediaItem?> ResolveSeriesAsync(string jellyfinItemId, string name, int? year = null, int? tmdbId = null, string? imdbId = null, bool onlyTmdb = false);
    Task<MediaItem?> ResolveMovieAsync(string jellyfinItemId, string name, int? year = null, int? tmdbId = null, string? imdbId = null);
    Task PopulateSeasonsAndEpisodesAsync(int seriesId, bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task RefreshRatingsAsync(int mediaItemId);
    Task RefreshTranslationsAsync(int mediaItemId);
    Task RefreshImagesAsync(int mediaItemId);
    Task RefreshMediaItemAsync(int mediaItemId, int? forceTmdbId = null, bool refreshImages = true, CancellationToken cancellationToken = default);
    Task<IdentifyMediaItemResultDto> IdentifyMediaItemAsync(int mediaItemId, int tmdbId);
    Task<List<PosterOptionDto>> GetPosterOptionsAsync(int mediaItemId);
    Task SelectPosterAsync(int mediaItemId, string remoteUrl);
    Task<List<PosterOptionDto>> GetLogoOptionsAsync(int mediaItemId);
    Task SelectLogoAsync(int mediaItemId, string remoteUrl);
    Task<int> RefreshAllMetadataAsync();
    Task<int> RefreshAllImagesAsync();
}
