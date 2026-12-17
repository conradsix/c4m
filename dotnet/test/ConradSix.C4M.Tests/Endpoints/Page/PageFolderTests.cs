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

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using static ConradSix.C4M.Tests.Endpoints.Page.TestFolderHelper;

// A folder is a page of another kind: its slug is part of the paths beneath it and it counts as their published
// ancestor, but it has no content or publication state, it's never delivered and nothing may link to it.
[Collection(C4MAppCollection.Name)]
public sealed class PageFolderTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private const string EmptyPadding = /*lang=json,strict*/ """{"padding":""}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateFolder_AtTheTopLevel_ListsAFolderWithoutContent()
    {
        var client = fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(null, "guides"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().BeNull();
        var folderId = (await response.Content.ReadFromJsonAsync<CreatePageResponse>(Ct))!.Id;
        var folder = (await ListAsync(client)).Pages.Should().ContainSingle().Subject;
        folder.PageId.Should().Be(folderId);
        folder.Kind.Should().Be(PageKind.Folder);
        folder.Path.Should().Be("/guides");
        folder.IsPublished.Should().BeFalse();
        folder.CurrentPageVersionId.Should().BeNull();
        folder.LatestPageVersionId.Should().BeNull();
        folder.VersionCount.Should().Be(0);
        folder.Version.Should().NotBe(0u);
        folder.NavigationMenuId.Should().BeNull();
        folder.Metadata.Should().BeEmpty();
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateFolder_WithAMenuAndMetadata_SavesThemWithTheFolder()
    {
        var client = fixture.CreateClient();
        var menuId = await this.CreateMenuAsync();
        var request = new CreateFolderRequest(null, "guides", menuId) { Metadata = Metadata(/*lang=json,strict*/ """{"source":{"id":7}}""") };

        (await client.PostAsJsonAsync("/pages/folders", request, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        var folder = (await ListAsync(client)).Pages.Should().ContainSingle().Subject;
        folder.NavigationMenuId.Should().Be(menuId);
        JsonSerializer.Serialize(folder.Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"source":{"id":7}}""");
    }

    [Fact]
    public async Task CreateFolder_WithASlugTaken_ReturnsConflictAsAPageWithAFoldersSlugDoes()
    {
        var client = fixture.CreateClient();
        await CreatePageAsync(client, "guides");
        await CreateFolderAsync(client, "news");

        var folder = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(null, "guides"), Ct);
        var page = await client.PostAsJsonAsync("/pages", PageRequest("news"), Ct);

        folder.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await TestPageHelper.AssertValidationErrorFieldAsync(folder, "slug");
        page.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ListAsync(client)).Total.Should().Be(2);
    }

    [Fact]
    public async Task CreateFolder_BeneathAMissingOrArchivedParent_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var archived = await fixture.Data.AddFolderAsync("archived", archivedAt: DateTimeOffset.UtcNow, cancellationToken: Ct);

        var missing = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(Guid.NewGuid(), "guides"), Ct);
        var beneathArchived = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(archived.Id, "guides"), Ct);

        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(missing, "parentId");
        beneathArchived.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(beneathArchived, "parentId");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Guides")]
    [InlineData("two/segments")]
    public async Task CreateFolder_WithAnInvalidSlug_ReturnsBadRequest(string slug)
    {
        var response = await fixture.CreateClient().PostAsJsonAsync("/pages/folders", new CreateFolderRequest(null, slug), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "slug");
    }

    [Fact]
    public async Task CreateFolder_AtAReservedPath_ReturnsBadRequestAndSavesNothing()
    {
        var client = fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(null, C4MAppFixture.ReservedRootSegments[0]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "slug");
        (await ListAsync(client)).Total.Should().Be(0);
    }

    [Fact]
    public async Task CreateFolder_WithAMissingMenu_ReturnsBadRequest()
    {
        var response = await fixture.CreateClient().PostAsJsonAsync("/pages/folders", new CreateFolderRequest(null, "guides", Guid.NewGuid()), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "navigationMenuId");
    }

    [Fact]
    public async Task CreateFolder_WithMetadataOver8KB_ReturnsBadRequest()
    {
        var request = new CreateFolderRequest(null, "guides") { Metadata = Metadata(OfBytes(PageMetadataJson.MaxBytes + 1)) };

        var response = await fixture.CreateClient().PostAsJsonAsync("/pages/folders", request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
    }

    [Fact]
    public async Task CreateFolderAsync_WithAChosenId_ReplaysTheFolderButRefusesAnyOtherUseOfTheId()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var pages = scope.ServiceProvider.GetRequiredService<IPageService>();
        var folderId = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        await pages.CreatePageAsync(new NewPage(pageId, null, null, "about", [], PageVersionMetadata.Empty, Publish: false), Ct);

        var created = await pages.CreateFolderAsync(new NewFolder(folderId, null, null, "guides"), Ct);
        var replayed = await pages.CreateFolderAsync(new NewFolder(folderId, null, null, "guides"), Ct);
        var renamed = await pages.CreateFolderAsync(new NewFolder(folderId, null, null, "help"), Ct);
        var asAPage = await pages.CreatePageAsync(new NewPage(folderId, null, null, "guides", [], PageVersionMetadata.Empty, Publish: false), Ct);
        var overAPage = await pages.CreateFolderAsync(new NewFolder(pageId, null, null, "about"), Ct);
        var tooLarge = await pages.CreateFolderAsync(new NewFolder(null, null, null, "large") { PageMetadata = Metadata(OfBytes(PageMetadataJson.MaxBytes + 1)) }, Ct);

        created.Should().Be(new FolderCreated(folderId, "/guides", Replayed: false));
        replayed.Should().Be(new FolderCreated(folderId, "/guides", Replayed: true));
        renamed.Should().BeOfType<CreatePageIdTaken>();
        asAPage.Should().BeOfType<CreatePageIdTaken>();
        overAPage.Should().BeOfType<CreatePageIdTaken>();
        tooLarge.Should().BeOfType<CreatePageInvalid>().Which.Errors.Should().Equal(PageMetadataJson.TooLarge);
        (await ListAsync(fixture.CreateClient())).Total.Should().Be(2);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPage_ForAPublishedPageBeneathAFolder_ReturnsThePageButNeverTheFolder()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");

        var pageId = await CreatePageAsync(client, "first", folderId);

        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(ByPath("/guides"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetFromJsonAsync<ListPublishedPagesResponse>("/pages/published", Ct))!.Pages.Select(page => page.Path).Should().Equal("/guides/first");
        (await client.GetAsync($"/pages/{folderId}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/pages/{folderId}?latest=true", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var page = await client.GetFromJsonAsync<GetPageResponse>($"/pages/{pageId}?includeBreadcrumbs=true", Ct);
        page!.Breadcrumbs!.Select(crumb => (crumb.Path, crumb.Kind)).Should().Equal(("/guides", PageKind.Folder), ("/guides/first", PageKind.Page));
        fixture.Changes.Changes.Should().Equal(CmsChange.Page("/guides/first"));
    }

    [Fact]
    public async Task GetPageByPath_BeneathAFolder_InheritsTheFoldersMenu()
    {
        var client = fixture.CreateClient();
        var menuId = await this.CreateMenuAsync();
        var folderId = await CreateFolderAsync(client, "guides", navigationMenuId: menuId);
        await CreatePageAsync(client, "first", folderId);

        var delivered = await client.GetFromJsonAsync<GetPageResponse>(ByPath("/guides/first"), Ct);

        delivered!.NavigationMenuId.Should().BeNull();
        delivered.EffectiveNavigationMenuId.Should().Be(menuId);
    }

    [Fact]
    public async Task ListPages_WithAKind_ListsOnlyThatKind()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var pageId = await CreatePageAsync(client, "first", folderId);

        var folders = await ListAsync(client, new() { ["kind"] = nameof(PageKind.Folder) });
        var byNumber = await ListAsync(client, new() { ["kind"] = "1" });
        var pages = await ListAsync(client, new() { ["kind"] = nameof(PageKind.Page) });
        var both = await ListAsync(client);
        var unpublished = await ListAsync(client, new() { ["status"] = nameof(ListPagesStatus.Unpublished) });

        folders.Pages.Select(page => page.PageId).Should().Equal(folderId);
        byNumber.Pages.Select(page => page.PageId).Should().Equal([folderId], "the client sends an enum as its number");
        pages.Pages.Select(page => (page.PageId, page.Kind)).Should().Equal((pageId, PageKind.Page));
        both.Total.Should().Be(2);
        unpublished.Pages.Select(page => page.PageId).Should().Equal(folderId);
    }

    [Fact]
    public async Task CmsPageReader_ForAFolder_ReadsItsKindButNeverAsPublishedOrCurrent()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var pageId = await CreatePageAsync(client, "first", folderId);
        await using var scope = fixture.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICmsPageReader>();

        var all = await reader.ListPagesAsync(publishedOnly: false, Ct);
        var published = await reader.ListPagesAsync(publishedOnly: true, Ct);
        var folder = await reader.GetPageAsync(folderId, Ct);
        var current = await reader.GetCurrentVersionsAsync(null, Ct);

        all.Select(page => (page.Path, page.Kind)).Should().Equal(("/guides", PageKind.Folder), ("/guides/first", PageKind.Page));
        published.Select(page => page.Id).Should().Equal(pageId);
        folder!.Kind.Should().Be(PageKind.Folder);
        folder.IsPublished.Should().BeFalse();
        current.Keys.Should().Equal(pageId);
        (await reader.GetVersionHeadsAsync(folderId, Ct)).WorkingPageVersionId.Should().BeNull();
    }

    [Fact]
    public async Task CreatePage_BeneathAFolderInAnUnpublishedPage_IsPublishedOnlyOnceThatPageIs()
    {
        var client = fixture.CreateClient();
        var draftId = await CreatePageAsync(client, "draft", publish: false);
        var folderId = await CreateFolderAsync(client, "guides", draftId);

        var refused = await client.PostAsJsonAsync("/pages", PageRequest("first", folderId), Ct);
        var draft = await TestPageHelper.GetPageAsync(client, draftId, latest: true, Ct);
        (await client.PostAsJsonAsync($"/pages/{draftId}/publish", new PagePublicationRequest(draft.CurrentPageVersionId, false), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var published = await client.PostAsJsonAsync("/pages", PageRequest("first", folderId), Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(refused)).Should().Equal("Ancestor page '/draft' must be published first.");
        published.StatusCode.Should().Be(HttpStatusCode.Created);
        (await client.GetAsync(ByPath("/draft/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdatePageDetails_MovingAFolderWithPublishedPagesBeneath_NeedsPublishedAncestors()
    {
        var client = fixture.CreateClient();
        var draftId = await CreatePageAsync(client, "draft", publish: false);
        var liveId = await CreatePageAsync(client, "live");
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId);
        fixture.Changes.Clear();

        var refused = await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(draftId, "guides", await VersionAsync(client, folderId)), Ct);
        var moved = await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(liveId, "guides", await VersionAsync(client, folderId)), Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(refused)).Should().ContainSingle().Which.Should().EndWith("/draft.");
        moved.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.GetAsync(ByPath("/live/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        fixture.Changes.Changes.Should().Equal(CmsChange.Content);
    }

    [Fact]
    public async Task UpdatePageDetails_MovingAPublishedPageBeneathAFolder_MovesItsPath()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var pageId = await CreatePageAsync(client, "first");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        fixture.Changes.Clear();

        var response = await client.PutAsJsonAsync($"/pages/{pageId}/details", new UpdatePageDetailsRequest(folderId, "first", page.Version), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!.Path.Should().Be("/guides/first");
        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        fixture.Changes.Changes.Should().Equal(CmsChange.Content);
    }

    [Fact]
    public async Task ReparentChildren_BeneathAFolder_MovesPublishedPagesButNotBeneathAnUnpublishedPage()
    {
        var client = fixture.CreateClient();
        var sourceId = await CreatePageAsync(client, "old");
        await CreatePageAsync(client, "first", sourceId);
        var draftId = await CreatePageAsync(client, "draft", publish: false);
        var hiddenId = await CreateFolderAsync(client, "hidden", draftId);
        var folderId = await CreateFolderAsync(client, "guides");

        var refused = await client.PostAsJsonAsync($"/pages/{sourceId}/reparent-children", new ReparentPageChildrenRequest(hiddenId), Ct);
        var moved = await client.PostAsJsonAsync($"/pages/{sourceId}/reparent-children", new ReparentPageChildrenRequest(folderId), Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await refused.Content.ReadFromJsonAsync<PageLifecycleConflict>(Ct))!;
        conflict.Code.Should().Be("unpublished-ancestors");
        conflict.Pages.Select(page => page.Path).Should().Equal("/draft");
        moved.StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdatePageDetails_RenamingAFolderWithPublishedPagesBeneath_MovesThemAndReportsAContentChange()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId);
        fixture.Changes.Clear();

        var response = await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(null, "help", await VersionAsync(client, folderId)), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.GetAsync(ByPath("/help/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(ByPath("/guides/first"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        fixture.Changes.Changes.Should().Equal(CmsChange.Content);
    }

    [Fact]
    public async Task UpdatePageDetails_RenamingAFolderWithNothingPublishedBeneath_ReportsNothing()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        await CreatePageAsync(client, "first", folderId, publish: false);

        var response = await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(null, "help", await VersionAsync(client, folderId)), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ListAsync(client, new() { ["kind"] = nameof(PageKind.Page) })).Pages.Should().ContainSingle().Which.Path.Should().Be("/help/first");
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdatePageDetails_ForAFolderWithAStaleVersion_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var stale = await VersionAsync(client, folderId);
        (await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(null, "help", stale), Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await client.PutAsJsonAsync($"/pages/{folderId}/details", new UpdatePageDetailsRequest(null, "other", stale), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = (await response.Content.ReadFromJsonAsync<ConflictResponse>(Ct))!;
        conflict.Id.Should().Be(folderId);
        conflict.Version.Should().Be(await VersionAsync(client, folderId));
        (await ListedAsync(client, folderId)).Path.Should().Be("/help");
    }

    [Fact]
    public async Task UpdatePageMetadata_ForAFolder_ReplacesItWithoutAResponseBody()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var before = await VersionAsync(client, folderId);

        var response = await client.PutAsJsonAsync(
            $"/pages/{folderId}/metadata",
            new UpdatePageMetadataRequest(Metadata(/*lang=json,strict*/ """{"owner":"editorial"}"""), before),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var folder = await ListedAsync(client, folderId);
        JsonSerializer.Serialize(folder.Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"owner":"editorial"}""");
        folder.Version.Should().NotBe(before);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_ForAFolder_ReturnsBadRequestPointingToConvertToPage()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await client.PostAsJsonAsync($"/pages/{folderId}/publish", new PagePublicationRequest(null, false), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().ContainSingle().Which.Should().Contain($"POST /pages/{folderId}/convert-to-page");
        await AssertFolderAsync(client, folderId);
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdatePage_ForAFolder_ReturnsBadRequestPointingToConvertToPage()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var folderId = await CreateFolderAsync(client, "guides");

        var response = await client.PutAsJsonAsync(
            $"/pages/{folderId}",
            new UpdatePageRequest(Guid.NewGuid(), [new UpdatePageNewBlock(blockTypeId, 1, "{}")], [], Seo),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().ContainSingle().Which.Should().Contain($"POST /pages/{folderId}/convert-to-page");
        (await fixture.Data.CountVersionsAsync(folderId, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task CreatePageVersionAsync_ForAFolder_IsRefused()
    {
        var folder = await fixture.Data.AddFolderAsync("guides", cancellationToken: Ct);
        var blockTypeId = await this.BlockTypeAsync();
        await using var scope = fixture.Services.CreateAsyncScope();
        var versions = scope.ServiceProvider.GetRequiredService<IPageVersionServices>();
        PageBlock[] blocks = [new PageBlock(null, blockTypeId, "{}")];

        var unconditional = async () => await versions.CreatePageVersionAsync(folder.Id, blocks, Ct);
        var conditional = await versions.CreatePageVersionAsync(folder.Id, blocks, PageVersionMetadata.Empty, PageVersionWrite.Unconditional, Ct);

        (await unconditional.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("IPageService.ConvertToPageAsync");
        conditional.Should().BeOfType<PageVersionPageIsFolder>();
        (await fixture.Data.CountVersionsAsync(folder.Id, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task SavePage_WithALinkToAFolder_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await this.BlockTypeAsync();
        var folderId = await CreateFolderAsync(client, "guides");
        var pageId = await CreatePageAsync(client, "about");
        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);

        var created = await client.PostAsJsonAsync("/pages", PageRequest("linking", blocks: [new CreatePageBlock(blockTypeId, LinkTo(folderId))]), Ct);
        var updated = await client.PutAsJsonAsync(
            $"/pages/{pageId}",
            new UpdatePageRequest(page.PageVersionId, [new UpdatePageNewBlock(blockTypeId, 1, LinkTo(folderId))], []),
            Ct);

        created.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(created)).Should().Equal($"Linked page {folderId} is a folder.");
        updated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(updated)).Should().Equal($"Linked page {folderId} is a folder.");
        (await ListAsync(client)).Total.Should().Be(2);
        (await fixture.Data.CountVersionsAsync(pageId, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task CreateMenu_WithAnItemLinkingToAFolder_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var actionId = await this.MenuActionAsync();
        var item = new MenuItem("Guides", actionId, JsonSerializer.Serialize(new { pageRef = new { __typename = "page-ref", id = folderId } }), null);

        var response = await client.PostAsJsonAsync("/menus", new CreateMenuRequest("main", [item]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("Menu item 'Guides' references folder '/guides', which isn't a page. Choose a page or remove the item.");
    }

    [Fact]
    public async Task Archive_ForAFolder_RefusesItWithChildrenAndArchivesItWithout()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var pageId = await CreatePageAsync(client, "first", folderId, publish: false);

        var refused = await client.PostAsync($"/pages/{folderId}/archive", null, Ct);
        (await client.PostAsync($"/pages/{pageId}/archive", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var archived = await client.PostAsync($"/pages/{folderId}/archive", null, Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<PageLifecycleConflict>(Ct))!.Code.Should().Be("page-has-children");
        archived.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var listed = await ListAsync(client, new() { ["status"] = nameof(ListPagesStatus.Archived), ["kind"] = nameof(PageKind.Folder) });
        listed.Pages.Select(page => page.PageId).Should().Equal(folderId);
    }

    [Fact]
    public async Task Database_WithAPublishedFolderOrAnUnknownKind_RefusesTheRow()
    {
        var folder = await fixture.Data.AddFolderAsync("guides", cancellationToken: Ct);
        await using var scope = fixture.Services.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CmsEngineDbContext>();

        var publish = async () => await ctx.Database.ExecuteSqlAsync($"UPDATE cms.pages SET is_published = true WHERE id = {folder.Id}", Ct);
        var unknown = async () => await ctx.Database.ExecuteSqlAsync($"UPDATE cms.pages SET kind = 'section' WHERE id = {folder.Id}", Ct);

        (await publish.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ck_pages_folder_unpublished");
        (await unknown.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ck_pages_kind");
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static Dictionary<string, JsonElement> Metadata(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    // A metadata object of exactly the given size as compact UTF-8 JSON.
    private static string OfBytes(int bytes) =>
        $$"""{"padding":"{{new string('x', bytes - EmptyPadding.Length)}}"}""";

    private async Task<Guid> BlockTypeAsync() =>
        await fixture.Data.AddBlockTypeAsync($"content-{Guid.NewGuid():N}", cancellationToken: Ct);

    private async Task<Guid> CreateMenuAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CmsEngineDbContext>();
        var menu = new MenuEntity { Name = "guides-menu" };
        ctx.Menus.Add(menu);
        await ctx.SaveChangesAsync(Ct);
        return menu.Id;
    }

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
