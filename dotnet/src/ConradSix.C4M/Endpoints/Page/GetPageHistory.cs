#pragma warning disable SA1402 // File may only contain a single type
namespace ConradSix.C4M.Endpoints.Page;

using ConradSix.C4M;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

using FastEndpoints;

using Microsoft.AspNetCore.Http;

[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Read)]
internal class GetPageHistory(IPageQueryService pageQueryService)
    : Endpoint<GetPageHistoryRequest, GetPageHistoryResponse>
{
    public override void Configure()
    {
        this.Get("/pages/{id}/history");
        this.Description(x => x.ProducesProblemFE(StatusCodes.Status404NotFound));
        this.Summary(s =>
        {
            s.Summary = "Gets page version history by page ID.";
            s.Description = "Retrieves the complete version history for a specific page, including high-level change summaries, who saved each version, and every publication and unpublication with who made it. Changes made before the engine recorded authors, or through a host that gives none, have no author.";
            s.Response<GetPageHistoryResponse>(StatusCodes.Status200OK, "Page history was successfully retrieved.");
            s.Response(StatusCodes.Status404NotFound, "The page was not found.");
        });
    }

    public override async Task HandleAsync(GetPageHistoryRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid?>("id");
        if (pageId == null)
        {
            await this.Send.NotFoundAsync(ct);
            return;
        }

        var response = await pageQueryService.GetPageHistoryAsync(pageId.Value, ct, req.IncludeArchived);

        if (response == null)
        {
            await this.Send.NotFoundAsync(ct);
            return;
        }

        await this.Send.OkAsync(response, ct);
    }
}

public sealed record GetPageHistoryRequest(bool IncludeArchived = false);

public sealed record GetPageHistoryResponse(
    IReadOnlyList<GetPageHistoryResponseItem> Versions,
    PageHistoryMetadata? Page = null)
{
    // Every change to what the page delivers, newest first: each version that went live and each time it was taken
    // offline. Pages published before the engine recorded publications have none from then.
    public IReadOnlyList<PageHistoryPublication> Publications { get; init; } = [];
}

// A version went live, or the page was taken offline, and who did it.
public sealed record PageHistoryPublication(
    PagePublicationKind Kind,
    Guid? PageVersionId,
    DateTimeOffset CreatedAt,
    CmsActor? Actor);

public sealed record PageHistoryMetadata(
    Guid PageId,
    Guid? ParentId,
    string Slug,
    string Path,
    Guid? NavigationMenuId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ArchivedAt,
    string? NavigationMenuName = null);

public sealed record GetPageHistoryResponseItem(
    Guid PageVersionId,
    bool IsCurrent,
    PageVersionChangeSummary ChangeSummary,
    DateTimeOffset CreatedAt)
{
    // Who saved the version, if the host said.
    public CmsActor? CreatedBy { get; init; }
}
