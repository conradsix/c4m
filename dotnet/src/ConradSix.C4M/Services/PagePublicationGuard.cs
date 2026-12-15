namespace ConradSix.C4M.Services;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Endpoints.Page;

using Microsoft.EntityFrameworkCore;

internal static class PagePublicationGuard
{
    public static Task LockAsync(CmsEngineDbContext ctx, CancellationToken ct) => CmsLocks.PublicationAsync(ctx.Database, ct);

    public static async Task<(int Total, IReadOnlyList<UnpublishMenuReference> Menus)> GetReferencingMenusAsync(
        CmsEngineDbContext ctx,
        Guid pageId,
        CancellationToken ct)
    {
        var referencingMenus = ctx.Database.SqlQuery<UnpublishMenuReference>($"""
            WITH RECURSIVE references_to_page AS (
                SELECT item.id, item.parent_id, item.menu_id, item.title, item.id AS referenced_item_id
                FROM cms.menu_items item
                JOIN cms.menu_item_page_references reference ON reference.menu_item_id = item.id
                WHERE reference.referenced_page_id = {pageId}
                UNION ALL
                SELECT parent.id, parent.parent_id, parent.menu_id, child.title, child.referenced_item_id
                FROM cms.menu_items parent
                JOIN references_to_page child ON child.parent_id = parent.id
            )
            SELECT DISTINCT ON (menu.id) menu.id AS menu_id, menu.name AS name, reference.title AS item_title
            FROM references_to_page reference
            JOIN cms.menus menu ON menu.id = reference.menu_id
            ORDER BY menu.id, reference.title, reference.referenced_item_id
            """);
        var menuCount = await referencingMenus.CountAsync(ct);
        var menus = await referencingMenus.OrderBy(menu => menu.Name).ThenBy(menu => menu.MenuId).Take(3).ToArrayAsync(ct);
        return (menuCount, menus);
    }

    // The published pages that keep a page from being unpublished: those whose Current versions link to it and, when
    // descendantsBlock is set, those beneath it, whose breadcrumbs link to it. The pages are the first three by path.
    public static async Task<(int Total, IReadOnlyList<UnpublishPageReference> Pages)> GetReferencingPagesAsync(
        CmsEngineDbContext ctx,
        Guid pageId,
        string path,
        bool descendantsBlock,
        CancellationToken ct)
    {
        var descendantsPrefix = path + "/";
        var referencingVersions = ctx.PageVersions.Where(version => version.IsCurrent == true && version.Page.IsPublished && version.PageId != pageId &&
            ((descendantsBlock && version.Page.Path.StartsWith(descendantsPrefix)) || version.VersionBlocks.Any(block =>
                block.PageBlock.References.Any(reference => reference.Kind == CmsReferenceKinds.Page && reference.TargetId == pageId))));
        var total = await referencingVersions.CountAsync(ct);
        var pages = await referencingVersions.OrderBy(version => version.Page.Path).ThenBy(version => version.PageId)
            .Take(3)
            .Select(version => new UnpublishPageReference(
                version.PageId,
                version.Id,
                version.Page.Path,
                descendantsBlock && version.Page.Path.StartsWith(descendantsPrefix)
                    ? "Published descendant (breadcrumb link)"
                    : "Link in " + version.VersionBlocks
                        .Where(block => block.PageBlock.References.Any(reference => reference.Kind == CmsReferenceKinds.Page && reference.TargetId == pageId))
                        .OrderBy(block => block.SortOrder).ThenBy(block => block.PageBlockId)
                        .Select(block => block.PageBlock.BlockType.Name).First() + " block"))
            .ToArrayAsync(ct);
        return (total, pages);
    }

    // The ancestors, from parentId up, that keep a published page beneath them from being delivered: archived ones, and
    // pages that aren't published with a Current version. A folder is never published, but it counts as a published
    // ancestor, since it's never delivered itself.
    public static async Task<IReadOnlyList<string>> GetUnpublishedAncestorsAsync(
        CmsEngineDbContext ctx,
        Guid? parentId,
        CancellationToken ct)
    {
        var paths = new List<string>();
        while (parentId.HasValue)
        {
            var parent = await ctx.Pages.Where(page => page.Id == parentId)
                .Select(page => new
                {
                    page.ParentId,
                    page.Path,
                    page.ArchivedAt,
                    page.Kind,
                    page.IsPublished,
                    HasCurrent = page.Versions.Any(version => version.IsCurrent == true),
                }).SingleOrDefaultAsync(ct);
            if (parent is null)
            {
                break;
            }

            if (parent.ArchivedAt.HasValue || (parent.Kind == PageKind.Page && (!parent.IsPublished || !parent.HasCurrent)))
            {
                paths.Add(parent.Path);
            }

            parentId = parent.ParentId;
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    // Whether a published page with a Current version sits beneath the path.
    public static Task<bool> HasPublishedDescendantsAsync(CmsEngineDbContext ctx, string path, CancellationToken ct)
    {
        var descendantsPrefix = path + "/";
        return ctx.PageVersions.AnyAsync(
            version => version.IsCurrent == true && version.Page.IsPublished && version.Page.Path.StartsWith(descendantsPrefix),
            ct);
    }
}
