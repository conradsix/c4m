#pragma warning disable SA1402 // Endpoint contracts are kept with their endpoint.
namespace ConradSix.C4M.Endpoints.Page;

using System.Diagnostics;
using System.Text.Json;

using ConradSix.C4M;
using ConradSix.C4M.Services;

using FastEndpoints;

using FluentValidation;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

// A folder is a page of another kind. Its slug is part of the paths beneath it and it counts as their published
// ancestor, but it has no content, SEO or publication state, it's never delivered and nothing may link to it.
[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Write)]
internal sealed class CreateFolder(IPageService pages, ILogger<CreateFolder> logger)
    : Endpoint<CreateFolderRequest, CreatePageResponse>
{
    public override void Configure()
    {
        this.Post("/pages/folders");
        this.Description(x => x.ProducesProblemFE(StatusCodes.Status409Conflict));
        this.Summary(s =>
        {
            s.Summary = "Creates a folder.";
            s.Description = "A folder groups pages beneath its path without being a page itself. Its slug is part of its descendants' paths, and it counts as a published ancestor of the pages beneath it, but it has no content, SEO or publication state, it's never delivered, and nothing may link to it. GET /pages lists it; GET /pages/{id} answers 404 for it, since it has no content. The rules for the parent, slug, navigation menu and metadata are those of POST /pages.";
            s.Response<CreatePageResponse>(StatusCodes.Status201Created, "The folder was created.");
            s.Response(StatusCodes.Status400BadRequest, "The request is invalid, the parent or navigation menu doesn't exist, or the path is reserved.");
            s.Response(StatusCodes.Status409Conflict, "A page or folder with the same path already exists.");
            s.RequestParam(r => r.Metadata, "The host's metadata for the folder: a JSON object of at most 8 KB that the engine never interprets. Left out, it's an empty object.");
            s.ExampleRequest = new CreateFolderRequest(ParentId: null, Slug: "guides");
        });
    }

    public override async Task HandleAsync(CreateFolderRequest req, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await pages.CreateFolderAsync(
                new NewFolder(null, req.ParentId, req.NavigationMenuId, req.Slug) { PageMetadata = req.Metadata },
                ct);
            switch (result)
            {
                // GET /pages/{id} has nothing to read for a folder, so there's no Location.
                case FolderCreated created:
                    await this.Send.ResponseAsync(new CreatePageResponse(created.PageId), StatusCodes.Status201Created, ct);
                    logger.CreateFolderEnd(created.PageId, created.Path, stopwatch.ElapsedMilliseconds);
                    return;
                case CreatePagePathTaken or CreatePageIdTaken:
                    this.AddError(r => r.Slug, $"A page with the slug '{req.Slug}' already exists at this location.");
                    logger.CreatePageEndpointConflict(req.Slug);
                    await this.Send.ErrorsAsync(statusCode: StatusCodes.Status409Conflict, ct);
                    return;
                case CreatePageParentMissing:
                    this.AddError(r => r.ParentId, "The selected parent page does not exist.");
                    break;
                case CreatePageMenuMissing:
                    this.AddError(r => r.NavigationMenuId, "The selected navigation menu does not exist.");
                    break;
                case CreatePageReserved reserved:
                    this.AddError(r => r.Slug, $"The path '{reserved.Path}' is reserved.");
                    break;
                case CreatePageInvalid invalid:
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
            logger.EndpointError(ex, nameof(CreateFolder));
            throw;
        }
    }
}

// The rules are those of POST /pages, without content.
internal sealed class CreateFolderRequestValidator : Validator<CreateFolderRequest>
{
    public CreateFolderRequestValidator()
    {
        this.RuleFor(r => r.Slug)
            .NotEmpty()
            .Slug();

        this.RuleFor(r => r.NavigationMenuId)
            .NotEqual(Guid.Empty)
            .When(r => r.NavigationMenuId.HasValue);

        this.RuleFor(r => r.Metadata)
            .PageMetadata()
            .When(r => r.Metadata is not null);
    }
}

// The pages beneath a folder inherit its navigation menu as they do a page's.
public sealed record CreateFolderRequest(
    Guid? ParentId,
    string Slug,
    Guid? NavigationMenuId = null)
{
    // The host's metadata for the folder, saved in the same transaction: a JSON object of at most 8 KB that the engine
    // never interprets. Leaving it out saves an empty object.
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}
