namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;

// A host that lets anyone read and write, and gives no actor, as hosts did before the engine recorded authors: the
// fixture's host with its actor unset. Every change works without signing in and is recorded without an author.
[Collection(C4MAppCollection.Name)]
public sealed class AnonymousHostTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnonymousHost_CreatesSavesPublishesAndPreviewsPages_WithoutRecordingAuthors()
    {
        var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization.Should().BeNull();
        var blockType = await TestBlockTypeBuilder.CreateTextBlock("text").CreateAsync(client, Ct);
        var page = await TestCreatePageRequestBuilder.Create()
            .WithSlug("about")
            .WithSingleTextBlock(blockType.Id, "First")
            .CreateAsync(client, Ct);
        var draft = await TestUpdatePageRequestBuilder.Create()
            .WithSlug("about")
            .WithLatestVersion(page.PageDetails.PageVersionId)
            .WithSingleNewTextBlock(blockType.Id, "Second")
            .UpdateAsync(client, page.Id, Ct);
        var second = draft.PageDetails.PageVersionId;
        await TestPageHelper.SetCurrentVersionAsync(client, second, Ct);
        (await client.PostAsJsonAsync($"/pages/{page.Id}/unpublish", new PagePublicationRequest(second, true), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync($"/pages/{page.Id}/publish", new PagePublicationRequest(second, false), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var preview = await client.PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock(TestBlockTypeBuilder.GenerateTextBlockJson("Third"), blockType.Id)]),
            Ct);

        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        var history = await TestPageHelper.GetPageHistoryAsync(client, page.Id, Ct);
        history.Versions.Should().HaveCount(2).And.AllSatisfy(version => version.CreatedBy.Should().BeNull());
        history.Publications.Select(publication => (publication.Kind, publication.PageVersionId, publication.Actor)).Should().Equal(
            (PagePublicationKind.Published, second, null),
            (PagePublicationKind.Unpublished, null, null),
            (PagePublicationKind.Published, second, null),
            (PagePublicationKind.Published, page.PageDetails.PageVersionId, null));
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();
}
