namespace ConradSix.C4M.Endpoints.Page;

using System.Diagnostics;

using ConradSix.C4M;
using ConradSix.C4M.Services;

using FastEndpoints;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
internal sealed class ConvertToFolder(IPageService pages, ILogger<ConvertToFolder> logger)
    : Endpoint<PagePublicationRequest>
{
    public override void Configure()
    {
        this.Post("/pages/{id}/convert-to-folder");
        this.Description(builder => builder
            .ProducesProblemFE(StatusCodes.Status400BadRequest)
            .Produces<UnpublishPageConflict>(StatusCodes.Status409Conflict));
        this.Summary(summary =>
        {
            summary.Summary = "Turns a page into a folder, unpublishing it while the pages beneath it stay published.";
            summary.Description = "The page keeps its versions as history, which /history and /pages/by-version still read, but none of them is Current. As /unpublish does, it's refused while the Current versions of published pages, or menus, link to the page; unlike /unpublish, published pages beneath it don't block, since a folder counts as their published ancestor.";
            summary.Response(StatusCodes.Status204NoContent, "The page is a folder.");
            summary.Response(StatusCodes.Status400BadRequest, "The page is a folder already.");
            summary.Response(StatusCodes.Status404NotFound, "The page was not found or is archived.");
            summary.Response<UnpublishPageConflict>(StatusCodes.Status409Conflict, "Published pages or menus link to the page, or its publication state or Current version changed.");
        });
    }

    public override async Task HandleAsync(PagePublicationRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid>("id");
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await pages.ConvertToFolderAsync(pageId, req.ExpectedCurrentPageVersionId, req.ExpectedIsPublished, ct);
            switch (result)
            {
                case ConvertedToFolder:
                    logger.ConvertToFolderEnd(pageId, stopwatch.ElapsedMilliseconds);
                    await this.Send.NoContentAsync(ct);
                    return;
                case ConvertToFolderMissing:
                    await this.Send.NotFoundAsync(ct);
                    return;
                case ConvertToFolderConflict conflict:
                    this.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
                    await this.HttpContext.Response.WriteAsJsonAsync(conflict.Conflict, ct);
                    return;
                case ConvertToFolderNotPage:
                    this.AddError("This page is a folder already.");
                    break;
            }

            await this.Send.ErrorsAsync(cancellation: ct);
        }
        catch (Exception ex)
        {
            logger.EndpointError(ex, nameof(ConvertToFolder));
            throw;
        }
    }
}
