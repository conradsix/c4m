#pragma warning disable SA1402 // The sample endpoint is kept with the tests that use it.
namespace ConradSix.C4M.Tests.Endpoints;

using System.Reflection;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;

using FastEndpoints;

public sealed class CmsEndpointKindTests
{
    private static IEnumerable<Type> EngineEndpoints => C4MEndpoints.Assembly.GetTypes()
        .Where(type => !type.IsAbstract && typeof(IEndpoint).IsAssignableFrom(type));

    [Fact]
    public void EveryEngineEndpoint_ShouldBeMarkedAsEditorOrDelivery() =>
        EngineEndpoints.Where(type => type.GetCustomAttribute<CmsEndpointAttribute>() is null).Select(type => type.Name)
            .Should().BeEmpty();

    [Fact]
    public void DeliveryEndpoints_ShouldBeThePublishedPageAndMenuReads() =>
        EngineEndpoints.Where(type => type.GetCustomAttribute<CmsEndpointAttribute>()?.Kind == CmsEndpointKind.Delivery)
            .Select(type => type.Name)
            .Should().BeEquivalentTo("GetPageByPath", "ListPublishedPages", "GetMenu", "GetDefaultMenu", "GetFooterMenu");

    [Theory]
    [InlineData(typeof(UpdatePage), "editor")]
    [InlineData(typeof(GetPage), "editor")]
    [InlineData(typeof(PreviewPage), "editor")]
    [InlineData(typeof(GetPageByPath), "delivery")]
    [InlineData(typeof(HostEndpoint), null)]
    public void ConfigureCmsEndpoint_ShouldApplyTheKindsPolicyOnlyToCmsEndpoints(Type endpointType, string? expected)
    {
        string? applied = null;

        var configured = new EndpointDefinition(endpointType, typeof(EmptyRequest), typeof(object))
            .ConfigureCmsEndpoint(_ => applied = "editor", _ => applied = "delivery");

        configured.Should().Be(expected is not null);
        applied.Should().Be(expected);
    }

    [Theory]
    [InlineData(typeof(GetPage), "read")]
    [InlineData(typeof(GetPageHistory), "read")]
    [InlineData(typeof(PreviewPage), "read")]
    [InlineData(typeof(UpdatePage), "write")]
    [InlineData(typeof(PublishPage), "write")]
    [InlineData(typeof(GetPageByPath), "delivery")]
    [InlineData(typeof(HostEndpoint), null)]
    public void ConfigureCmsEndpoint_WithReadsApart_ShouldApplyTheAccessPolicyOnlyToCmsEndpoints(Type endpointType, string? expected)
    {
        string? applied = null;

        var configured = new EndpointDefinition(endpointType, typeof(EmptyRequest), typeof(object))
            .ConfigureCmsEndpoint(editorRead: _ => applied = "read", editorWrite: _ => applied = "write", delivery: _ => applied = "delivery");

        configured.Should().Be(expected is not null);
        applied.Should().Be(expected);
    }

    [Theory]
    [InlineData(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
    [InlineData(CmsEndpointKind.Delivery, CmsEndpointAccess.Read)]
    public void CmsEndpointAttribute_WithoutAnAccess_ShouldTakeAnEditorEndpointForAWrite(CmsEndpointKind kind, CmsEndpointAccess expected) =>
        new CmsEndpointAttribute(kind).Access.Should().Be(expected);

    [Fact]
    public void ConfigureCmsEndpoint_WithReadsApart_ShouldTakeAnUndeclaredEditorEndpointForAWrite()
    {
        string? applied = null;

        new EndpointDefinition(typeof(UndeclaredEditorEndpoint), typeof(EmptyRequest), typeof(object))
            .ConfigureCmsEndpoint(editorRead: _ => applied = "read", editorWrite: _ => applied = "write", delivery: _ => applied = "delivery");

        applied.Should().Be("write");
    }
}

// An endpoint of the host's own, which the engine leaves alone.
public sealed class HostEndpoint : EndpointWithoutRequest
{
    public override void Configure() => this.Get("/host");
}

// An editor endpoint marked as earlier releases marked them, without an access.
[CmsEndpoint(CmsEndpointKind.Editor)]
public sealed class UndeclaredEditorEndpoint : EndpointWithoutRequest
{
    public override void Configure() => this.Get("/undeclared");
}
