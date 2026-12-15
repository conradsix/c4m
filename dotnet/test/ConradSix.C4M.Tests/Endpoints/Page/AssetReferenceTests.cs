namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Endpoints.Page;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

[Collection(C4MAppCollection.Name)]
public sealed class AssetReferenceTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetPageByPath_AssetRefs_ReturnsTheFilesInTheBlocksOrder()
    {
        var video = new CmsAsset(Guid.NewGuid(), "https://files.example.com/tour.mp4", "video/mp4")
        {
            FileName = "tour.mp4",
            Size = 52_428_800,
            Width = 1920,
            Height = 1080,
            AltText = "A walk round the villa",
            Title = "Villa tour",
            UploadedAt = new DateTimeOffset(2025, 3, 14, 9, 30, 0, TimeSpan.Zero),
        };
        fixture.Assets.Add(video);
        var brochure = fixture.Assets.AddAsset();
        var page = await this.CreatePageAsync(FilesJson(video.Id, brochure.Id, video.Id));

        using var response = await fixture.CreateClient().GetAsync(ByPath(page.PageDetails.Path), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var assets = json.RootElement.GetProperty("blocks")[0].GetProperty("assets");
        assets.GetArrayLength().Should().Be(3);
        assets[0].GetProperty("id").GetGuid().Should().Be(video.Id);
        assets[0].GetProperty("url").GetString().Should().Be(video.Url);
        assets[0].GetProperty("contentType").GetString().Should().Be("video/mp4");
        assets[0].GetProperty("fileName").GetString().Should().Be("tour.mp4");
        assets[0].GetProperty("size").GetInt64().Should().Be(52_428_800);
        assets[0].GetProperty("width").GetInt32().Should().Be(1920);
        assets[0].GetProperty("height").GetInt32().Should().Be(1080);
        assets[0].GetProperty("altText").GetString().Should().Be("A walk round the villa");
        assets[0].GetProperty("title").GetString().Should().Be("Villa tour");
        assets[0].GetProperty("uploadedAt").GetDateTimeOffset().Should().Be(video.UploadedAt);
        assets[1].GetProperty("id").GetGuid().Should().Be(brochure.Id);
        assets[1].GetProperty("contentType").GetString().Should().Be("application/pdf");
        assets[1].GetProperty("fileName").GetString().Should().Be("document.pdf");
        assets[1].GetProperty("width").ValueKind.Should().Be(JsonValueKind.Null);
        assets[1].GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null);
        assets[1].GetProperty("uploadedAt").ValueKind.Should().Be(JsonValueKind.Null);
        assets[2].GetProperty("id").GetGuid().Should().Be(video.Id);
    }

    [Fact]
    public async Task GetPage_UnresolvedAssetRef_IsLeftOutButStillReferenced()
    {
        var missing = Guid.NewGuid();
        var brochure = fixture.Assets.AddAsset();
        var page = await this.CreatePageAsync(FilesJson(missing, brochure.Id));

        var block = page.PageDetails.Blocks.Should().ContainSingle().Subject;

        block.Assets.Should().ContainSingle().Which.Id.Should().Be(brochure.Id);
        page.PageDetails.References.Should().Equal(
            new PageReferenceResponse(CmsReferenceKinds.Asset, missing),
            new PageReferenceResponse(CmsReferenceKinds.Asset, brochure.Id));
    }

    [Fact]
    public async Task GetPage_ImageAndAssetRefs_ResolveOnlyAsTheirOwnKind()
    {
        var image = fixture.Assets.Add(altText: "The pool");
        var plan = fixture.Assets.AddAsset("image/png", "floor-plan.png");
        var page = await this.CreatePageAsync($$"""
            {
              "photo": { "__typename": "image-ref", "id": "{{image.Id}}" },
              "planAsImage": { "__typename": "image-ref", "id": "{{plan.Id}}" },
              "photoAsFile": { "__typename": "asset-ref", "id": "{{image.Id}}" },
              "plan": { "__typename": "asset-ref", "id": "{{plan.Id}}" }
            }
            """);

        var block = page.PageDetails.Blocks.Should().ContainSingle().Subject;

        block.Images.Should().ContainSingle().Which.Id.Should().Be(image.Id);
        block.Assets.Should().ContainSingle().Which.Should().Be(new GetPageResponseBlockAsset(
            Id: plan.Id,
            Url: plan.Url,
            ContentType: "image/png",
            FileName: "floor-plan.png",
            Size: 1024,
            Width: null,
            Height: null,
            AltText: null,
            Title: null));
    }

    [Fact]
    public async Task GetPage_NoAssetRefs_ReturnsAnEmptyList()
    {
        var page = await this.CreatePageAsync(/*lang=json,strict*/ """{ "files": [] }""");

        using var response = await fixture.CreateClient().GetAsync(ByPath(page.PageDetails.Path), Ct);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        json.RootElement.GetProperty("blocks")[0].GetProperty("assets").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task GetCurrentAsync_AssetRefs_FindsTheFilesAPageUses()
    {
        var brochure = fixture.Assets.AddAsset();
        var price = fixture.Assets.AddAsset(fileName: "prices.pdf");
        var page = await this.CreatePageAsync(FilesJson(price.Id, brochure.Id, price.Id));
        await using var scope = fixture.Services.CreateAsyncScope();

        var files = await scope.ServiceProvider.GetRequiredService<IBlockReferenceQuery>()
            .GetCurrentAsync(CmsReferenceKinds.Asset, [page.Id], Ct);

        files[page.Id].Should().Equal(price.Id, brochure.Id);
    }

    [Fact]
    public async Task ResolveAssetsAsync_ResolverWithOnlyImages_ResolvesNoFiles()
    {
        IAssetResolver resolver = new ImagesOnlyResolver();

        var files = await resolver.ResolveAssetsAsync([Guid.NewGuid()], Ct);

        files.Should().BeEmpty();
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static string FilesJson(params Guid[] files) =>
        $$"""{ "files": [{{string.Join(", ", files.Select(file => $$"""{ "__typename": "asset-ref", "id": "{{file}}" }"""))}}] }""";

    private static string ByPath(string path) =>
        QueryHelpers.AddQueryString("/pages/by-path", new Dictionary<string, string?> { ["path"] = path });

    private async Task<TestPageResult> CreatePageAsync(string blockData)
    {
        var client = fixture.CreateClient();
        var blockType = await TestBlockTypeBuilder.Create()
            .WithName($"files-{Guid.NewGuid():N}")
            .WithJsonSchema(/*lang=json,strict*/ """{"type": "object"}""")
            .CreateAsync(client, Ct);
        return await TestCreatePageRequestBuilder.Create()
            .WithSlug($"files-{Guid.NewGuid():N}")
            .WithSingleBlock(blockType.Id, blockData)
            .CreateAsync(client, Ct);
    }

    private sealed class ImagesOnlyResolver : IAssetResolver
    {
        public Task<IReadOnlyDictionary<Guid, CmsImageAsset>> ResolveImagesAsync(
            IReadOnlyCollection<Guid> ids,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CmsImageAsset>>(new Dictionary<Guid, CmsImageAsset>());
    }
}
