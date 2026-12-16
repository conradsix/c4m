namespace ConradSix.C4M.Tests.Endpoints;

using System.Reflection;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;

using FastEndpoints;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

// The access each engine endpoint declares, against what it does over HTTP.
[Collection(C4MAppCollection.Name)]
public sealed class CmsEndpointAccessTests(C4MAppFixture fixture)
{
    // Endpoints that post but change nothing.
    private static readonly IReadOnlyList<Type> PostedReads = [typeof(PreviewPage)];

    [Fact]
    public void EditorEndpoints_ShouldReadOnlyWhenTheyGetOrChangeNothing()
    {
        var endpoints = fixture.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(endpoint => (
                Definition: endpoint.Metadata.GetMetadata<EndpointDefinition>(),
                Methods: endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(endpoint => endpoint.Definition?.EndpointType.GetCustomAttribute<CmsEndpointAttribute>() is { Kind: CmsEndpointKind.Editor })
            .Select(endpoint => (
                endpoint.Definition!.EndpointType,
                Declared: endpoint.Definition.EndpointType.GetCustomAttribute<CmsEndpointAttribute>()!.Access,
                Expected: endpoint.Methods.SequenceEqual(["GET"]) || PostedReads.Contains(endpoint.Definition.EndpointType)
                    ? CmsEndpointAccess.Read
                    : CmsEndpointAccess.Write))
            .ToArray();

        endpoints.Should().NotBeEmpty();
        endpoints.Where(endpoint => endpoint.Declared != endpoint.Expected).Select(endpoint => endpoint.EndpointType.Name)
            .Should().BeEmpty();
    }

    [Fact]
    public void EditorEndpoints_ShouldIncludeTheUnsavedPreviewAsARead() =>
        typeof(PreviewPage).GetCustomAttribute<CmsEndpointAttribute>()
            .Should().BeEquivalentTo(new { Kind = CmsEndpointKind.Editor, Access = CmsEndpointAccess.Read });
}
