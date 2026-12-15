namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Endpoints.Menu;
using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Model;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;
using ConradSix.C4M.Testing;

using Microsoft.Extensions.DependencyInjection;

using static ConradSix.C4M.Tests.Endpoints.Page.TestFolderHelper;

// A folder becomes a page with its first content, published with it when published pages sit beneath; a page becomes a
// folder unless something links to it, unpublished while the pages beneath stay published and its versions kept.
[Collection(C4MAppCollection.Name)]
public sealed class PageFolderConversionTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private static readonly PageVersionMetadata SeoMetadata = new("Guides", "Everything about the guides.", null, true, true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The pages beneath now sit beneath a page rather than a folder, which their breadcrumbs may show.
    [Fact]
    public async Task ConvertToPage_WithPublish_PublishesItsFirstVersionAndReportsThePageAndThePagesBeneath()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId);
        fixture.Changes.Clear();

        var response = await ConvertToPageAsync(client, folderId, [new CreatePageBlock(blockTypeId, "{}")]);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        page.PageId.Should().Be(folderId);
        page.IsPublished.Should().BeTrue();
        page.CurrentPageVersionId.Should().Be(page.PageVersionId);
        page.Blocks.Should().ContainSingle().Which.BlockTypeId.Should().Be(blockTypeId);
        page.Seo.Title.Should().Be(Seo.Title);
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListedAsync(client, folderId)).Kind.Should().Be(PageKind.Page);
        fixture.Changes.Changes.Should().Equal(CmsChange.Page("/guides"), CmsChange.Content);
    }

    [Fact]
    public async Task ConvertToPage_WithoutPublish_SavesACurrentDraftAndReportsNothing()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId, publish: false);

        var response = await ConvertToPageAsync(client, folderId, [], publish: false);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        page.IsPublished.Should().BeFalse();
        page.CurrentPageVersionId.Should().Be(page.PageVersionId);
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await TestPageHelper.GetPageAsync(client, folderId, latest: true, Ct)).PageVersionId.Should().Be(page.PageVersionId);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task ConvertToPage_WithoutPublishWhilePublishedPagesSitBeneath_ReturnsBadRequestAndStaysAFolder()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId);
        fixture.Changes.Clear();

        var response = await ConvertToPageAsync(client, folderId, [], publish: false);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal(PageService.PublishedPagesBeneath);
        await AssertFolderAsync(client, folderId);
        (await fixture.Data.CountVersionsAsync(folderId, Ct)).Should().Be(0);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task ConvertToPage_WithAStaleVersion_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var stale = await VersionAsync(client, folderId);
        (await client.PutAsJsonAsync($"/pages/{folderId}/metadata", new UpdatePageMetadataRequest(new Dictionary<string, JsonElement>(), stale), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await client.PostAsJsonAsync($"/pages/{folderId}/convert-to-page", new ConvertToPageRequest([], stale, Seo), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await response.Content.ReadFromJsonAsync<ConflictResponse>(Ct))!;
        conflict.Id.Should().Be(folderId);
        conflict.Version.Should().Be(await VersionAsync(client, folderId));
        await AssertFolderAsync(client, folderId);
    }

    [Fact]
    public async Task ConvertToPage_ForAPage_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "about");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);

        var response = await client.PostAsJsonAsync($"/pages/{pageId}/convert-to-page", new ConvertToPageRequest([], page.Version, Seo), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("This page isn't a folder. Only a folder can be converted to a page.");
        (await fixture.Data.CountVersionsAsync(pageId, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task ConvertToPage_ForAMissingOrArchivedFolder_ReturnsNotFound()
    {
        var client = fixture.CreateClient();
        var archived = await fixture.Data.AddFolderAsync("archived", archivedAt: DateTimeOffset.UtcNow, cancellationToken: Ct);

        var missing = await client.PostAsJsonAsync($"/pages/{Guid.NewGuid()}/convert-to-page", new ConvertToPageRequest([], 1, Seo), Ct);
        var archivedResponse = await client.PostAsJsonAsync($"/pages/{archived.Id}/convert-to-page", new ConvertToPageRequest([], await VersionAsync(client, archived.Id), Seo), Ct);

        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        archivedResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ConvertToPage_WithABlockTypeThatDoesNotExist_ReturnsBadRequestAndStaysAFolder()
    {
        var client = fixture.CreateClient();
        var blockTypeId = Guid.NewGuid();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await ConvertToPageAsync(client, folderId, [new CreatePageBlock(blockTypeId, "{}")]);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal($"Block type with ID '{blockTypeId}' does not exist");
        await AssertFolderAsync(client, folderId);
        (await fixture.Data.CountVersionsAsync(folderId, Ct)).Should().Be(0);
    }

    // The block is refused only as the version is saved, after the folder has become a page in the same transaction.
    [Fact]
    public async Task ConvertToPage_WithARetiredBlock_ReturnsBadRequestAndStaysAFolder()
    {
        var client = fixture.CreateClient();
        var retired = C4MAppFixture.RetiredBlockTypes[0];
        var blockTypeId = await fixture.Data.AddBlockTypeAsync(retired, cancellationToken: Ct);
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await ConvertToPageAsync(client, folderId, [new CreatePageBlock(blockTypeId, "{}")]);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal($"The {retired} block is retired. Remove it before saving.");
        await AssertFolderAsync(client, folderId);
        (await fixture.Data.CountVersionsAsync(folderId, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task ConvertToPage_WithPublishButNoTitle_ReturnsBadRequestAndStaysAFolder()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await client.PostAsJsonAsync($"/pages/{folderId}/convert-to-page", new ConvertToPageRequest([], await VersionAsync(client, folderId)), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Contain("SEO title is required before publishing.");
        await AssertFolderAsync(client, folderId);
        (await fixture.Data.CountVersionsAsync(folderId, Ct)).Should().Be(0);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task ConvertToPage_BeneathAnUnpublishedPage_IsPublishedOnlyOnceThatPageIs()
    {
        var client = fixture.CreateClient();
        var draftId = await CreatePageAsync(client, "draft", publish: false);
        var folderId = await CreateFolderAsync(client, "guides", draftId);

        var refused = await ConvertToPageAsync(client, folderId, []);
        var drafted = await ConvertToPageAsync(client, folderId, [], publish: false);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(refused)).Should().Equal("Ancestor page '/draft' must be published first.");
        drafted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await drafted.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!.IsPublished.Should().BeFalse();
    }

    [Fact]
    public async Task ConvertToPage_WithATitleTheHostRefuses_ReturnsTheHostsError()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await client.PostAsJsonAsync(
            $"/pages/{folderId}/convert-to-page",
            new ConvertToPageRequest([], await VersionAsync(client, folderId), Seo with { Title = RefusedTitleRule.RefusedTitle }),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal(RefusedTitleRule.Error);
        await AssertFolderAsync(client, folderId);
    }

    [Fact]
    public async Task ConvertToPage_WithALinkToItself_PublishesIt()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await ConvertToPageAsync(client, folderId, [new CreatePageBlock(blockTypeId, LinkTo(folderId))]);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        page.IsPublished.Should().BeTrue();
        page.References.Should().ContainSingle().Which.TargetId.Should().Be(folderId);
    }

    [Fact]
    public async Task ConvertToPageAsync_AfterARefusal_ConvertsInTheSameScope()
    {
        var folder = await fixture.Data.AddFolderAsync("guides", cancellationToken: Ct);
        var client = fixture.CreateClient();
        var version = await VersionAsync(client, folder.Id);
        await using var scope = fixture.Services.CreateAsyncScope();
        var pages = scope.ServiceProvider.GetRequiredService<IPageService>();

        var stale = await pages.ConvertToPageAsync(folder.Id, new PageConversion(version + 1, [], SeoMetadata), Ct);
        var untitled = await pages.ConvertToPageAsync(folder.Id, new PageConversion(version, [], PageVersionMetadata.Empty), Ct);
        var converted = await pages.ConvertToPageAsync(folder.Id, new PageConversion(version, [], SeoMetadata), Ct);
        var again = await pages.ConvertToPageAsync(folder.Id, new PageConversion(await VersionAsync(client, folder.Id), [], SeoMetadata), Ct);
        var missing = await pages.ConvertToPageAsync(Guid.NewGuid(), new PageConversion(version, [], SeoMetadata), Ct);

        stale.Should().BeOfType<ConvertToPageConflict>().Which.Conflict.Version.Should().Be(version);
        untitled.Should().BeOfType<ConvertToPageInvalid>().Which.Errors.Should().Contain("SEO title is required before publishing.");
        var page = converted.Should().BeOfType<ConvertedToPage>().Subject;
        page.Path.Should().Be("/guides");
        page.Published.Should().BeTrue();
        (await TestPageHelper.GetPageAsync(client, folder.Id, Ct)).PageVersionId.Should().Be(page.PageVersionId);
        again.Should().BeOfType<ConvertToPageNotFolder>();
        missing.Should().BeOfType<ConvertToPageMissing>();
        fixture.Changes.Changes.Should().Equal(CmsChange.Page("/guides"));
    }

    [Fact]
    public async Task ConvertToFolder_ForAPublishedPageWithPagesBeneath_KeepsThemLiveAndItsVersionsAsHistory()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var childId = await CreatePageAsync(client, "first", pageId);
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        fixture.Changes.Clear();

        var response = await client.PostAsJsonAsync($"/pages/{pageId}/convert-to-folder", new PagePublicationRequest(page.PageVersionId, true), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertFolderAsync(client, pageId);
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await TestPageHelper.GetPageHistoryAsync(client, pageId, Ct)).Versions.Should().ContainSingle().Which.IsCurrent.Should().BeFalse();
        var retained = await TestPageHelper.GetPageVersionAsync(client, page.PageVersionId, Ct);
        retained.IsPublished.Should().BeFalse();
        retained.CurrentPageVersionId.Should().BeNull();
        var child = await client.GetFromJsonAsync<GetPageResponse>($"/pages/{childId}?includeBreadcrumbs=true", Ct);
        child!.Breadcrumbs!.Select(crumb => crumb.Kind).Should().Equal(PageKind.Folder, PageKind.Page);
        fixture.Changes.Changes.Should().Equal(CmsChange.Content);
    }

    [Fact]
    public async Task ConvertToFolder_ForADraft_ReportsNothing()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides", publish: false);

        var response = await ConvertToFolderAsync(client, pageId);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertFolderAsync(client, pageId);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task ConvertToFolder_WhileAPublishedPageLinksToIt_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var pageId = await CreatePageAsync(client, "guides");
        var linkingId = await CreatePageAsync(client, "linking", blocks: [new CreatePageBlock(blockTypeId, LinkTo(pageId))]);

        var response = await ConvertToFolderAsync(client, pageId);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await response.Content.ReadFromJsonAsync<UnpublishPageConflict>(Ct))!;
        conflict.Code.Should().Be("page-referenced");
        conflict.TotalPages.Should().Be(1);
        conflict.Pages.Should().ContainSingle().Which.PageId.Should().Be(linkingId);
        conflict.TotalMenus.Should().Be(0);
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // Unlike unpublishing, the pages beneath don't block merely by being there, since a folder counts as their published
    // ancestor. A link from one does, since nothing may link to a folder.
    [Fact]
    public async Task ConvertToFolder_WhileAPageBeneathLinksToIt_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var pageId = await CreatePageAsync(client, "guides");
        await CreatePageAsync(client, "first", pageId);
        var linkingId = await CreatePageAsync(client, "linking", pageId, blocks: [new CreatePageBlock(blockTypeId, LinkTo(pageId))]);

        var response = await ConvertToFolderAsync(client, pageId);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await response.Content.ReadFromJsonAsync<UnpublishPageConflict>(Ct))!;
        conflict.Code.Should().Be("page-referenced");
        conflict.Pages.Should().ContainSingle().Which.PageId.Should().Be(linkingId);
        conflict.Pages[0].Reason.Should().StartWith("Link in ");
    }

    [Fact]
    public async Task ConvertToFolder_WhileAMenuLinksToIt_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var actionId = await this.MenuActionAsync();
        var item = new MenuItem("Guides", actionId, JsonSerializer.Serialize(new { pageRef = new { __typename = "page-ref", id = pageId } }), null);
        (await client.PostAsJsonAsync("/menus", new CreateMenuRequest("main", [item]), Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await ConvertToFolderAsync(client, pageId);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await response.Content.ReadFromJsonAsync<UnpublishPageConflict>(Ct))!;
        conflict.Code.Should().Be("page-referenced");
        conflict.TotalMenus.Should().Be(1);
        conflict.Menus.Should().ContainSingle().Which.Name.Should().Be("main");
        (await ListedAsync(client, pageId)).Kind.Should().Be(PageKind.Page);
    }

    [Fact]
    public async Task ConvertToFolder_WithAStalePublicationState_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);

        var response = await client.PostAsJsonAsync($"/pages/{pageId}/convert-to-folder", new PagePublicationRequest(page.PageVersionId, false), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<UnpublishPageConflict>(Ct))!.Code.Should().Be("publication-changed");
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ConvertToFolder_ForAFolder_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await client.PostAsJsonAsync($"/pages/{folderId}/convert-to-folder", new PagePublicationRequest(null, false), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("This page is a folder already.");
    }

    [Fact]
    public async Task ConvertToFolder_ForAMissingOrArchivedPage_ReturnsNotFound()
    {
        var client = fixture.CreateClient();
        var archived = await fixture.Data.AddPageAsync("archived", archivedAt: DateTimeOffset.UtcNow, cancellationToken: Ct);

        var missing = await client.PostAsJsonAsync($"/pages/{Guid.NewGuid()}/convert-to-folder", new PagePublicationRequest(null, false), Ct);
        var archivedResponse = await client.PostAsJsonAsync($"/pages/{archived.Id}/convert-to-folder", new PagePublicationRequest(null, false), Ct);

        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        archivedResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ConvertToFolderAsync_ForEachOutcome_AnswersAsTheEndpointDoes()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        fixture.Changes.Clear();
        await using var scope = fixture.Services.CreateAsyncScope();
        var pages = scope.ServiceProvider.GetRequiredService<IPageService>();

        var stale = await pages.ConvertToFolderAsync(pageId, page.PageVersionId, expectedIsPublished: false, Ct);
        var converted = await pages.ConvertToFolderAsync(pageId, page.PageVersionId, expectedIsPublished: true, Ct);
        var again = await pages.ConvertToFolderAsync(pageId, null, expectedIsPublished: false, Ct);
        var missing = await pages.ConvertToFolderAsync(Guid.NewGuid(), null, expectedIsPublished: false, Ct);

        stale.Should().BeOfType<ConvertToFolderConflict>().Which.Conflict.Code.Should().Be("publication-changed");
        converted.Should().Be(new ConvertedToFolder("/guides", WasPublished: true));
        again.Should().BeOfType<ConvertToFolderNotPage>();
        missing.Should().BeOfType<ConvertToFolderMissing>();
        await AssertFolderAsync(client, pageId);
        fixture.Changes.Changes.Should().Equal(CmsChange.Content);
    }

    [Fact]
    public async Task ConvertToPage_ForAFolderThatWasAPage_KeepsTheFirstVersionAsHistory()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var first = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        (await ConvertToFolderAsync(client, pageId)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await ConvertToPageAsync(client, pageId, []);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        page.PageVersionId.Should().NotBe(first.PageVersionId);
        page.CurrentPageVersionId.Should().Be(page.PageVersionId);
        page.IsPublished.Should().BeTrue();
        (await TestPageHelper.GetPageHistoryAsync(client, pageId, Ct)).Versions.Select(version => (version.PageVersionId, version.IsCurrent))
            .Should().Equal((page.PageVersionId, true), (first.PageVersionId, false));
        (await client.GetFromJsonAsync<GetPageResponse>(ByPath("/guides"), Ct))!.PageVersionId.Should().Be(page.PageVersionId);
    }

    [Fact]
    public async Task ConvertToFolder_ForAPageThatWasAFolder_KeepsItsVersionAsHistory()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId);
        var page = (await (await ConvertToPageAsync(client, folderId, [])).Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;

        var response = await ConvertToFolderAsync(client, folderId);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertFolderAsync(client, folderId);
        (await TestPageHelper.GetPageHistoryAsync(client, folderId, Ct)).Versions.Should().ContainSingle()
            .Which.PageVersionId.Should().Be(page.PageVersionId);
        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SetCurrentVersion_OfAFolderThatWasAPage_IsRefused()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        (await ConvertToFolderAsync(client, pageId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var scope = fixture.Services.CreateAsyncScope();
        var versions = scope.ServiceProvider.GetRequiredService<IPageVersionServices>();

        var response = await client.PutAsJsonAsync($"/pages/by-version/{page.PageVersionId}", new PagePublicationRequest(null, false), Ct);
        var inProcess = async () => await versions.SetCurrentPageVersionAsync(page.PageVersionId, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().ContainSingle().Which.Should().Contain($"POST /pages/{pageId}/convert-to-page");
        (await inProcess.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("IPageService.ConvertToPageAsync");
        (await TestPageHelper.GetPageHistoryAsync(client, pageId, Ct)).Versions.Should().ContainSingle().Which.IsCurrent.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateForPublicationAsync_OfAFolderVersion_ReportsTheFolder()
    {
        var client = fixture.CreateClient();
        var pageId = await CreatePageAsync(client, "guides");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        (await ConvertToFolderAsync(client, pageId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var scope = fixture.Services.CreateAsyncScope();

        var errors = await scope.ServiceProvider.GetRequiredService<IPageVersionServices>().ValidateForPublicationAsync(page.PageVersionId, Ct);

        errors.Should().Equal("Page '/guides' is a folder, which is never published. Convert it to a page first.");
    }

    [Fact]
    public async Task Publish_AVersionLinkingToAPageSinceTurnedIntoAFolder_ReportsTheFolder()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var targetId = await CreatePageAsync(client, "guides");
        var draftId = await CreatePageAsync(client, "linking", publish: false, blocks: [new CreatePageBlock(blockTypeId, LinkTo(targetId))]);
        (await ConvertToFolderAsync(client, targetId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var draft = await TestPageHelper.GetPageAsync(client, draftId, latest: true, Ct);

        var response = await client.PostAsJsonAsync($"/pages/{draftId}/publish", new PagePublicationRequest(draft.PageVersionId, false), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("Linked page '/guides' is a folder. Link to a page instead.");
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static async Task<HttpResponseMessage> ConvertToPageAsync(HttpClient client, Guid folderId, IReadOnlyList<CreatePageBlock> blocks, bool publish = true) =>
        await client.PostAsJsonAsync(
            $"/pages/{folderId}/convert-to-page",
            new ConvertToPageRequest(blocks, await VersionAsync(client, folderId), Seo, publish),
            Ct);

    // As an editor who has just read the page converts it.
    private static async Task<HttpResponseMessage> ConvertToFolderAsync(HttpClient client, Guid pageId)
    {
        var page = await TestPageHelper.GetPageAsync(client, pageId, latest: true, Ct);
        return await client.PostAsJsonAsync($"/pages/{pageId}/convert-to-folder", new PagePublicationRequest(page.CurrentPageVersionId, page.IsPublished), Ct);
    }

    private async Task<Guid> BlockTypeAsync() =>
        await fixture.Data.AddBlockTypeAsync($"content-{Guid.NewGuid():N}", cancellationToken: Ct);

    private async Task<Guid> MenuActionAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CmsEngineDbContext>();
        var action = new MenuActionTypeEntity { Name = "page-link", JsonSchema = "{}" };
        ctx.MenuActionTypes.Add(action);
        await ctx.SaveChangesAsync(Ct);
        return action.Id;
    }
}
