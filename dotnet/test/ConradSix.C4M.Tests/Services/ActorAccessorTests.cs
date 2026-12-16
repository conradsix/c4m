namespace ConradSix.C4M.Tests.Services;

using System.Security.Claims;

using AwesomeAssertions;

using ConradSix.C4M;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

public sealed class ActorAccessorTests
{
    [Fact]
    public void ClaimsActor_SignedInUser_IsTheirIdAndName() =>
        Claims(new Claim("sub", "staff:1"), new Claim("name", "Edith Editor")).Actor
            .Should().Be(new CmsActor("staff:1", "Edith Editor"));

    [Fact]
    public void ClaimsActor_WithoutANameClaim_HasNoName() =>
        Claims(new Claim("sub", "staff:1")).Actor.Should().Be(new CmsActor("staff:1"));

    [Fact]
    public void ClaimsActor_LongName_IsCutShort() =>
        Claims(new Claim("sub", "staff:1"), new Claim("name", new string('n', CmsActor.MaxLength + 10))).Actor!.Name
            .Should().HaveLength(CmsActor.MaxLength);

    [Fact]
    public void ClaimsActor_AnonymousRequest_IsNone() =>
        Claims().Actor.Should().BeNull();

    [Fact]
    public void ClaimsActor_OutsideARequest_IsNone() =>
        new ClaimsCmsActorAccessor(new HttpContextAccessor(), "sub", "name").Actor.Should().BeNull();

    [Fact]
    public void ClaimsActor_WithoutANameClaimType_TakesOnlyTheId()
    {
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = Principal(new Claim("sub", "staff:1"), new Claim("name", "Edith Editor")) } };

        new ClaimsCmsActorAccessor(http, "sub", nameClaimType: null).Actor.Should().Be(new CmsActor("staff:1"));
    }

    [Fact]
    public void AddC4M_WithoutAnActorAccessor_RecordsNoAuthor() =>
        Resolve(_ => { }).Should().BeOfType<NullCmsActorAccessor>().Which.Actor.Should().BeNull();

    [Fact]
    public void UseClaimsActor_TakesTheActorFromTheRequestsClaims() =>
        Resolve(c4m => c4m.UseClaimsActor("sub", "name")).Should().BeOfType<ClaimsCmsActorAccessor>();

    private static ClaimsCmsActorAccessor Claims(params Claim[] claims) =>
        new(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = Principal(claims) } }, "sub", "name");

    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(claims.Length == 0 ? new ClaimsIdentity() : new ClaimsIdentity(claims, "test"));

    private static ICmsActorAccessor Resolve(Action<C4MBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddC4M(c4m => configure(c4m.UsePostgres(_ => "Host=unused")));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICmsActorAccessor>();
    }
}
