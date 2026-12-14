namespace ConradSix.C4M.Tests.Endpoints.Page;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M.Endpoints.Page;

// Each block on a page has an instance id of its own. A request that gives two blocks one id, or an empty one, is a bad
// request, whether the client chose the ids or the engine derived them.
[Collection(C4MAppCollection.Name)]
public sealed class BlockInstanceIdTests(C4MAppFixture fixture) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatePage_WithBlocksSharingAnInstanceId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var instanceId = Guid.NewGuid();

        var response = await TestCreatePageRequestBuilder.Create()
            .WithSlug("shared-instance")
            .WithMultipleBlocks(
                new CreatePageBlock(blockTypeId, Text("One"), instanceId),
                new CreatePageBlock(blockTypeId, Text("Two"), instanceId))
            .CreateExpectingAsync(client, HttpStatusCode.BadRequest, Ct);

        await TestPageHelper.AssertValidationErrorFieldAsync(response, "blocks[1].instanceId");
    }

    [Fact]
    public async Task CreatePage_WithAnEmptyInstanceId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);

        var response = await TestCreatePageRequestBuilder.Create()
            .WithSlug("empty-instance")
            .WithMultipleBlocks(new CreatePageBlock(blockTypeId, Text("One"), Guid.Empty))
            .CreateExpectingAsync(client, HttpStatusCode.BadRequest, Ct);

        await TestPageHelper.AssertValidationErrorFieldAsync(response, "blocks[0].instanceId");
    }

    [Fact]
    public async Task CreatePage_WithBlocksSharingAnImageSlot_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var slot = Guid.NewGuid();

        // Neither block gives an instance id, so each takes its image slot's, which they share.
        var response = await TestCreatePageRequestBuilder.Create()
            .WithSlug("shared-slot")
            .WithMultipleBlocks(
                new CreatePageBlock(blockTypeId, InSlot("One", slot)),
                new CreatePageBlock(blockTypeId, InSlot("Two", slot)))
            .CreateExpectingAsync(client, HttpStatusCode.BadRequest, Ct);

        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Block 2's instanceId is empty or belongs to another block on the page");
    }

    [Fact]
    public async Task UpdatePage_WithNewBlocksSharingAnInstanceId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var page = await PageAsync(client, blockTypeId, Guid.NewGuid());
        var instanceId = Guid.NewGuid();

        var response = await client.PutAsJsonAsync(
            $"/pages/{page.PageId}",
            new UpdatePageRequest(
                page.PageVersionId,
                [new UpdatePageNewBlock(blockTypeId, 0, Text("One"), instanceId), new UpdatePageNewBlock(blockTypeId, 1, Text("Two"), instanceId)],
                []),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "newBlocks[1].instanceId");
    }

    [Fact]
    public async Task UpdatePage_WithAnEmptyInstanceId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var page = await PageAsync(client, blockTypeId, Guid.NewGuid());

        var response = await client.PutAsJsonAsync(
            $"/pages/{page.PageId}",
            new UpdatePageRequest(page.PageVersionId, [new UpdatePageNewBlock(blockTypeId, 0, Text("One"), Guid.Empty)], []),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await TestPageHelper.AssertValidationErrorFieldAsync(response, "newBlocks[0].instanceId");
    }

    [Fact]
    public async Task UpdatePage_WithANewBlockTakingAReusedBlocksInstanceId_ReturnsBadRequest()
    {
        var client = fixture.CreateClient();
        var blockTypeId = await BlockTypeAsync(client);
        var instanceId = Guid.NewGuid();
        var page = await PageAsync(client, blockTypeId, instanceId);

        var response = await client.PutAsJsonAsync(
            $"/pages/{page.PageId}",
            new UpdatePageRequest(
                page.PageVersionId,
                [new UpdatePageNewBlock(blockTypeId, 1, Text("Two"), instanceId)],
                [new UpdatePageExistingBlock(page.Blocks[0].Id, 0)]),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Block 2's instanceId is empty or belongs to another block on the page");
        (await TestPageHelper.GetPageHistoryAsync(client, page.PageId, Ct)).Versions.Should().ContainSingle();
    }

    public async ValueTask DisposeAsync() => await fixture.TearDownTestAsync();

    private static string Text(string text) => TestBlockTypeBuilder.GenerateTextBlockJson(text);

    private static string InSlot(string text, Guid imageSlotId) => JsonSerializer.Serialize(new { text, imageSlotId });

    private static async Task<GetPageResponse> PageAsync(HttpClient client, Guid blockTypeId, Guid instanceId) =>
        (await TestCreatePageRequestBuilder.Create()
            .WithSlug($"page-{Guid.NewGuid():N}")
            .WithMultipleBlocks(new CreatePageBlock(blockTypeId, Text("One"), instanceId))
            .CreateAsync(client, Ct)).PageDetails;

    private static async Task<Guid> BlockTypeAsync(HttpClient client) =>
        (await TestBlockTypeBuilder.CreateTextBlock($"text-{Guid.NewGuid():N}").CreateAsync(client, Ct)).Id;
}
