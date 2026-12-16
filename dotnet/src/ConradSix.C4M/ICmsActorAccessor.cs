#pragma warning disable SA1402 // The actor and the default accessors are kept with their contract.
namespace ConradSix.C4M;

using Microsoft.AspNetCore.Http;

// Says who is making the change in hand, so a page's history shows who saved each version and who published or
// unpublished it. The engine asks as it writes, inside its own operations, and records the answer as it is.
public interface ICmsActorAccessor
{
    // Null when the host doesn't know who is acting, such as a host that lets anyone write: the change is recorded
    // without an author.
    CmsActor? Actor { get; }
}

// Someone, or something such as an importer, that changes the CMS's content. Id is the host's own identifier for them,
// and Name what an editor sees in history, as it was when they acted.
public sealed record CmsActor
{
    public const int MaxLength = 200;

    public CmsActor(string id, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id.Length, MaxLength, nameof(id));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name?.Length ?? 0, MaxLength, nameof(name));
        this.Id = id;
        this.Name = string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public string Id { get; }

    public string? Name { get; }
}

// The default: changes are recorded without an author.
public sealed class NullCmsActorAccessor : ICmsActorAccessor
{
    public CmsActor? Actor => null;
}

// Takes the actor from the signed-in user's claims: the first claim of the id type, and of the name type if one is
// given. A request without the id claim, such as an anonymous one, has no actor. A name longer than an actor's is cut
// short, since it's only shown; an id that long is refused.
public sealed class ClaimsCmsActorAccessor(IHttpContextAccessor http, string idClaimType, string? nameClaimType) : ICmsActorAccessor
{
    public CmsActor? Actor
    {
        get
        {
            if (http.HttpContext?.User is not { } user || user.FindFirst(idClaimType)?.Value is not { Length: > 0 } id)
            {
                return null;
            }

            var name = nameClaimType is null ? null : user.FindFirst(nameClaimType)?.Value;
            return new CmsActor(id, name?.Length > CmsActor.MaxLength ? name[..CmsActor.MaxLength] : name);
        }
    }
}
