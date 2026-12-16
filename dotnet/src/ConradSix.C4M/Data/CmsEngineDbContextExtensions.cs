namespace ConradSix.C4M.Data;

using ConradSix.C4M.Data.Model;

using Microsoft.EntityFrameworkCore;

internal static class CmsEngineDbContextExtensions
{
    // Records a change to what a page delivers, in the operation's transaction: the version that went live, or none when
    // the page was taken offline.
    public static void AddPublication(this CmsEngineDbContext ctx, Guid pageId, Guid? liveVersionId, CmsActor? actor) =>
        ctx.PagePublications.Add(new PagePublicationEntity
        {
            PageId = pageId,
            Kind = liveVersionId is null ? PagePublicationKind.Unpublished : PagePublicationKind.Published,
            PageVersionId = liveVersionId,
            ActorId = actor?.Id,
            ActorName = actor?.Name,
        });

    public static IQueryable<MenuItemEntity> GetMenuItems(this DbSet<MenuItemEntity> menuItems, Guid menuId) =>
        menuItems.FromSql($"SELECT * FROM cms.get_menu_items({menuId})");
}
