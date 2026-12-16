namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Model;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

// A page's metadata is the host's: a JSON object kept with the page, not its versions, that editors see and filter by
// and delivery never shows.
[Collection(C4MAppCollection.Name)]
public sealed class PageMetadataTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private const string Source = /*lang=json,strict*/ """{"source":{"system":"legacy-cms","id":42}}""";

    private const string EmptyPadding = /*lang=json,strict*/ """{"padding":""}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatePage_WithMetadata_SavesItWithThePage()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);

        var pageId = await CreatePageAsync(client, blockTypeId, "with-metadata", Source);

        var page = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        JsonSerializer.Serialize(page.Metadata).Should().BeJsonEqual(Source);
        (await TestPageHelper.GetPageHistoryAsync(client, pageId, Ct)).Versions.Should().ContainSingle();
    }

    [Fact]
    public async Task CreatePage_WithoutMetadata_SavesAnEmptyObject()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);

        var pageId = await CreatePageAsync(client, blockTypeId, "without-metadata", metadata: null);

        JsonSerializer.Serialize((await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata).Should().Be("{}");
        (await ListAsync(client, [])).Pages.Should().ContainSingle()
            .Which.Metadata.Should().BeEmpty();
    }

    [Fact]
    public async Task CmsPageReader_ReadsEachPagesMetadata()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var withMetadata = await CreatePageAsync(client, blockTypeId, "read-with-metadata", Source);
        var without = await CreatePageAsync(client, blockTypeId, "read-without-metadata", metadata: null);
        await using var scope = fixture.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICmsPageReader>();

        var page = await reader.GetPageAsync(withMetadata, Ct);
        var pages = await reader.GetPagesAsync([withMetadata, without], Ct);
        var listed = await reader.ListPagesAsync(publishedOnly: false, Ct);

        JsonSerializer.Serialize(page!.Metadata).Should().BeJsonEqual(Source);
        JsonSerializer.Serialize(pages[withMetadata].Metadata).Should().BeJsonEqual(Source);
        pages[without].Metadata.Should().BeEmpty();
        JsonSerializer.Serialize(listed.Single(listedPage => listedPage.Id == withMetadata).Metadata).Should().BeJsonEqual(Source);
        listed.Single(listedPage => listedPage.Id == without).Metadata.Should().BeEmpty();
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("\"legacy-cms\"")]
    [InlineData("42")]
    public async Task CreatePage_WithMetadataThatIsNotAnObject_ReturnsBadRequest(string metadata)
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var body = $$"""{"parentId":null,"slug":"not-an-object","blocks":[{"blockTypeId":"{{blockTypeId}}","blockData":"{\"text\":\"Copy\"}"}],"seo":{"title":"Title","description":"Description"},"metadata":{{metadata}}}""";

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/pages", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
        (await ListAsync(client, [])).Total.Should().Be(0);
    }

    [Fact]
    public async Task CreatePage_WithMetadataOf8KB_SavesIt()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);

        var pageId = await CreatePageAsync(client, blockTypeId, "at-the-limit", OfBytes(PageMetadataJson.MaxBytes));

        (await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata.Should().ContainKey("padding");
    }

    [Fact]
    public async Task CreatePage_WithMetadataOver8KB_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);

        var response = await client.PostAsJsonAsync(
            "/pages",
            CreateRequest(blockTypeId, "over-the-limit", OfBytes(PageMetadataJson.MaxBytes + 1)),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
        (await ListAsync(client, [])).Total.Should().Be(0);
    }

    [Fact]
    public async Task CreatePageAsync_WithMetadataOver8KB_IsInvalid()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var pages = scope.ServiceProvider.GetRequiredService<IPageService>();
        var blockTypeId = await BlockTypeAsync(fixture.CreateClient());

        var result = await pages.CreatePageAsync(
            new NewPage(null, null, null, "service-over-the-limit", [new PageBlock(null, blockTypeId, /*lang=json,strict*/ """{"text":"Copy"}""")], PageVersionMetadata.Empty, Publish: false)
            {
                PageMetadata = Metadata(OfBytes(PageMetadataJson.MaxBytes + 1)),
            },
            Ct);

        result.Should().BeOfType<CreatePageInvalid>().Which.Errors.Should().Equal(PageMetadataJson.TooLarge);
    }

    [Fact]
    public async Task UpdatePageMetadata_ReplacesItWithoutSavingAVersionOrReportingAChange()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "replaced", Source);
        var before = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        fixture.Changes.Clear();

        var response = await client.PutAsJsonAsync(
            $"/pages/{pageId}/metadata",
            new UpdatePageMetadataRequest(Metadata(/*lang=json,strict*/ """{"owner":"editorial"}"""), before.Version),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await response.Content.ReadFromJsonAsync<GetPageResponse>(Ct);
        updated!.Version.Should().NotBe(before.Version);
        updated.PageVersionId.Should().Be(before.PageVersionId);
        JsonSerializer.Serialize(updated.Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"owner":"editorial"}""");
        JsonSerializer.Serialize((await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"owner":"editorial"}""");
        (await TestPageHelper.GetPageHistoryAsync(client, pageId, Ct)).Versions.Should().ContainSingle();
        fixture.Changes.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdatePageMetadata_WithAStaleVersion_ReturnsConflict()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "contested", Source);
        var stale = (await TestPageHelper.GetPageAsync(client, pageId, Ct)).Version;
        var first = await client.PutAsJsonAsync($"/pages/{pageId}/metadata", new UpdatePageMetadataRequest(Metadata(/*lang=json,strict*/ """{"owner":"first"}"""), stale), Ct);
        var current = (await first.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!.Version;

        var response = await client.PutAsJsonAsync($"/pages/{pageId}/metadata", new UpdatePageMetadataRequest(Metadata(/*lang=json,strict*/ """{"owner":"second"}"""), stale), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = await response.Content.ReadFromJsonAsync<ConflictResponse>(Ct);
        conflict!.Id.Should().Be(pageId);
        conflict.Version.Should().Be(current);
        JsonSerializer.Serialize((await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"owner":"first"}""");
    }

    [Fact]
    public async Task UpdatePageMetadata_AfterADetailsChange_NeedsTheNewVersion()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "moved", Source);
        var before = await TestPageHelper.GetPageAsync(client, pageId, Ct);
        var details = await TestUpdatePageDetailsRequestBuilder.Create()
            .WithSlug("moved-again")
            .WithVersion(before.Version)
            .UpdateExpectingAsync(client, pageId, HttpStatusCode.OK, Ct);
        var afterDetails = (await details.Content.ReadFromJsonAsync<GetPageResponse>(Ct))!.Version;

        (await client.PutAsJsonAsync($"/pages/{pageId}/metadata", new UpdatePageMetadataRequest(Metadata("{}"), before.Version), Ct))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.PutAsJsonAsync($"/pages/{pageId}/metadata", new UpdatePageMetadataRequest(Metadata("{}"), afterDetails), Ct))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdatePageMetadata_WithMetadataOver8KB_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "too-much", Source);
        var version = (await TestPageHelper.GetPageAsync(client, pageId, Ct)).Version;

        var response = await client.PutAsJsonAsync(
            $"/pages/{pageId}/metadata",
            new UpdatePageMetadataRequest(Metadata(OfBytes(PageMetadataJson.MaxBytes + 1)), version),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
        JsonSerializer.Serialize((await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata).Should().BeJsonEqual(Source);
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("\"legacy-cms\"")]
    [InlineData("null")]
    public async Task UpdatePageMetadata_WithMetadataThatIsNotAnObject_ReturnsBadRequest(string metadata)
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "not-replaced", Source);
        var version = (await TestPageHelper.GetPageAsync(client, pageId, Ct)).Version;

        using var content = new StringContent($$"""{"metadata":{{metadata}},"version":{{version}}}""", Encoding.UTF8, "application/json");
        var response = await client.PutAsync($"/pages/{pageId}/metadata", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
        JsonSerializer.Serialize((await TestPageHelper.GetPageAsync(client, pageId, Ct)).Metadata).Should().BeJsonEqual(Source);
    }

    [Fact]
    public async Task UpdatePageMetadata_ForAPageThatDoesNotExist_ReturnsNotFound()
    {
        var client = fixture.CreateClient();

        var response = await client.PutAsJsonAsync($"/pages/{Guid.NewGuid()}/metadata", new UpdatePageMetadataRequest(Metadata(Source), 1), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListPages_WithAMetadataFilter_ListsThePagesContainingIt()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var first = await CreatePageAsync(client, blockTypeId, "first", /*lang=json,strict*/ """{"source":{"system":"legacy-cms","id":1},"tags":["a","b"]}""");
        var second = await CreatePageAsync(client, blockTypeId, "second", /*lang=json,strict*/ """{"source":{"system":"legacy-cms","id":2}}""");
        await CreatePageAsync(client, blockTypeId, "other-system", /*lang=json,strict*/ """{"source":{"system":"other","id":1}}""");
        await CreatePageAsync(client, blockTypeId, "no-metadata", metadata: null);

        var bySystem = await ListAsync(client, new Dictionary<string, string?> { ["metadata"] = /*lang=json,strict*/ """{"source":{"system":"legacy-cms"}}""" });
        var byId = await ListAsync(client, new Dictionary<string, string?> { ["metadata"] = /*lang=json,strict*/ """{"source":{"id":2}}""" });
        var byTag = await ListAsync(client, new Dictionary<string, string?> { ["metadata"] = /*lang=json,strict*/ """{"tags":["b"]}""" });
        var everything = await ListAsync(client, new Dictionary<string, string?> { ["metadata"] = "{}" });

        bySystem.Pages.Select(page => page.PageId).Should().Equal(first, second);
        bySystem.Total.Should().Be(2);
        JsonSerializer.Serialize(bySystem.Pages[1].Metadata).Should().BeJsonEqual(/*lang=json,strict*/ """{"source":{"system":"legacy-cms","id":2}}""");
        byId.Pages.Select(page => page.PageId).Should().Equal(second);
        byTag.Pages.Select(page => page.PageId).Should().Equal(first);
        everything.Total.Should().Be(4);
    }

    [Fact]
    public async Task ListPages_WithAMetadataFilterAndOtherFilters_PagesThroughThePagesMatchingAll()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var events = new List<Guid>();
        foreach (var slug in new[] { "event-1", "event-2", "event-3", "event-4" })
        {
            events.Add(await CreatePageAsync(client, blockTypeId, slug, /*lang=json,strict*/ """{"source":{"type":"event"}}"""));
        }

        await CreatePageAsync(client, blockTypeId, "news-1", /*lang=json,strict*/ """{"source":{"type":"event"}}""");
        await CreatePageAsync(client, blockTypeId, "event-5", /*lang=json,strict*/ """{"source":{"type":"news"}}""");
        await CreatePageAsync(client, blockTypeId, "event-6", metadata: null);
        var query = new Dictionary<string, string?>
        {
            ["metadata"] = /*lang=json,strict*/ """{"source":{"type":"event"}}""",
            ["slugFilter"] = "event-",
            ["slugFilterType"] = nameof(ListPagesStringFilterType.StartsWith),
            ["sort"] = nameof(ListPagesSort.SlugAsc),
            ["limit"] = "3",
        };

        var firstPage = await ListAsync(client, query);
        var secondPage = await ListAsync(client, new Dictionary<string, string?>(query) { ["offset"] = "3" });
        var byLinks = await ListAsync(client, new Dictionary<string, string?>(query) { ["sort"] = nameof(ListPagesSort.LinksInDesc), ["limit"] = "10" });

        firstPage.Total.Should().Be(4);
        firstPage.Pages.Select(page => page.PageId).Should().Equal(events.Take(3));
        firstPage.NextOffset.Should().Be(3);
        secondPage.Total.Should().Be(4);
        secondPage.Pages.Select(page => page.PageId).Should().Equal(events.Skip(3));
        secondPage.NextOffset.Should().BeNull();
        byLinks.Pages.Select(page => page.PageId).Should().BeEquivalentTo(events);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("\"event\"")]
    [InlineData("not json")]
    public async Task ListPages_WithAMetadataFilterThatIsNotAnObject_ReturnsBadRequest(string metadata)
    {
        var client = fixture.CreateClient();

        var response = await client.GetAsync(QueryHelpers.AddQueryString("/pages", "metadata", metadata), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "metadata");
    }

    [Fact]
    public async Task GetPageByPath_LeavesMetadataOut()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var pageId = await CreatePageAsync(client, blockTypeId, "delivered", Source);

        var delivered = await client.GetAsync(QueryHelpers.AddQueryString("/pages/by-path", "path", "/delivered"), Ct);
        var edited = await client.GetAsync($"/pages/{pageId}", Ct);

        delivered.StatusCode.Should().Be(HttpStatusCode.OK);
        using var delivery = JsonDocument.Parse(await delivered.Content.ReadAsStringAsync(Ct));
        delivery.RootElement.GetProperty("pageId").GetGuid().Should().Be(pageId);
        delivery.RootElement.TryGetProperty("metadata", out _).Should().BeFalse();
        using var editor = JsonDocument.Parse(await edited.Content.ReadAsStringAsync(Ct));
        editor.RootElement.GetProperty("metadata").GetRawText().Should().BeJsonEqual(Source);
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static Dictionary<string, JsonElement> Metadata(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    // A metadata object of exactly the given size as compact UTF-8 JSON.
    private static string OfBytes(int bytes) =>
        $$"""{"padding":"{{new string('x', bytes - EmptyPadding.Length)}}"}""";

    private static CreatePageRequest CreateRequest(Guid blockTypeId, string slug, string? metadata) =>
        new(
            ParentId: null,
            Slug: slug,
            Blocks: [new CreatePageBlock(blockTypeId, TestBlockTypeBuilder.GenerateTextBlockJson("Copy"))],
            Seo: new PageSeoRequest("Title", "Description", null))
        {
            Metadata = metadata is null ? null : Metadata(metadata),
        };

    private static async Task<Guid> CreatePageAsync(HttpClient client, Guid blockTypeId, string slug, string? metadata)
    {
        var response = await client.PostAsJsonAsync("/pages", CreateRequest(blockTypeId, slug, metadata), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreatePageResponse>(Ct))!.Id;
    }

    private static async Task<ListPagesResponse> ListAsync(HttpClient client, Dictionary<string, string?> query)
    {
        var response = await client.GetAsync(QueryHelpers.AddQueryString("/pages", query), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ListPagesResponse>(Ct))!;
    }

    private static async Task<Guid> BlockTypeAsync(HttpClient client) =>
        (await TestBlockTypeBuilder.CreateTextBlock($"text-{Guid.NewGuid():N}").CreateAsync(client, Ct)).Id;
}
