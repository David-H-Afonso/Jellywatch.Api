using Jellywatch.Api.Common;
using Jellywatch.Api.Contracts;

namespace Jellywatch.Api.Application.Interfaces;

public interface IActivityHistoryService
{
    Task<PagedResult<ActivityTitleDto>> GetActivityTitlesAsync(
        int profileId,
        ActivityTitleQueryParameters query);
}
