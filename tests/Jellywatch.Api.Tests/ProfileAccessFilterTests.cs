using System.Reflection;
using Jellywatch.Api.Common;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Controllers;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Infrastructure.Persistence;
using Jellywatch.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class ProfileAccessFilterTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private JellywatchDbContext _db = null!;
    private int _admin, _member, _adminProfile, _memberProfile, _joint, _formerJoint;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _admin = await AddUserAsync("admin", true);
        _member = await AddUserAsync("member", false);
        _adminProfile = await AddProfileAsync("admin", _admin);
        _memberProfile = await AddProfileAsync("member", _member);
        _joint = await AddProfileAsync("joint", _admin);
        _formerJoint = await AddProfileAsync("former", _admin);
        _db.PropagationRules.AddRange(
            new PropagationRule { SourceProfileId = _joint, TargetProfileId = _memberProfile, IsActive = true },
            new PropagationRule { SourceProfileId = _formerJoint, TargetProfileId = _memberProfile, IsActive = false });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Members_ReachTheirOwnAndJointProfilesOnly()
    {
        Assert.True(await PassesAsync(_member, "profileId", _memberProfile));
        Assert.True(await PassesAsync(_member, "profileId", _joint));
        Assert.False(await PassesAsync(_member, "profileId", _formerJoint));
        Assert.False(await PassesAsync(_member, "profileId", _adminProfile));
        Assert.False(await PassesAsync(_member, "targetProfileId", _adminProfile));
        Assert.False(await PassesAsync(_member, "profileId", 9999));
    }

    [Fact]
    public async Task ProfilesInsideABodyOrQueryObject_AreChecked()
    {
        Assert.False(await PassesAsync(_member, "dto", new ManualAddDto { ProfileId = _adminProfile }));
        Assert.True(await PassesAsync(_member, "dto", new ManualAddDto { ProfileId = _memberProfile }));
        Assert.False(await PassesAsync(_member, "query", new MediaQueryParameters { ProfileId = _adminProfile }));
        Assert.True(await PassesAsync(_member, "query", new MediaQueryParameters()));
        Assert.False(await PassesAsync(_member, "dto",
            new PropagationRuleCreateDto { SourceProfileId = _adminProfile, TargetProfileId = _memberProfile }));
    }

    [Fact]
    public async Task AdministratorsAndRequestsWithoutAUserSession_ArePassedThrough()
    {
        Assert.True(await PassesAsync(_admin, "profileId", _memberProfile));
        Assert.True(await PassesAsync(null, "profileId", _memberProfile));
        Assert.True(await PassesAsync(_member, "seriesId", _adminProfile));
    }

    [Fact]
    public async Task OnlyAdministrators_ChangePropagationRules()
    {
        var http = new DefaultHttpContext();
        http.Items["UserId"] = _member;
        var settings = new SettingsController(_db, null!) { ControllerContext = new ControllerContext { HttpContext = http } };

        var created = await settings.CreatePropagationRule(new() { SourceProfileId = _joint, TargetProfileId = _memberProfile });

        Assert.IsType<ForbidResult>(created.Result);
        Assert.IsType<ForbidResult>(await settings.UpdatePropagationRule(1, new() { IsActive = true }));
        Assert.IsType<ForbidResult>(await settings.DeletePropagationRule(1));
    }

    [Fact]
    public void EveryRouteUnderAProfile_NamesItSoTheFilterSeesIt()
    {
        var actions = typeof(ProfileController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes<HttpMethodAttribute>().Any(route => route.Template?.StartsWith('{') == true));
        Assert.All(actions, method => Assert.Contains(method.GetParameters(), parameter => parameter.Name == "profileId"));
    }

    private async Task<bool> PassesAsync(int? userId, string name, object value)
    {
        var http = new DefaultHttpContext();
        if (userId.HasValue) http.Items["UserId"] = userId.Value;
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?> { [name] = value }, new object());
        var reached = false;
        await new ProfileAccessFilter(_db).OnActionExecutionAsync(executing, () =>
        {
            reached = true;
            return Task.FromResult(new ActionExecutedContext(action, [], new object()));
        });
        Assert.Equal(reached, executing.Result is null);
        if (!reached) Assert.IsType<ForbidResult>(executing.Result);
        return reached;
    }

    private async Task<int> AddUserAsync(string name, bool admin)
    {
        var user = new User { Username = name, JellyfinUserId = "jf-" + name, IsAdmin = admin };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> AddProfileAsync(string name, int userId)
    {
        var profile = new Profile { UserId = userId, DisplayName = name, JellyfinUserId = "jp-" + name };
        _db.Profiles.Add(profile);
        await _db.SaveChangesAsync();
        return profile.Id;
    }
}
