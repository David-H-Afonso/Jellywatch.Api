namespace Jellywatch.Api.Common;

public class QueryParameters
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Search { get; set; }
    public string? SortBy { get; set; }
    public bool SortDescending { get; set; }

    public int Skip => (Page - 1) * PageSize;
    public int Take => PageSize;
}

public class MediaQueryParameters : QueryParameters
{
    public string? State { get; set; }
    public int? ProfileId { get; set; }
    public string? Genre { get; set; }
    public string? Actor { get; set; }
    public string? Director { get; set; }
}

public class ActivityQueryParameters : QueryParameters
{
    public string? MediaType { get; set; } // "movie" or "series"
    public int? MediaItemId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
}

public class ActivityTitleQueryParameters : ActivityQueryParameters
{
    public string? RatingStatus { get; set; } // "rated", "pending", or "unrated"
}

public class PagedResult<T>
{
    public IEnumerable<T> Data { get; set; } = new List<T>();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => (int)Math.Ceiling((double)TotalCount / PageSize);
}
