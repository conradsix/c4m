#pragma warning disable SA1402 // Endpoint contracts are kept with their endpoint.
namespace ConradSix.C4M.Endpoints.Page;

using System.Diagnostics;

using ConradSix.C4M;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Model;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

using FastEndpoints;

using FluentValidation;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
internal sealed class ConvertToPage(IPageService pages, IPageQueryService pageQueryService, ILogger<ConvertToPage> logger)
    : Endpoint<ConvertToPageRequest, GetPageResponse>
{
    public override void Configure()
    {
        this.Post("/pages/{id}/convert-to-page");
        this.Description(x => x
            .ProducesProblemFE(StatusCodes.Status400BadRequest)
            .ProducesProblemFE(StatusCodes.Status404NotFound)
            .Produces<ConflictResponse>(StatusCodes.Status409Conflict));
        this.Summary(s =>
        {
            s.Summary = "Turns a folder into a page with its first content.";
            s.Description = "Saves a version from the blocks and SEO, checked as POST /pages checks a new page's, and makes it Current. With publish, the default, the page is published in the same operation, as /publish would publish it. Without it, the conversion is refused while published pages sit beneath the folder, so a published page never sits beneath an unpublished one. The response is the page's new Current version.";
            s.Response<GetPageResponse>(StatusCodes.Status200OK, "The folder is a page.");
            s.Response(StatusCodes.Status400BadRequest, "The page isn't a folder, the blocks or SEO are invalid, the page can't be published, or published pages sit beneath the folder and publish is false.");
            s.Response(StatusCodes.Status404NotFound, "The page was not found or is archived.");
            s.Response<ConflictResponse>(StatusCodes.Status409Conflict, "The folder has changed since the version given.");
            s.RequestParam(r => r.Version, "The folder's version token, from ListPagesResponseItem.version or a ConflictResponse.");
            s.RequestParam(r => r.Publish, "Whether to publish the page as it's converted. Defaults to true.");
        });
    }

    public override async Task HandleAsync(ConvertToPageRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid>("id");
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var blocks = req.Blocks.Select(block => new PageBlock(
                BlockId: null,
                BlockTypeId: block.BlockTypeId,
                BlockData: block.BlockData,
                InstanceId: block.InstanceId))
                .ToList();
            var result = await pages.ConvertToPageAsync(pageId, new PageConversion(req.Version, blocks, ToMetadata(req.Seo), req.Publish), ct);
            switch (result)
            {
                case ConvertedToPage:
                    var response = await pageQueryService.GetPageByIdLatestAsync(pageId, ct);
                    await this.Send.OkAsync(response!, ct);
                    logger.ConvertToPageEnd(pageId, stopwatch.ElapsedMilliseconds);
                    return;
                case ConvertToPageMissing:
                    await this.Send.NotFoundAsync(ct);
                    return;
                case ConvertToPageConflict conflict:
                    this.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
                    await this.HttpContext.Response.WriteAsJsonAsync(conflict.Conflict, ct);
                    return;
                case ConvertToPageNotFolder:
                    this.AddError("This page isn't a folder. Only a folder can be converted to a page.");
                    break;
                case ConvertToPageInvalid invalid:
                    foreach (var error in invalid.Errors)
                    {
                        this.AddError(error);
                    }

                    break;
            }

            await this.Send.ErrorsAsync(cancellation: ct);
        }
        catch (Exception ex)
        {
            logger.EndpointError(ex, nameof(ConvertToPage));
            throw;
        }
    }

    private static PageVersionMetadata ToMetadata(PageSeoRequest? seo) => new(
        SeoTitle: seo?.Title,
        SeoDescription: seo?.Description,
        SeoImageId: seo?.SocialImageId,
        RobotsIndex: seo?.Index ?? true,
        RobotsFollow: seo?.Follow ?? true);
}

// A new page's blocks and SEO, as CreatePageRequestValidator checks them.
internal sealed class ConvertToPageRequestValidator : Validator<ConvertToPageRequest>
{
    public ConvertToPageRequestValidator()
    {
        this.RuleFor(r => r.Blocks)
            .NotNull();

        this.RuleForEach(r => r.Blocks)
            .NewBlock();

        this.RuleFor(r => r.Blocks)
            .UniqueInstanceIds(block => block.InstanceId)
            .When(r => r.Blocks is not null);

        this.When(r => r.Seo is not null, () =>
        {
            this.RuleFor(r => r.Seo!.Title)
                .MaximumLength(PageVersionEntity.SeoTitleMaxLength);

            this.RuleFor(r => r.Seo!.Description)
                .MaximumLength(PageVersionEntity.SeoDescriptionMaxLength);
        });
    }
}

// The page's first content. Version is the folder's version token, from ListPagesResponseItem.Version or a
// ConflictResponse, as /details takes it.
public sealed record ConvertToPageRequest(
    IReadOnlyList<CreatePageBlock> Blocks,
    uint Version,
    PageSeoRequest? Seo = null,
    bool Publish = true);
