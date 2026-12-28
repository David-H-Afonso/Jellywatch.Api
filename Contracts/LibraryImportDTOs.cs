namespace Jellywatch.Api.Contracts;

/// <summary>The key is never sent back.</summary>
public sealed record LibrarySourceDto(string Kind, string BaseUrl, DateTime ConnectedAt);

public sealed record ConnectLibrarySourceDto(string? BaseUrl, string? ApiKey);

public sealed record LibraryImportItemDto(
    int TmdbId,
    string Type,
    string? Title,
    int? Year,
    string? PosterUrl,
    IReadOnlyList<string> Sources,
    bool Added,
    int? SeriesId,
    int? MovieId);

public sealed record LibraryImportSourceStatusDto(string Kind, int Count, string? Error);

public sealed record LibraryImportDto(
    IReadOnlyList<LibraryImportSourceStatusDto> Sources,
    IReadOnlyList<LibraryImportItemDto> Items,
    int Blocked);
