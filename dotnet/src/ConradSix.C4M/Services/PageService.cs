#pragma warning disable SA1402 // The page creation and conversion contracts are kept with the service.
namespace ConradSix.C4M.Services;

using System.Text.Json;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Model;
using ConradSix.C4M.Services.Model;

using Microsoft.EntityFrameworkCore;

public interface IPageService
{
    // Creates a page and its first version in one transaction of its own. A caller that chooses the page's id can
    // repeat the call after a failure of its own and gets the same page back.
    Task<CreatePageResult> CreatePageAsync(NewPage page, CancellationToken cancellationToken = default);

    // Creates a folder in one transaction of its own, under the same rules as a page: a page of another kind that
    // groups the pages beneath its path and counts as their published ancestor, but has no content and is never
    // published or delivered. It returns FolderCreated, or why it couldn't as CreatePageAsync does.
    Task<CreatePageResult> CreateFolderAsync(NewFolder folder, CancellationToken cancellationToken = default);

    // Turns a folder into a page in one transaction of its own: it saves the page's first version, makes it Current
    // and, with Publish, publishes it. Without Publish it's refused while published pages sit beneath the folder.
    Task<ConvertToPageResult> ConvertToPageAsync(Guid pageId, PageConversion page, CancellationToken cancellationToken = default);

    // Turns a page into a folder in one transaction of its own. The page is unpublished and keeps its versions as
    // history, none of them Current, while the pages beneath it stay published. It's refused while published pages or
    // menus link to it. The expected Current version and publication state are those the caller last read.
    Task<ConvertToFolderResult> ConvertToFolderAsync(
        Guid pageId,
        Guid? expectedCurrentPageVersionId,
        bool expectedIsPublished,
        CancellationToken cancellationToken = default);
}

// IdempotencyKey keys the page's first version, as PageVersionWrite does for later ones: a caller writing a version
// with the same key afterwards finds that one. Metadata is the first version's SEO; PageMetadata is the page's own.
public sealed record NewPage(
    Guid? PageId,
    Guid? ParentId,
    Guid? NavigationMenuId,
    string Slug,
    IReadOnlyList<PageBlock> Blocks,
    PageVersionMetadata Metadata,
    bool Publish,
    string? IdempotencyKey = null)
{
    // The host's metadata for the page, kept with the page rather than its versions: a JSON object of at most 8 KB that
    // the engine never interprets. Null saves an empty object.
    public IReadOnlyDictionary<string, JsonElement>? PageMetadata { get; init; }
}

// A caller that chooses the folder's id can repeat the call after a failure of its own and gets the same folder back.
public sealed record NewFolder(
    Guid? PageId,
    Guid? ParentId,
    Guid? NavigationMenuId,
    string Slug)
{
    // The host's metadata for the folder, as NewPage.PageMetadata is for a page. Null saves an empty object.
    public IReadOnlyDictionary<string, JsonElement>? PageMetadata { get; init; }
}

// The page a folder becomes: its first version's blocks and SEO, checked as CreatePageAsync checks a new page's, and
// whether to publish it. Version is the folder's version token, as /details takes it.
public sealed record PageConversion(
    uint Version,
    IReadOnlyList<PageBlock> Blocks,
    PageVersionMetadata Metadata,
    bool Publish = true);

public abstract record CreatePageResult;

public sealed record PageCreated(Guid PageId, Guid PageVersionId, string Path, bool Replayed) : CreatePageResult;

// A folder has no versions.
public sealed record FolderCreated(Guid PageId, string Path, bool Replayed) : CreatePageResult;

public sealed record CreatePageParentMissing : CreatePageResult;

public sealed record CreatePageMenuMissing : CreatePageResult;

// Another page already has the slug under the same parent.
public sealed record CreatePagePathTaken : CreatePageResult;

public sealed record CreatePageReserved(string Path) : CreatePageResult;

// The blocks were rejected, or the page couldn't be published.
public sealed record CreatePageInvalid(IReadOnlyList<string> Errors) : CreatePageResult;

// A different page already has the chosen id.
public sealed record CreatePageIdTaken : CreatePageResult;

public abstract record ConvertToPageResult;

// The folder is a page whose Current version is PageVersionId. Published says whether it was published too.
public sealed record ConvertedToPage(Guid PageVersionId, string Path, bool Published) : ConvertToPageResult;

// The page doesn't exist or is archived.
public sealed record ConvertToPageMissing : ConvertToPageResult;

// The folder changed since the version token given. Conflict is what /details answers in the same case.
public sealed record ConvertToPageConflict(ConflictResponse Conflict) : ConvertToPageResult;

// The page isn't a folder.
public sealed record ConvertToPageNotFolder : ConvertToPageResult;

// The blocks or SEO were rejected, the page couldn't be published, or published pages sit beneath the folder and it
// wasn't to be published.
public sealed record ConvertToPageInvalid(IReadOnlyList<string> Errors) : ConvertToPageResult;

public abstract record ConvertToFolderResult;

// The page is a folder. WasPublished says whether it was published until then.
public sealed record ConvertedToFolder(string Path, bool WasPublished) : ConvertToFolderResult;

// The page doesn't exist or is archived.
public sealed record ConvertToFolderMissing : ConvertToFolderResult;

// The page is a folder already.
public sealed record ConvertToFolderNotPage : ConvertToFolderResult;

// The Current version or publication state changed, or published pages or menus link to the page. Conflict is what
// /unpublish answers in the same cases: its code is publication-changed or page-referenced.
public sealed record ConvertToFolderConflict(UnpublishPageConflict Conflict) : ConvertToFolderResult;

internal sealed class PageService(
    CmsEngineDbContext ctx,
    PageVersionServices versions,
    CmsPathPolicy pathPolicy,
    ICmsChangeHandler changeHandler,
    ICmsActorAccessor actors) : IPageService
{
    public const string PublishedPagesBeneath =
        "Published pages sit beneath this folder, so it must be published as it becomes a page.";

    public async Task<CreatePageResult> CreatePageAsync(NewPage page, CancellationToken cancellationToken = default)
    {
        CmsTransactions.EnsureNoCallerTransaction(ctx.Database);
        try
        {
            var (result, published) = await this.CreateAsync(page, cancellationToken);
            switch (result)
            {
                case PageCreated created when published:
                    await changeHandler.PageChangedAsync(created.Path);
                    break;
                case PageCreated:
                    break;
                default:
                    CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
                    break;
            }

            return result;
        }
        catch
        {
            CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
            throw;
        }
    }

    // A new folder changes nothing a site delivers, so the change handler hears nothing.
    public async Task<CreatePageResult> CreateFolderAsync(NewFolder folder, CancellationToken cancellationToken = default)
    {
        CmsTransactions.EnsureNoCallerTransaction(ctx.Database);
        try
        {
            var result = await this.CreateFolderCoreAsync(folder, cancellationToken);
            if (result is not FolderCreated)
            {
                CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
            }

            return result;
        }
        catch
        {
            CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
            throw;
        }
    }

    public async Task<ConvertToPageResult> ConvertToPageAsync(Guid pageId, PageConversion page, CancellationToken cancellationToken = default)
    {
        CmsTransactions.EnsureNoCallerTransaction(ctx.Database);
        try
        {
            var (result, publishedBeneath) = await this.ConvertToPageCoreAsync(pageId, page, cancellationToken);
            switch (result)
            {
                // As publishing a page does. The published pages beneath it now sit beneath a page rather than a folder,
                // which their breadcrumbs may show.
                case ConvertedToPage { Published: true } converted:
                    await changeHandler.PageChangedAsync(converted.Path);
                    if (publishedBeneath)
                    {
                        await changeHandler.ContentChangedAsync();
                    }

                    break;
                case ConvertedToPage:
                    break;
                default:
                    // A refused conversion may have saved changes its transaction then rolled back, so what the context
                    // tracks no longer matches the database.
                    ctx.ChangeTracker.Clear();
                    break;
            }

            return result;
        }
        catch
        {
            ctx.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<ConvertToFolderResult> ConvertToFolderAsync(
        Guid pageId,
        Guid? expectedCurrentPageVersionId,
        bool expectedIsPublished,
        CancellationToken cancellationToken = default)
    {
        CmsTransactions.EnsureNoCallerTransaction(ctx.Database);
        try
        {
            var result = await this.ConvertToFolderCoreAsync(pageId, expectedCurrentPageVersionId, expectedIsPublished, cancellationToken);
            switch (result)
            {
                // As unpublishing does: any published page's links may have pointed here.
                case ConvertedToFolder { WasPublished: true }:
                    await changeHandler.ContentChangedAsync();
                    break;
                case ConvertedToFolder:
                    break;
                default:
                    CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
                    break;
            }

            return result;
        }
        catch
        {
            CmsTransactions.ForgetUnsaved(ctx.ChangeTracker);
            throw;
        }
    }

    // The result, and whether a published page was created, which the change handler needs to hear about.
    private async Task<(CreatePageResult Result, bool Published)> CreateAsync(NewPage page, CancellationToken cancellationToken)
    {
        if (PageMetadataJson.Serialize(page.PageMetadata) is not { } metadata)
        {
            return (new CreatePageInvalid([PageMetadataJson.TooLarge]), false);
        }

        await using var transaction = await ctx.Database.BeginTransactionAsync(cancellationToken);
        await CmsLocks.PublicationAsync(ctx.Database, cancellationToken);
        if (page.PageId is { } chosenId && await ctx.Pages.AsNoTracking()
            .Where(existing => existing.Id == chosenId)
            .Select(existing => new
            {
                existing.ParentId,
                existing.Slug,
                existing.Path,
                existing.ArchivedAt,
                Current = existing.Versions.Where(version => version.IsCurrent == true).Select(version => (Guid?)version.Id).FirstOrDefault(),
            })
            .SingleOrDefaultAsync(cancellationToken) is { } existing)
        {
            return (existing.ParentId == page.ParentId && existing.Slug == page.Slug && existing.ArchivedAt is null && existing.Current is { } versionId
                ? new PageCreated(chosenId, versionId, existing.Path, Replayed: true)
                : new CreatePageIdTaken(), false);
        }

        var entity = new PageEntity
        {
            ParentId = page.ParentId,
            NavigationMenuId = page.NavigationMenuId,
            Slug = page.Slug,
            Metadata = metadata,
        };
        if (page.PageId is { } id)
        {
            entity.Id = id;
        }

        if (await this.AddAsync(entity, cancellationToken) is { } refused)
        {
            return (refused, false);
        }

        await CmsLocks.PageAsync(ctx.Database, entity.Id, cancellationToken);
        Guid pageVersionId;
        try
        {
            pageVersionId = await versions.AppendAsync(entity.Id, page.Blocks, page.Metadata, page.IdempotencyKey, cancellationToken);
        }
        catch (ArgumentException ex) when (ex is CmsBlockRetiredException or CmsBlockValidationException)
        {
            return (new CreatePageInvalid([ex.Message]), false);
        }

        if (page.Publish)
        {
            var errors = await versions.ValidateForPublicationAsync(pageVersionId, cancellationToken);
            if (errors.Count > 0)
            {
                return (new CreatePageInvalid(errors), false);
            }

            entity.IsPublished = true;
            ctx.AddPublication(entity.Id, pageVersionId, actors.Actor);
            await ctx.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (new PageCreated(entity.Id, pageVersionId, entity.Path, Replayed: false), page.Publish);
    }

    private async Task<CreatePageResult> CreateFolderCoreAsync(NewFolder folder, CancellationToken cancellationToken)
    {
        if (PageMetadataJson.Serialize(folder.PageMetadata) is not { } metadata)
        {
            return new CreatePageInvalid([PageMetadataJson.TooLarge]);
        }

        await using var transaction = await ctx.Database.BeginTransactionAsync(cancellationToken);
        await CmsLocks.PublicationAsync(ctx.Database, cancellationToken);
        if (folder.PageId is { } chosenId && await ctx.Pages.AsNoTracking()
            .Where(existing => existing.Id == chosenId)
            .Select(existing => new { existing.ParentId, existing.Slug, existing.Path, existing.ArchivedAt, existing.Kind })
            .SingleOrDefaultAsync(cancellationToken) is { } existing)
        {
            return existing.ParentId == folder.ParentId && existing.Slug == folder.Slug && existing.ArchivedAt is null && existing.Kind == PageKind.Folder
                ? new FolderCreated(chosenId, existing.Path, Replayed: true)
                : new CreatePageIdTaken();
        }

        var entity = new PageEntity
        {
            ParentId = folder.ParentId,
            NavigationMenuId = folder.NavigationMenuId,
            Slug = folder.Slug,
            Metadata = metadata,
            Kind = PageKind.Folder,
        };
        if (folder.PageId is { } id)
        {
            entity.Id = id;
        }

        if (await this.AddAsync(entity, cancellationToken) is { } refused)
        {
            return refused;
        }

        await transaction.CommitAsync(cancellationToken);
        return new FolderCreated(entity.Id, entity.Path, Replayed: false);
    }

    // Saves a new page or folder's row inside the operation's transaction. Returns why it couldn't, or null.
    private async Task<CreatePageResult?> AddAsync(PageEntity entity, CancellationToken cancellationToken)
    {
        if (entity.ParentId is { } parentId && !await ctx.Pages.AnyAsync(parent => parent.Id == parentId && parent.ArchivedAt == null, cancellationToken))
        {
            return new CreatePageParentMissing();
        }

        ctx.Pages.Add(entity);
        try
        {
            await ctx.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueConstraintViolation())
        {
            return new CreatePagePathTaken();
        }
        catch (DbUpdateException ex) when (ex.IsForeignKeyConstraintViolation())
        {
            return ex.GetForeignKeyConstraintName()?.Contains("navigation_menu", StringComparison.OrdinalIgnoreCase) == true
                ? new CreatePageMenuMissing()
                : new CreatePageParentMissing();
        }

        return pathPolicy.IsReserved(entity.Path) ? new CreatePageReserved(entity.Path) : null;
    }

    // The result, and whether published pages sit beneath the folder, which the change handler needs to hear about.
    private async Task<(ConvertToPageResult Result, bool PublishedBeneath)> ConvertToPageCoreAsync(
        Guid pageId,
        PageConversion conversion,
        CancellationToken cancellationToken)
    {
        await using var transaction = await ctx.Database.BeginTransactionAsync(cancellationToken);
        await CmsLocks.PublicationAsync(ctx.Database, cancellationToken);
        await CmsLocks.PageAsync(ctx.Database, pageId, cancellationToken);
        var page = await ctx.Pages.SingleOrDefaultAsync(page => page.Id == pageId && page.ArchivedAt == null, cancellationToken);
        if (page is null)
        {
            return (new ConvertToPageMissing(), false);
        }

        if (page.Version != conversion.Version)
        {
            return (new ConvertToPageConflict(new ConflictResponse(page.Id, page.Version, page.UpdatedAt)), false);
        }

        if (page.Kind != PageKind.Folder)
        {
            return (new ConvertToPageNotFolder(), false);
        }

        // A published page never sits beneath an unpublished one.
        var publishedBeneath = await PagePublicationGuard.HasPublishedDescendantsAsync(ctx, page.Path, cancellationToken);
        if (!conversion.Publish && publishedBeneath)
        {
            return (new ConvertToPageInvalid([PublishedPagesBeneath]), false);
        }

        // It's a page before its first version is saved, so that version may link to it.
        page.Kind = PageKind.Page;
        try
        {
            await ctx.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // An edit that doesn't take the publication lock, such as of the metadata, committed meanwhile.
            var changed = await ctx.Pages.AsNoTracking().SingleAsync(item => item.Id == pageId, cancellationToken);
            return (new ConvertToPageConflict(new ConflictResponse(changed.Id, changed.Version, changed.UpdatedAt)), false);
        }

        Guid pageVersionId;
        try
        {
            pageVersionId = await versions.AppendAsync(page.Id, conversion.Blocks, conversion.Metadata, idempotencyKey: null, cancellationToken);
        }
        catch (ArgumentException ex) when (ex is CmsBlockRetiredException or CmsBlockValidationException)
        {
            return (new ConvertToPageInvalid([ex.Message]), false);
        }

        // A folder that was a page before kept its versions as history, none of them Current, so the new version isn't
        // Current by default.
        var version = await ctx.PageVersions.SingleAsync(item => item.Id == pageVersionId, cancellationToken);
        version.IsCurrent = true;
        await ctx.SaveChangesAsync(cancellationToken);

        if (conversion.Publish)
        {
            var errors = await versions.ValidateForPublicationAsync(pageVersionId, cancellationToken);
            if (errors.Count > 0)
            {
                return (new ConvertToPageInvalid(errors), false);
            }

            page.IsPublished = true;
            ctx.AddPublication(page.Id, pageVersionId, actors.Actor);
            await ctx.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (new ConvertedToPage(pageVersionId, page.Path, conversion.Publish), publishedBeneath);
    }

    private async Task<ConvertToFolderResult> ConvertToFolderCoreAsync(
        Guid pageId,
        Guid? expectedCurrentPageVersionId,
        bool expectedIsPublished,
        CancellationToken cancellationToken)
    {
        await using var transaction = await ctx.Database.BeginTransactionAsync(cancellationToken);
        await CmsLocks.PublicationAsync(ctx.Database, cancellationToken);
        await CmsLocks.PageAsync(ctx.Database, pageId, cancellationToken);
        var page = await ctx.Pages.SingleOrDefaultAsync(page => page.Id == pageId && page.ArchivedAt == null, cancellationToken);
        if (page is null)
        {
            return new ConvertToFolderMissing();
        }

        var current = await ctx.PageVersions.SingleOrDefaultAsync(version => version.PageId == pageId && version.IsCurrent == true, cancellationToken);
        if (current?.Id != expectedCurrentPageVersionId || page.IsPublished != expectedIsPublished)
        {
            return PublicationChanged();
        }

        if (page.Kind == PageKind.Folder)
        {
            return new ConvertToFolderNotPage();
        }

        // Nothing may link to a folder. Unlike unpublishing, the pages beneath it don't block, since a folder counts as
        // their published ancestor, unless they link to it.
        var (pageCount, pages) = await PagePublicationGuard.GetReferencingPagesAsync(ctx, pageId, page.Path, descendantsBlock: false, cancellationToken);
        var (menuCount, menus) = await PagePublicationGuard.GetReferencingMenusAsync(ctx, pageId, cancellationToken);
        if (pageCount > 0 || menuCount > 0)
        {
            return new ConvertToFolderConflict(new("page-referenced", "Remove these references before converting the page to a folder.", pageCount, pages, menuCount, menus));
        }

        var wasPublished = page.IsPublished;
        page.IsPublished = false;
        page.Kind = PageKind.Folder;
        current?.IsCurrent = null;
        if (wasPublished)
        {
            ctx.AddPublication(page.Id, liveVersionId: null, actors.Actor);
        }

        try
        {
            await ctx.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // An edit that doesn't take the publication lock, such as of the metadata, committed meanwhile.
            return PublicationChanged();
        }

        await transaction.CommitAsync(cancellationToken);
        return new ConvertedToFolder(page.Path, wasPublished);

        static ConvertToFolderConflict PublicationChanged() => new(new(
            "publication-changed",
            "The page publication state or Current version changed. Refresh before converting it to a folder.",
            0,
            [],
            0,
            []));
    }
}
