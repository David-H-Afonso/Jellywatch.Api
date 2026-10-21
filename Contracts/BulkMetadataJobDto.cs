namespace Jellywatch.Api.Contracts;

public sealed record BulkMetadataJobDto(int Id, string Status, int Total, int Processed,
    int Succeeded, int Failed, string? LastError, List<BulkMetadataFailureDto> Failures);

public sealed record BulkMetadataFailureDto(
    int MediaItemId,
    int? SeriesId,
    int? MovieId,
    Jellywatch.Api.Domain.Enums.MediaType? MediaType,
    string MediaTitle,
    string Error);

public sealed record SetBulkMetadataRefreshIgnoredDto(bool Ignored);
