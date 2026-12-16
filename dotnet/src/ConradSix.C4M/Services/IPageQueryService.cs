namespace ConradSix.C4M.Services;

using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Services.Model;

internal interface IPageQueryService
{
    Task<GetPageResponse?> GetPageByIdCurrentAsync(Guid pageId, CancellationToken ct);

    Task<GetPageResponse?> GetPageByIdLatestAsync(Guid pageId, CancellationToken ct, bool includeArchived = false);

    Task<GetPageResponse?> GetPageByVersionIdAsync(Guid pageVersionId, CancellationToken ct, bool includeArchived = false);

    Task<GetPageResponse?> GetPageByPathAsync(string path, CancellationToken ct);

    // A version as delivery would show it, whether or not it was saved.
    Task<GetPageResponse> GetUnsavedPageAsync(PageVersionView version, CancellationToken ct);

    Task<string?> GetPagePathByIdAsync(Guid pageId, CancellationToken ct);

    Task<ListPagesResponse> ListPagesAsync(ListPagesRequest request, CancellationToken ct);

    Task<ListPublishedPagesResponse> ListPublishedPagesAsync(CancellationToken ct);

    Task<GetPageHistoryResponse?> GetPageHistoryAsync(Guid pageId, CancellationToken ct, bool includeArchived = false);

    Task<IReadOnlyList<PageBreadcrumbItem>> GetPageBreadcrumbsAsync(Guid pageId, CancellationToken ct, bool includeArchived = false);
}
