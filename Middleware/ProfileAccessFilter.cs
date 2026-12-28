using Jellywatch.Api.Common;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Jellywatch.Api.Middleware;

/// <summary>
/// Rejects any request that names a profile the signed-in user cannot use. People reach their own profiles and the
/// joint ones shared with them; administrators reach all. It reads every argument called "…ProfileId", alone or in a body.
/// </summary>
public sealed class ProfileAccessFilter(JellywatchDbContext context) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext action, ActionExecutionDelegate next)
    {
        if (action.HttpContext.GetUserId() is { } userId)
        {
            var requested = action.ActionArguments.SelectMany(ProfileIds).Where(id => id > 0).Distinct().ToList();
            if (requested.Count > 0 && !await CanUseAsync(userId, requested))
            {
                action.Result = new ForbidResult();
                return;
            }
        }

        await next();
    }

    private async Task<bool> CanUseAsync(int userId, List<int> requested)
    {
        var allowed = await context.Profiles.CountAsync(profile => requested.Contains(profile.Id)
            && (profile.UserId == userId
                || context.PropagationRules.Any(rule => rule.IsActive
                    && rule.SourceProfileId == profile.Id
                    && rule.TargetProfile.UserId == userId)));
        return allowed == requested.Count
            || await context.Users.AnyAsync(user => user.Id == userId && user.IsAdmin);
    }

    private static IEnumerable<int> ProfileIds(KeyValuePair<string, object?> argument)
    {
        if (argument.Value is int id) return IsProfileId(argument.Key) ? [id] : [];
        if (argument.Value is null || argument.Value.GetType().Assembly != typeof(ProfileAccessFilter).Assembly) return [];
        return argument.Value.GetType().GetProperties()
            .Where(property => IsProfileId(property.Name) && property.GetIndexParameters().Length == 0)
            .Select(property => property.GetValue(argument.Value))
            .OfType<int>();
    }

    private static bool IsProfileId(string name) => name.EndsWith("ProfileId", StringComparison.OrdinalIgnoreCase);
}
