namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Endpoints.Page;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using static ConradSix.C4M.Tests.Endpoints.Page.TestFolderHelper;

// An unsaved version of a page, shown as delivery would show it and checked as saving it would be, without saving it.
[Collection(C4MAppCollection.Name)]
public sealed class PreviewPageTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private const string QuoteV1Schema = /*lang=json,strict*/ """
        {
          "type": "object",
          "properties": {
            "__typename": { "type": "string", "const": "quote" },
            "__version": { "type": "number", "const": 1 },
            "text": { "type": "string", "minLength": 1 }
          },
          "required": ["__typename", "__version", "text"]
        }
        """;

    private const string QuoteV2Schema = /*lang=json,strict*/ """
        {
          "type": "object",
          "properties": {
            "__typename": { "type": "string", "const": "quote" },
            "__version": { "type": "number", "const": 2 },
            "text": { "type": "string", "minLength": 1 },
            "attribution": { "type": "string" }
          },
          "required": ["__typename", "__version", "text"]
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PreviewPage_UnsavedVersion_ShowsItAsDeliveryWouldWithoutSavingIt()
    {
        var client = fixture.CreateClient();
        var page = await this.CreatePageAsync("villa-guide");
        var photo = fixture.Assets.Add(altText: "The pool");
        var tour = fixture.Assets.AddAsset("video/mp4", "tour.mp4");
        var social = fixture.Assets.Add(altText: "The view");
        var linked = await this.CreatePageAsync("contact");
        var instanceId = Guid.NewGuid();
        fixture.Changes.Clear();

        var response = await client.PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest(
                [
                    new PreviewPageBlock(
                        $$"""
                        {
                          "photo": { "__typename": "image-ref", "id": "{{photo.Id}}" },
                          "tour": { "__typename": "asset-ref", "id": "{{tour.Id}}" },
                          "more": { "__typename": "page-ref", "id": "{{linked.Id}}" }
                        }
                        """,
                        BlockTypeId: page.PageDetails.Blocks[0].BlockTypeId,
                        InstanceId: instanceId),
                ],
                new PageSeoRequest(" Unsaved title ", "Unsaved description.", social.Id, Index: false)),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        preview.PageId.Should().Be(page.Id);
        preview.PageVersionId.Should().BeEmpty();
        preview.Path.Should().Be(page.PageDetails.Path);
        preview.Seo.Title.Should().Be("Unsaved title");
        preview.Seo.Description.Should().Be("Unsaved description.");
        preview.Seo.SocialImage!.Id.Should().Be(social.Id);
        preview.Seo.Index.Should().BeFalse();
        preview.CurrentPageVersionId.Should().Be(page.PageDetails.PageVersionId);
        preview.Metadata.Should().BeNull();
        var block = preview.Blocks.Should().ContainSingle().Subject;
        block.Id.Should().BeEmpty();
        block.InstanceId.Should().Be(instanceId);
        block.Images.Should().ContainSingle().Which.AltText.Should().Be("The pool");
        block.Assets.Should().ContainSingle().Which.FileName.Should().Be("tour.mp4");
        block.Pages.Should().ContainSingle().Which.Path.Should().Be(linked.PageDetails.Path);
        preview.References.Should().Equal(
            new PageReferenceResponse(CmsReferenceKinds.Page, linked.Id),
            new PageReferenceResponse(CmsReferenceKinds.Image, photo.Id),
            new PageReferenceResponse(CmsReferenceKinds.Asset, tour.Id));

        // Nothing was saved, and nothing changed for the site.
        (await TestPageHelper.GetPageHistoryAsync(client, page.Id, Ct)).Versions.Should().ContainSingle();
        fixture.Changes.Changes.Should().BeEmpty();
        await using var scope = fixture.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<CmsEngineDbContext>().PageBlocks.CountAsync(Ct)).Should().Be(2);
    }

    [Fact]
    public async Task PreviewPage_BlockNamedByItsData_IsTheRegisteredVersionItNames()
    {
        var client = fixture.CreateClient();
        await this.AddQuoteTypesAsync();
        var page = await this.CreatePageAsync("quotes");

        var response = await client.PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([
                new PreviewPageBlock(/*lang=json,strict*/ """{ "__typename": "quote", "__version": 2, "text": "Lovely", "attribution": "A guest" }"""),
                new PreviewPageBlock(/*lang=json,strict*/ """{ "__typename": "quote", "__version": 1, "text": "Older" }"""),
            ]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = (await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!;
        preview.Blocks.Select(block => (block.BlockName, block.BlockVersion)).Should().Equal(("quote", "2"), ("quote", "1"));
        preview.Blocks.Select(block => block.InstanceId).Should().OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
        JsonDocument.Parse(preview.Blocks[0].BlockData).RootElement.GetProperty("attribution").GetString().Should().Be("A guest");
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ """{ "__typename": "quote", "__version": 3, "text": "Newer" }""", "Block 1 is a quote block at version 3, which isn't registered.")]
    [InlineData(/*lang=json,strict*/ """{ "text": "Nameless" }""", "Block 1 needs a blockTypeId, or data that names its __typename and __version.")]
    [InlineData(/*lang=json,strict*/ """{ "__typename": "quote", "__version": "1", "text": "Quoted version" }""", "Block 1 needs a blockTypeId, or data that names its __typename and __version.")]
    [InlineData("not json", "Block 1 needs a blockTypeId, or data that names its __typename and __version.")]
    [InlineData(/*lang=json,strict*/ """{ "__typename": "quote", "__version": 1, "text": "" }""", "Block 1 (quote) doesn't match its schema: #/text StringTooShort.")]
    public async Task PreviewPage_BlockSavingWouldRefuse_IsRefusedWithTheSameReason(string blockData, string error)
    {
        await this.AddQuoteTypesAsync();
        var page = await this.CreatePageAsync("quotes");

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock(blockData)]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal(error);
    }

    [Fact]
    public async Task PreviewPage_UnknownBlockTypeId_IsRefused()
    {
        var page = await this.CreatePageAsync("about");

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock("{}", BlockTypeId: Guid.NewGuid())]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("Block 1 has a block type that doesn't exist.");
    }

    [Fact]
    public async Task PreviewPage_RetiredBlock_IsRefused()
    {
        var page = await this.CreatePageAsync("about");
        await using var scope = fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsEngineDbContext>();
        context.BlockTypes.Add(new BlockTypeEntity { Name = "retired-block", Version = 1, JsonSchema = "{}" });
        await context.SaveChangesAsync(Ct);

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock(/*lang=json,strict*/ """{ "__typename": "retired-block", "__version": 1 }""")]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("The retired-block block is retired. Remove it before saving.");
    }

    [Fact]
    public async Task PreviewPage_LinksToAFolderOrAMissingPage_AreRefused()
    {
        var client = fixture.CreateClient();
        var page = await this.CreatePageAsync("about");
        var folderId = await CreateFolderAsync(client, "guides");
        var missing = Guid.NewGuid();
        var typeId = page.PageDetails.Blocks[0].BlockTypeId;

        var toFolder = await client.PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock(PageRef(folderId), typeId)]),
            Ct);
        var toMissing = await client.PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock(PageRef(missing), typeId)]),
            Ct);

        (await ErrorsAsync(toFolder)).Should().Equal($"Linked page {folderId} is a folder.");
        (await ErrorsAsync(toMissing)).Should().Equal($"Linked page {missing} does not exist.");
    }

    [Fact]
    public async Task PreviewPage_RepeatedInstanceIds_AreRefused()
    {
        var page = await this.CreatePageAsync("about");
        var typeId = page.PageDetails.Blocks[0].BlockTypeId;
        var instanceId = Guid.NewGuid();

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock("{}", typeId, instanceId), new PreviewPageBlock("{}", typeId, instanceId)]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PreviewPage_BlocksSharingAnImageSlot_AreRefusedAsSavingWouldRefuseThem()
    {
        var page = await this.CreatePageAsync("about");
        var typeId = page.PageDetails.Blocks[0].BlockTypeId;
        var slot = $$"""{ "imageSlotId": "{{Guid.NewGuid()}}" }""";

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([new PreviewPageBlock("{}", typeId), new PreviewPageBlock(slot, typeId), new PreviewPageBlock(slot, typeId)]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).Should().Equal("Block 3's instanceId is empty or belongs to another block on the page; each block needs its own.");
    }

    [Fact]
    public async Task PreviewPage_FolderMissingOrArchivedPage_IsRefusedOrNotFound()
    {
        var client = fixture.CreateClient();
        var folderId = await CreateFolderAsync(client, "guides");
        var archived = await fixture.Data.AddPageAsync("old", archivedAt: DateTimeOffset.UtcNow, withVersion: true, cancellationToken: Ct);
        var request = new PreviewPageRequest([]);

        var folder = await client.PostAsJsonAsync($"/pages/{folderId}/preview", request, Ct);
        var missing = await client.PostAsJsonAsync($"/pages/{Guid.NewGuid()}/preview", request, Ct);
        var archivedResponse = await client.PostAsJsonAsync($"/pages/{archived.Id}/preview", request, Ct);

        folder.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        archivedResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PreviewPage_TooLongSeoTitle_IsRefused()
    {
        var page = await this.CreatePageAsync("about");

        var response = await fixture.CreateClient().PostAsJsonAsync(
            $"/pages/{page.Id}/preview",
            new PreviewPageRequest([], new PageSeoRequest(new string('t', PageVersionEntity.SeoTitleMaxLength + 1), null, null)),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static string PageRef(Guid pageId) => $$"""{ "more": { "__typename": "page-ref", "id": "{{pageId}}" } }""";

    private async Task AddQuoteTypesAsync()
    {
        var client = fixture.CreateClient();
        await TestBlockTypeBuilder.Create().WithName("quote").WithVersion(1).WithJsonSchema(QuoteV1Schema).CreateAsync(client, Ct);
        await TestBlockTypeBuilder.Create().WithName("quote").WithVersion(2).WithJsonSchema(QuoteV2Schema).CreateAsync(client, Ct);
    }

    private async Task<TestPageResult> CreatePageAsync(string slug)
    {
        var client = fixture.CreateClient();
        var blockType = await TestBlockTypeBuilder.Create()
            .WithName($"any-{Guid.NewGuid():N}")
            .WithJsonSchema(/*lang=json,strict*/ """{"type": "object"}""")
            .CreateAsync(client, Ct);
        return await TestCreatePageRequestBuilder.Create()
            .WithSlug(slug)
            .WithSingleBlock(blockType.Id, /*lang=json,strict*/ """{ "saved": true }""")
            .CreateAsync(client, Ct);
    }
}
