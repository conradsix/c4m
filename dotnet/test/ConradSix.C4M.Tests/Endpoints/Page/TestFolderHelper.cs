namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;

using Microsoft.AspNetCore.WebUtilities;

// Requests the folder tests share. A folder's version token comes from GET /pages, which lists folders with pages.
public static class TestFolderHelper
{
    public static readonly PageSeoRequest Seo = new("Guides", "Everything about the guides.", null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Guid> CreateFolderAsync(HttpClient client, string slug, Guid? parentId = null, Guid? navigationMenuId = null)
    {
        var response = await client.PostAsJsonAsync("/pages/folders", new CreateFolderRequest(parentId, slug, navigationMenuId), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreatePageResponse>(Ct))!.Id;
    }

    // A page with the SEO publishing needs, published unless asked otherwise.
    public static async Task<Guid> CreatePageAsync(
        HttpClient client,
        string slug,
        Guid? parentId = null,
        bool publish = true,
        IReadOnlyList<CreatePageBlock>? blocks = null)
    {
        var response = await client.PostAsJsonAsync("/pages", PageRequest(slug, parentId, publish, blocks), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreatePageResponse>(Ct))!.Id;
    }

    public static CreatePageRequest PageRequest(string slug, Guid? parentId = null, bool publish = true, IReadOnlyList<CreatePageBlock>? blocks = null) =>
        new(parentId, slug, blocks ?? [], new PageSeoRequest(slug, "Description", null), publish);

    public static async Task<ListPagesResponse> ListAsync(HttpClient client, Dictionary<string, string?>? query = null)
    {
        var response = await client.GetAsync(QueryHelpers.AddQueryString("/pages", query ?? []), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ListPagesResponse>(Ct))!;
    }

    // How GET /pages lists the page or folder, archived or not.
    public static async Task<ListPagesResponseItem> ListedAsync(HttpClient client, Guid pageId) =>
        (await ListAsync(client, new() { ["status"] = nameof(ListPagesStatus.All), ["limit"] = "100" })).Pages.Single(page => page.PageId == pageId);

    public static async Task<uint> VersionAsync(HttpClient client, Guid pageId) => (await ListedAsync(client, pageId)).Version;

    public static async Task AssertFolderAsync(HttpClient client, Guid pageId)
    {
        var folder = await ListedAsync(client, pageId);
        folder.Kind.Should().Be(PageKind.Folder);
        folder.IsPublished.Should().BeFalse();
        folder.CurrentPageVersionId.Should().BeNull();
        (await client.GetAsync($"/pages/{pageId}?latest=true", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    public static string ByPath(string path) => QueryHelpers.AddQueryString("/pages/by-path", "path", path);

    // Block data that links to the page.
    public static string LinkTo(Guid pageId) => JsonSerializer.Serialize(new { link = new { __typename = "page-ref", id = pageId } });

    // The messages of an error response, unescaped.
    public static async Task<IReadOnlyList<string>> ErrorsAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return [.. document.RootElement.GetProperty("errors").EnumerateObject()
            .SelectMany(field => field.Value.EnumerateArray())
            .Select(error => error.GetString()!),];
    }
}
