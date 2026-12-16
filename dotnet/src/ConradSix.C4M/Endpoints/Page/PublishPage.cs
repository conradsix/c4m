#pragma warning disable SA1402 // Endpoint contracts are kept with their endpoint.
namespace ConradSix.C4M.Endpoints.Page;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Services;

using FastEndpoints;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
internal sealed class PublishPage(CmsEngineDbContext ctx, ICmsChangeHandler changeHandler, IPageVersionServices versions, ICmsActorAccessor actors)
    : Endpoint<PagePublicationRequest>
{
    public override void Configure()
    {
        this.Post("/pages/{id}/publish");
        this.Description(builder => builder
            .ProducesProblemFE(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status409Conflict));
        this.Summary(summary => summary.Summary = "Publishes the saved Current version of a page.");
    }

    public override async Task HandleAsync(PagePublicationRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid>("id");
        await using var transaction = await ctx.Database.BeginTransactionAsync(ct);
        await PagePublicationGuard.LockAsync(ctx, ct);
        var page = await ctx.Pages.SingleOrDefaultAsync(page => page.Id == pageId && page.ArchivedAt == null, ct);
        if (page is null)
        {
            await this.Send.NotFoundAsync(ct);
            return;
        }

        var current = await ctx.PageVersions.Where(version => version.PageId == pageId && version.IsCurrent == true)
            .Select(version => (Guid?)version.Id).SingleOrDefaultAsync(ct);
        if (current != req.ExpectedCurrentPageVersionId || page.IsPublished != req.ExpectedIsPublished)
        {
            await this.Send.StatusCodeAsync(StatusCodes.Status409Conflict, ct);
            return;
        }

        if (page.Kind == PageKind.Folder)
        {
            this.AddError(FolderMessages.NotPublished(pageId));
            await this.Send.ErrorsAsync(cancellation: ct);
            return;
        }

        if (current is null)
        {
            this.AddError("Select a Current version before publishing.");
            await this.Send.ErrorsAsync(cancellation: ct);
            return;
        }

        var errors = await versions.ValidateForPublicationAsync(current.Value, ct);
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                this.AddError(error);
            }

            await this.Send.ErrorsAsync(cancellation: ct);
            return;
        }

        // Publishing a published page changes nothing it delivers.
        if (!page.IsPublished)
        {
            page.IsPublished = true;
            ctx.AddPublication(pageId, current, actors.Actor);
        }

        await ctx.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await changeHandler.PageChangedAsync(page.Path);
        await this.Send.NoContentAsync(ct);
    }
}

public sealed record PagePublicationRequest(Guid? ExpectedCurrentPageVersionId, bool ExpectedIsPublished);
