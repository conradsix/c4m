namespace ConradSix.C4M.Testing;

// An actor accessor whose actor tests set, as a host's would take it from the signed-in user. With none set, changes are
// recorded without an author, as an anonymous host's are.
public sealed class FakeActorAccessor : ICmsActorAccessor
{
    public CmsActor? Actor { get; set; }

    public void Clear() => this.Actor = null;
}
