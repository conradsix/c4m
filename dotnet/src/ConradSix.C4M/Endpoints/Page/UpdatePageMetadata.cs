#pragma warning disable SA1402 // Endpoint contracts are kept with their endpoint.
namespace ConradSix.C4M.Endpoints.Page;

using System.Diagnostics;
using System.Text.Json;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Model;
using ConradSix.C4M.Services;

using FastEndpoints;

using FluentValidation;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

// Metadata belongs to the page, not its versions, and delivery never shows it: replacing it saves no version and tells
// the change handler nothing.
[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
internal sealed class UpdatePageMetadata(CmsEngineDbContext ctx, IPageQueryService pageQueryService, ILogger<UpdatePageMetadata> logger)
    : Endpoint<UpdatePageMetadataRequest, GetPageResponse>
{
    public override void Configure()
    {
        this.Put("/pages/{id}/metadata");
        this.Description(x => x.ProducesProblemFE(StatusCodes.Status404NotFound).Produces<ConflictResponse>(StatusCodes.Status409Conflict));
        this.Summary(s =>
        {
            s.Summary = "Replaces a page's metadata without creating a content version.";
            s.Description = "Metadata is the host's: a JSON object of at most 8 KB that the engine never interprets and delivery never returns. The response is the page's latest version, with its new version token. A folder has no versions, so the response for one is 204 No Content, and GET /pages lists its new version token.";
            s.Response<GetPageResponse>(StatusCodes.Status200OK, "The metadata was replaced.");
            s.Response(StatusCodes.Status204NoContent, "The folder's metadata was replaced.");
            s.Response(StatusCodes.Status400BadRequest, "The metadata isn't a JSON object of at most 8 KB.");
            s.Response(StatusCodes.Status404NotFound, "The page was not found or is archived.");
            s.Response<ConflictResponse>(StatusCodes.Status409Conflict, "The page has changed since the version given.");
            s.RequestParam(r => r.Metadata, "The page's new metadata, replacing all of the old.");
            s.RequestParam(r => r.Version, "The page's version token, from GetPageResponse.version or a ConflictResponse.");
        });
    }

    public override async Task HandleAsync(UpdatePageMetadataRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid>("id");
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var page = await ctx.Pages.SingleOrDefaultAsync(page => page.Id == pageId && page.ArchivedAt == null, ct);
            if (page is null)
            {
                await this.Send.NotFoundAsync(ct);
                return;
            }

            if (page.Version != req.Version)
            {
                await this.SendConflictAsync(page, ct);
                return;
            }

            // The validator has checked the size, and saving the same metadata still takes a new version token, as
            // details do.
            page.Metadata = PageMetadataJson.Serialize(req.Metadata)!;
            ctx.Entry(page).Property(p => p.Version).IsModified = true;
            try
            {
                await ctx.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                var current = await ctx.Pages.AsNoTracking().SingleOrDefaultAsync(current => current.Id == pageId && current.ArchivedAt == null, ct);
                if (current is null)
                {
                    await this.Send.NotFoundAsync(ct);
                    return;
                }

                await this.SendConflictAsync(current, ct);
                return;
            }

            if (page.Kind == PageKind.Folder)
            {
                await this.Send.NoContentAsync(ct);
            }
            else
            {
                await ctx.Entry(page).ReloadAsync(ct);
                var response = await pageQueryService.GetPageByIdLatestAsync(pageId, ct);
                await this.Send.OkAsync(response!, ct);
            }

            logger.UpdatePageMetadataEnd(pageId, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            logger.EndpointError(ex, nameof(UpdatePageMetadata));
            throw;
        }
    }

    private async Task SendConflictAsync(PageEntity page, CancellationToken ct)
    {
        this.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        await this.HttpContext.Response.WriteAsJsonAsync(new ConflictResponse(page.Id, page.Version, page.UpdatedAt), ct);
    }
}

// Replaces the whole object. Version is the page's version token, from GetPageResponse.Version or a ConflictResponse.
public sealed record UpdatePageMetadataRequest(
    IReadOnlyDictionary<string, JsonElement> Metadata,
    uint Version);

internal sealed class UpdatePageMetadataRequestValidator : Validator<UpdatePageMetadataRequest>
{
    public UpdatePageMetadataRequestValidator() =>
        this.RuleFor(r => r.Metadata)
            .NotNull()
            .PageMetadata();
}
