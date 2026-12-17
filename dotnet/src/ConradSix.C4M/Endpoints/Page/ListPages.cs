#pragma warning disable SA1402 // File may only contain a single type
namespace ConradSix.C4M.Endpoints.Page;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

using ConradSix.C4M;
using ConradSix.C4M.Services;

using FastEndpoints;

using FluentValidation;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

[CmsEndpoint(CmsEndpointKind.Editor, CmsEndpointAccess.Read)]
internal class ListPages(IPageQueryService pageQueryService, ICmsPageReader reader, ILogger<ListPages> logger)
    : Endpoint<ListPagesRequest, ListPagesResponse>
{
    public override void Configure()
    {
        this.Get("/pages");
        this.Summary(s =>
        {
            s.Summary = "Lists pages with pagination, sorting, and filtering.";
            s.Description = "Retrieves a paginated list of pages with support for sorting, searching by SEO title or path, and filtering by slug, path, kind, and creation/update dates. Folders are listed with pages unless a kind is given.";
            s.Response<ListPagesResponse>(StatusCodes.Status200OK, "Pages were successfully retrieved.");
            s.Response(StatusCodes.Status400BadRequest, "The request is invalid.");
            s.RequestParam(r => r.Metadata, "A JSON object: only pages whose metadata contains it are listed, as PostgreSQL's jsonb @> has it. {\"source\":{\"system\":\"legacy-cms\"}} lists the pages whose metadata has a source with that system.");
            s.RequestParam(r => r.Kind, "Page or Folder: only that kind is listed. Without it, both are.");
        });
    }

    public override async Task HandleAsync(ListPagesRequest req, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            // Links in are worked out across every page, so that sort pages through the whole filtered list here.
            var byLinks = req.Sort is ListPagesSort.LinksInAsc or ListPagesSort.LinksInDesc;
            var listed = await pageQueryService.ListPagesAsync(
                byLinks ? req with { Sort = ListPagesSort.PathAsc, Offset = 0, Limit = int.MaxValue } : req,
                ct);
            var links = await reader.GetLinkCountsAsync(ct);
            var pages = listed.Pages.Select(page => WithLinks(page, links.GetValueOrDefault(page.PageId))).ToList();
            var response = listed with { Pages = pages };
            if (byLinks)
            {
                var ordered = req.Sort == ListPagesSort.LinksInAsc
                    ? pages.OrderBy(LinksIn)
                    : pages.OrderByDescending(LinksIn);
                response = new ListPagesResponse(
                    listed.Total,
                    req.Limit,
                    req.Offset + req.Limit < listed.Total ? req.Offset + req.Limit : null,
                    [.. ordered.ThenBy(page => page.Path, StringComparer.Ordinal).Skip(req.Offset).Take(req.Limit)]);
            }

            await this.Send.OkAsync(response, ct);
            logger.ListPagesCompleted(stopwatch.ElapsedMilliseconds, response.Pages.Count);
        }
        catch (Exception ex)
        {
            logger.EndpointError(ex, nameof(ListPages));
            throw;
        }
    }

    private static int LinksIn(ListPagesResponseItem page) => page.LinksFromPages + page.LinksFromMenus;

    // Archived pages keep no links.
    private static ListPagesResponseItem WithLinks(ListPagesResponseItem page, CmsLinkCounts? links) =>
        links is null || page.ArchivedAt is not null
            ? page
            : page with { LinksFromPages = links.FromPages, LinksFromMenus = links.FromMenus };
}

internal class ListPagesRequestValidator : Validator<ListPagesRequest>
{
    public ListPagesRequestValidator()
    {
        this.RuleFor(r => r.Status).IsInEnum();

        this.RuleFor(r => r.Kind).IsInEnum();

        this.RuleFor(r => r.Limit)
            .InclusiveBetween(1, 100);

        this.RuleFor(r => r.Offset)
            .GreaterThanOrEqualTo(0);

        this.RuleFor(r => r.SlugFilter)
            .Must(BeValidRegexWhenRegexType)
            .WithMessage("Invalid regex pattern for slug filter.")
            .When(r => r.SlugFilterType == ListPagesStringFilterType.Regex);

        this.RuleFor(r => r.PathFilter)
            .Must(BeValidRegexWhenRegexType)
            .WithMessage("Invalid regex pattern for path filter.")
            .When(r => r.PathFilterType == ListPagesStringFilterType.Regex);

        this.RuleFor(r => r.CreatedBefore)
            .GreaterThan(r => r.CreatedAfter)
            .WithMessage("CreatedBefore must be after CreatedAfter.")
            .When(r => r.CreatedAfter.HasValue && r.CreatedBefore.HasValue);

        this.RuleFor(r => r.UpdatedBefore)
            .GreaterThan(r => r.UpdatedAfter)
            .WithMessage("UpdatedBefore must be after UpdatedAfter.")
            .When(r => r.UpdatedAfter.HasValue && r.UpdatedBefore.HasValue);

        this.RuleFor(r => r.Metadata)
            .Must(metadata => PageMetadataJson.IsObject(metadata!))
            .WithMessage("The metadata filter must be a JSON object.")
            .When(r => !string.IsNullOrEmpty(r.Metadata));
    }

    private static bool BeValidRegexWhenRegexType(ListPagesRequest request, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }

        try
        {
            _ = new Regex(filter);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

public record ListPagesRequest(
    int Limit = 20,
    int Offset = 0,
    ListPagesSort Sort = ListPagesSort.SlugAsc,
    string? SlugFilter = null,
    ListPagesStringFilterType SlugFilterType = ListPagesStringFilterType.Contains,
    string? PathFilter = null,
    ListPagesStringFilterType PathFilterType = ListPagesStringFilterType.Contains,
    DateTimeOffset? CreatedAfter = null,
    DateTimeOffset? CreatedBefore = null,
    DateTimeOffset? UpdatedAfter = null,
    DateTimeOffset? UpdatedBefore = null,
    string? Search = null,
    Guid? ParentId = null,
    bool PublishedOnly = false,
    ListPagesStatus Status = ListPagesStatus.NotArchived)
{
    // A JSON object: only pages whose metadata contains it are listed, as PostgreSQL's jsonb @> has it. For example,
    // {"source":{"system":"legacy-cms"}} lists the pages whose metadata has a source with that system.
    public string? Metadata { get; init; }

    // Only pages, or only folders. Without it, both are listed.
    public PageKind? Kind { get; init; }
}

public record ListPagesResponse(
    int Total,
    int Limit,
    int? NextOffset,
    IReadOnlyList<ListPagesResponseItem> Pages);

public record ListPagesResponseItem(
    Guid PageId,
    Guid? ParentPageId,
    Guid? CurrentPageVersionId,
    string Slug,
    string Path,
    int VersionCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsPublished = false,
    string? SeoTitle = null,
    DateTimeOffset? ArchivedAt = null,
    int LinksFromPages = 0,
    int LinksFromMenus = 0)
{
    // The host's metadata for the page.
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } = ReadOnlyDictionary<string, JsonElement>.Empty;

    // A folder has no Current version and is never published. One that was a page keeps that page's versions, which
    // VersionCount counts.
    public PageKind Kind { get; init; }

    // The page's version token, for /details, /metadata and the conversions.
    public uint Version { get; init; }

    // The menu set on the page itself, which the pages beneath it inherit unless they set their own.
    public Guid? NavigationMenuId { get; init; }

    // The newest saved version, as GET /pages/{id} gives it: newer than the Current one while a published page has
    // changes waiting to be published. Null when nothing has been saved, as for a folder that was never a page.
    public Guid? LatestPageVersionId { get; init; }
}

#pragma warning disable SA1201 // Elements should appear in the correct order
public enum ListPagesSort
#pragma warning restore SA1201 // Elements should appear in the correct order
{
    SlugAsc,
    SlugDesc,
    PathAsc,
    PathDesc,
    CreatedAtAsc,
    CreatedAtDesc,
    UpdatedAtAsc,
    UpdatedAtDesc,
    SeoTitleAsc,
    SeoTitleDesc,
    PublishedAsc,
    PublishedDesc,
    StatusAsc,
    StatusDesc,
    LinksInAsc,
    LinksInDesc,
}

public enum ListPagesStringFilterType
{
    Contains,
    StartsWith,
    EndsWith,
    Regex,
}

public enum ListPagesStatus
{
    NotArchived,
    Published,
    Unpublished,
    Archived,
    All,
}
