#pragma warning disable SA1402 // Endpoint contracts are kept with their endpoint.
namespace ConradSix.C4M.Endpoints.Page;

using ConradSix.C4M;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

using FastEndpoints;

using FluentValidation;

using Microsoft.AspNetCore.Http;

// Reads, though it posts: the unsaved version is too large for a query string, and nothing is saved.
[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Read)]
internal sealed class PreviewPage(PagePreviews previews) : Endpoint<PreviewPageRequest, GetPageResponse>
{
    public override void Configure()
    {
        this.Post("/pages/{id}/preview");
        this.Description(x => x
            .ProducesProblemFE(StatusCodes.Status400BadRequest)
            .ProducesProblemFE(StatusCodes.Status404NotFound));
        this.Summary(s =>
        {
            s.Summary = "Shows an unsaved version of a page as delivery would, without saving it.";
            s.Description = "Checks the blocks and SEO as saving them would, then returns the page as /pages/by-path would deliver it with this version Current, with its images, files and linked pages resolved. Nothing is saved, so the version and its blocks have empty ids. A block's type is the one its blockTypeId names, or else the registered type its data's __typename and __version name.";
            s.Response<GetPageResponse>(StatusCodes.Status200OK, "The page as delivery would show it.");
            s.Response(StatusCodes.Status400BadRequest, "Saving the version would be refused, or the page is a folder.");
            s.Response(StatusCodes.Status404NotFound, "The page doesn't exist or is archived.");
        });
    }

    public override async Task HandleAsync(PreviewPageRequest req, CancellationToken ct)
    {
        var pageId = this.Route<Guid>("id");
        var result = await previews.PreviewAsync(
            pageId,
            [.. req.Blocks.Select(block => new UnsavedBlock(block.BlockData, block.BlockTypeId, block.InstanceId)),],
            new PageVersionMetadata(
                SeoTitle: req.Seo?.Title,
                SeoDescription: req.Seo?.Description,
                SeoImageId: req.Seo?.SocialImageId,
                RobotsIndex: req.Seo?.Index ?? true,
                RobotsFollow: req.Seo?.Follow ?? true),
            ct);
        switch (result)
        {
            case PagePreviewShown shown:
                await this.Send.OkAsync(shown.Page, ct);
                return;
            case PagePreviewMissing:
                await this.Send.NotFoundAsync(ct);
                return;
            case PagePreviewFolder:
                this.AddError(FolderMessages.NoContent(pageId));
                break;
            case PagePreviewInvalid invalid:
                this.AddError(invalid.Error);
                break;
        }

        await this.Send.ErrorsAsync(cancellation: ct);
    }
}

internal sealed class PreviewPageRequestValidator : Validator<PreviewPageRequest>
{
    public PreviewPageRequestValidator()
    {
        this.RuleFor(r => r.Blocks)
            .NotNull();

        this.RuleForEach(r => r.Blocks)
            .ChildRules(block =>
            {
                block.RuleFor(b => b.BlockData)
                    .NotEmpty();
                block.RuleFor(b => b.BlockTypeId)
                    .NotEqual(Guid.Empty);
            });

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

// The version an editor has in hand: its blocks in order, and its SEO.
public sealed record PreviewPageRequest(
    IReadOnlyList<PreviewPageBlock> Blocks,
    PageSeoRequest? Seo = null);

// A block's data, as saving it would take it. Without a blockTypeId, its type is the registered one its data's
// __typename and __version name. Without an instanceId it gets one as a saved block would.
public sealed record PreviewPageBlock(
    string BlockData,
    Guid? BlockTypeId = null,
    Guid? InstanceId = null);
