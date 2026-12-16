#pragma warning disable SA1402 // The endpoint kinds are kept with the attribute and helper that use them.
#pragma warning disable SA1649 // File name should match first type name
namespace ConradSix.C4M;

using System.Reflection;

using FastEndpoints;

public enum CmsEndpointKind
{
    // Drafts, history, schemas and every change.
    Editor,

    // What a public site reads: published pages by path, and menus.
    Delivery,
}

// What an endpoint does with the CMS's content, so a host can let some people read the editor's endpoints but not
// change anything.
public enum CmsEndpointAccess
{
    // Reads drafts, history, schemas or previews, and changes nothing. Every delivery endpoint reads.
    Read,

    // Saves, publishes, unpublishes, archives or registers something.
    Write,
}

public static class C4MEndpoints
{
    // Add it to the host's FastEndpoints assemblies to serve the CMS's endpoints.
    public static Assembly Assembly { get; } = typeof(C4MEndpoints).Assembly;
}

public static class CmsEndpointDefinitionExtensions
{
    // For the host's FastEndpoints configurator. Returns false for endpoints that aren't the CMS's.
    public static bool ConfigureCmsEndpoint(
        this EndpointDefinition endpoint,
        Action<EndpointDefinition> editor,
        Action<EndpointDefinition> delivery) =>
        endpoint.ConfigureCmsEndpoint(editorRead: editor, editorWrite: editor, delivery: delivery);

    // As the overload above, but the editor's endpoints that only read are configured apart from those that change
    // something, for example to let everyone read drafts and history but only editors save and publish.
    public static bool ConfigureCmsEndpoint(
        this EndpointDefinition endpoint,
        Action<EndpointDefinition> editorRead,
        Action<EndpointDefinition> editorWrite,
        Action<EndpointDefinition> delivery)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(editorRead);
        ArgumentNullException.ThrowIfNull(editorWrite);
        ArgumentNullException.ThrowIfNull(delivery);
        switch (endpoint.EndpointType.GetCustomAttribute<CmsEndpointAttribute>())
        {
            case { Kind: CmsEndpointKind.Delivery }:
                delivery(endpoint);
                return true;
            case { Kind: CmsEndpointKind.Editor, Access: CmsEndpointAccess.Read }:
                editorRead(endpoint);
                return true;
            case { Kind: CmsEndpointKind.Editor }:
                editorWrite(endpoint);
                return true;
            default:
                return false;
        }
    }
}

// Marks a CMS endpoint so the host can authorize editor and delivery endpoints differently, and the editor's reads apart
// from its writes.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CmsEndpointAttribute(CmsEndpointKind kind, CmsEndpointAccess access) : Attribute
{
    // Without an access, a delivery endpoint reads and an editor endpoint writes, so an editor endpoint is never taken
    // for a read unless it says so.
    public CmsEndpointAttribute(CmsEndpointKind kind)
        : this(kind, kind == CmsEndpointKind.Delivery ? CmsEndpointAccess.Read : CmsEndpointAccess.Write)
    {
    }

    public CmsEndpointKind Kind { get; } = kind;

    public CmsEndpointAccess Access { get; } = access;
}
