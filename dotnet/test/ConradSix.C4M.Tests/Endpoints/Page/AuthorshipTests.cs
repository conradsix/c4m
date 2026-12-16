namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

using Microsoft.Extensions.DependencyInjection;

// Who saved each version and who published or unpublished the page, as the host's actor accessor gives them.
[Collection(C4MAppCollection.Name)]
public sealed class AuthorshipTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private static readonly CmsActor Edith = new("staff:1", "Edith Editor");

    private static readonly CmsActor Mark = new("staff:2", "Mark Manager");

    private static readonly CmsActor Importer = new("service:importer");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatePage_WithAnActor_RecordsThemAsTheAuthorAndPublisher()
    {
        fixture.Actors.Actor = Edith;

        var page = await this.CreatePageAsync("about");

        var history = await this.HistoryAsync(page.Id);
        history.Versions.Should().ContainSingle().Which.CreatedBy.Should().Be(Edith);
        var publication = history.Publications.Should().ContainSingle().Subject;
        publication.Kind.Should().Be(PagePublicationKind.Published);
        publication.PageVersionId.Should().Be(page.PageDetails.PageVersionId);
        publication.Actor.Should().Be(Edith);
        publication.CreatedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task UpdatePage_EachVersion_KeepsItsOwnAuthor()
    {
        fixture.Actors.Actor = Edith;
        var page = await this.CreatePageAsync("about");
        fixture.Actors.Actor = Importer;

        var draft = await this.SaveDraftAsync(page, "Imported");

        var history = await this.HistoryAsync(page.Id);
        history.Versions.Select(version => (version.PageVersionId, version.CreatedBy)).Should().Equal(
            (draft, Importer),
            (page.PageDetails.PageVersionId, Edith));

        // Saving a draft publishes nothing.
        history.Publications.Should().ContainSingle();
    }

    [Fact]
    public async Task UnpublishAndPublish_RecordWhoDidEach_NewestFirst()
    {
        fixture.Actors.Actor = Edith;
        var page = await this.CreatePageAsync("about");
        var client = fixture.CreateClient();
        var current = page.PageDetails.PageVersionId;

        fixture.Actors.Actor = Mark;
        (await client.PostAsJsonAsync($"/pages/{page.Id}/unpublish", new PagePublicationRequest(current, true), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        fixture.Actors.Actor = Edith;
        (await client.PostAsJsonAsync($"/pages/{page.Id}/publish", new PagePublicationRequest(current, false), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var history = await this.HistoryAsync(page.Id);
        history.Publications.Select(publication => (publication.Kind, publication.PageVersionId, publication.Actor)).Should().Equal(
            (PagePublicationKind.Published, current, Edith),
            (PagePublicationKind.Unpublished, null, Mark),
            (PagePublicationKind.Published, current, Edith));
    }

    [Fact]
    public async Task Publish_APublishedPage_RecordsNothingMore()
    {
        var page = await this.CreatePageAsync("about");

        (await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/publish",
            new PagePublicationRequest(page.PageDetails.PageVersionId, true),
            Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await this.HistoryAsync(page.Id)).Publications.Should().ContainSingle();
    }

    [Fact]
    public async Task SetCurrentVersion_OfAPublishedPage_RecordsTheVersionGoingLive()
    {
        fixture.Actors.Actor = Edith;
        var page = await this.CreatePageAsync("about");
        var draft = await this.SaveDraftAsync(page, "Second");
        fixture.Actors.Actor = Mark;

        await TestPageHelper.SetCurrentVersionAsync(fixture.CreateClient(), draft, Ct);

        var publication = (await this.HistoryAsync(page.Id)).Publications[0];
        publication.Kind.Should().Be(PagePublicationKind.Published);
        publication.PageVersionId.Should().Be(draft);
        publication.Actor.Should().Be(Mark);
    }

    [Fact]
    public async Task SetCurrentVersion_OfAnUnpublishedPage_RecordsNoPublication()
    {
        var client = fixture.CreateClient();
        var page = await this.CreatePageAsync("about");
        (await client.PostAsJsonAsync($"/pages/{page.Id}/unpublish", new PagePublicationRequest(page.PageDetails.PageVersionId, true), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var draft = await this.SaveDraftAsync(page, "Second");

        await TestPageHelper.SetCurrentVersionAsync(client, draft, Ct);

        (await this.HistoryAsync(page.Id)).Publications.Select(publication => publication.Kind)
            .Should().Equal(PagePublicationKind.Unpublished, PagePublicationKind.Published);
    }

    [Fact]
    public async Task ConvertToFolderAndBack_RecordWhoTookThePageOfflineAndWhoPublishedItAgain()
    {
        var client = fixture.CreateClient();
        var page = await this.CreatePageAsync("guides");
        fixture.Actors.Actor = Mark;
        (await client.PostAsJsonAsync($"/pages/{page.Id}/convert-to-folder", new PagePublicationRequest(page.PageDetails.PageVersionId, true), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        fixture.Actors.Actor = Edith;
        var version = await TestFolderHelper.VersionAsync(client, page.Id);

        (await client.PostAsJsonAsync($"/pages/{page.Id}/convert-to-page", new ConvertToPageRequest([], version, TestFolderHelper.Seo), Ct))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var history = await this.HistoryAsync(page.Id);
        history.Publications.Select(publication => (publication.Kind, publication.Actor)).Should().Equal(
            (PagePublicationKind.Published, Edith),
            (PagePublicationKind.Unpublished, Mark),
            (PagePublicationKind.Published, null));
        history.Publications[0].PageVersionId.Should().Be(history.Versions[0].PageVersionId);
        history.Versions[0].CreatedBy.Should().Be(Edith);
    }

    [Fact]
    public async Task CreatePageAsync_ThroughTheService_RecordsTheActorAsAnEndpointDoes()
    {
        var blockType = await TestBlockTypeBuilder.CreateTextBlock("text").CreateAsync(fixture.CreateClient(), Ct);
        fixture.Actors.Actor = Importer;
        await using var scope = fixture.Services.CreateAsyncScope();

        var created = (PageCreated)await scope.ServiceProvider.GetRequiredService<IPageService>().CreatePageAsync(
            new NewPage(
                PageId: null,
                ParentId: null,
                NavigationMenuId: null,
                Slug: "imported",
                Blocks: [new PageBlock(BlockId: null, blockType.Id, TestBlockTypeBuilder.GenerateTextBlockJson("Imported"))],
                Metadata: new PageVersionMetadata("Imported", "An imported page.", null, true, true),
                Publish: true),
            Ct);

        var history = await this.HistoryAsync(created.PageId);
        history.Versions.Should().ContainSingle().Which.CreatedBy.Should().Be(Importer);
        history.Publications.Should().ContainSingle().Which.Actor.Should().Be(Importer);
    }

    [Fact]
    public async Task Delivery_NeverShowsWhoMadeAChange()
    {
        fixture.Actors.Actor = Edith;
        var page = await this.CreatePageAsync("about");

        var delivered = await fixture.CreateClient().GetStringAsync(TestFolderHelper.ByPath(page.PageDetails.Path), Ct);

        delivered.Should().NotContain(Edith.Id).And.NotContain(Edith.Name);
    }

    [Fact]
    public void CmsActor_ShouldRefuseAnEmptyOrTooLongIdAndATooLongName()
    {
        FluentActions.Invoking(() => new CmsActor(" ")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new CmsActor(new string('a', CmsActor.MaxLength + 1))).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new CmsActor("staff:1", new string('a', CmsActor.MaxLength + 1))).Should().Throw<ArgumentOutOfRangeException>();
        new CmsActor("staff:1", " ").Name.Should().BeNull();
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private async Task<TestPageResult> CreatePageAsync(string slug)
    {
        var client = fixture.CreateClient();
        var blockType = await TestBlockTypeBuilder.CreateTextBlock($"text-{Guid.NewGuid():N}").CreateAsync(client, Ct);
        return await TestCreatePageRequestBuilder.Create()
            .WithSlug(slug)
            .WithSingleTextBlock(blockType.Id, "First")
            .CreateAsync(client, Ct);
    }

    private async Task<Guid> SaveDraftAsync(TestPageResult page, string text)
    {
        var client = fixture.CreateClient();
        var latest = await TestPageHelper.GetPageAsync(client, page.Id, latest: true, Ct);
        var draft = await TestUpdatePageRequestBuilder.Create()
            .WithSlug(page.ExpectedSlug)
            .WithLatestVersion(latest.LatestPageVersionId!.Value)
            .WithSingleNewTextBlock(page.PageDetails.Blocks[0].BlockTypeId, text)
            .UpdateAsync(client, page.Id, Ct);
        return draft.PageDetails.PageVersionId;
    }

    private async Task<GetPageHistoryResponse> HistoryAsync(Guid pageId) =>
        await TestPageHelper.GetPageHistoryAsync(fixture.CreateClient(), pageId, Ct);
}
