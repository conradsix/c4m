#pragma warning disable SA1402 // The preview's results are kept with the service.
namespace ConradSix.C4M.Services;

using System.Text.Json;

using ConradSix.C4M;
using ConradSix.C4M.Data;
using ConradSix.C4M.Data.Model;
using ConradSix.C4M.Endpoints.Page;
using ConradSix.C4M.Services.Model;

using Microsoft.EntityFrameworkCore;

// A block of a version an editor hasn't saved. Its type is the one BlockTypeId names, or else the registered type its
// data's __typename and __version name.
internal sealed record UnsavedBlock(string BlockData, Guid? BlockTypeId, Guid? InstanceId);

internal abstract record PagePreviewResult;

internal sealed record PagePreviewShown(GetPageResponse Page) : PagePreviewResult;

// The page doesn't exist or is archived.
internal sealed record PagePreviewMissing : PagePreviewResult;

// A folder has no content to show.
internal sealed record PagePreviewFolder : PagePreviewResult;

// Saving the version would be refused, for this reason.
internal sealed record PagePreviewInvalid(string Error) : PagePreviewResult;

// Shows a version an editor hasn't saved as delivery would show it Current, after the checks saving it would make. It
// writes nothing, so it takes no locks and needs no transaction.
internal sealed class PagePreviews(
    CmsEngineDbContext ctx,
    PageVersionServices versions,
    BlockReferenceIndexer referenceIndexer,
    IPageQueryService pages)
{
    public async Task<PagePreviewResult> PreviewAsync(
        Guid pageId,
        IReadOnlyList<UnsavedBlock> blocks,
        PageVersionMetadata metadata,
        CancellationToken cancellationToken)
    {
        var page = await ctx.Pages.AsNoTracking()
            .SingleOrDefaultAsync(page => page.Id == pageId && page.ArchivedAt == null, cancellationToken);
        if (page is null)
        {
            return new PagePreviewMissing();
        }

        if (page.Kind == PageKind.Folder)
        {
            return new PagePreviewFolder();
        }

        try
        {
            var seoTitle = PageVersionServices.NormalizeAndValidateLength(metadata.SeoTitle, "SEO title", PageVersionEntity.SeoTitleMaxLength);
            var seoDescription = PageVersionServices.NormalizeAndValidateLength(metadata.SeoDescription, "SEO description", PageVersionEntity.SeoDescriptionMaxLength);
            var types = await this.ResolveTypesAsync(blocks, cancellationToken);
            await versions.ValidateBlocksAsync(
                [.. blocks.Select((block, index) => new PageBlock(BlockId: null, types[index].Id, block.BlockData, block.InstanceId)),],
                cancellationToken);
            PageBlockView[] views = [.. blocks.Select((block, index) => new PageBlockView(
                Guid.Empty,
                block.InstanceId ?? PageVersionServices.GetInitialInstanceId(block.BlockData),
                types[index].Id,
                types[index].Name,
                types[index].Version,
                block.BlockData,
                [.. referenceIndexer.Index(block.BlockData).Select(reference => new PageBlockReferenceView(reference.Kind, reference.TargetId, reference.Ordinal)),])),];
            if (views.Select((view, index) => (view.InstanceId, Index: index)).GroupBy(view => view.InstanceId).FirstOrDefault(group => group.Count() > 1) is { } repeated)
            {
                throw new CmsBlockValidationException(
                    $"Block {repeated.Skip(1).First().Index + 1}'s instanceId is empty or belongs to another block on the page; each block needs its own.");
            }

            await versions.CheckLinkedPagesAsync(
                [.. views.SelectMany(view => view.References).Where(reference => reference.Kind == CmsReferenceKinds.Page).Select(reference => reference.TargetId).Distinct(),],
                cancellationToken);
            var version = new PageVersionView(
                page,
                PageVersionId: Guid.Empty,
                CreatedAt: DateTimeOffset.UtcNow,
                seoTitle,
                seoDescription,
                metadata.SeoImageId,
                metadata.RobotsIndex,
                metadata.RobotsFollow,
                views);
            return new PagePreviewShown(await pages.GetUnsavedPageAsync(version, cancellationToken));
        }
        catch (ArgumentException ex) when (ex is CmsBlockRetiredException or CmsBlockValidationException)
        {
            return new PagePreviewInvalid(ex.Message);
        }
    }

    // The name and version a block's data gives itself, as c4m-schema's blocks all do.
    private static (string Name, int Version)? NamedType(string blockData)
    {
        try
        {
            using var document = JsonDocument.Parse(blockData);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("__typename", out var name) &&
                name.ValueKind == JsonValueKind.String &&
                root.TryGetProperty("__version", out var version) &&
                version.ValueKind == JsonValueKind.Number &&
                version.TryGetInt32(out var number))
            {
                return (name.GetString()!, number);
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<(Guid Id, string Name, int Version)>> ResolveTypesAsync(
        IReadOnlyList<UnsavedBlock> blocks,
        CancellationToken cancellationToken)
    {
        var named = blocks.Select(block => block.BlockTypeId is null ? NamedType(block.BlockData) : null).ToArray();
        var ids = blocks.Where(block => block.BlockTypeId is not null).Select(block => block.BlockTypeId!.Value).Distinct().ToArray();
        var names = named.Where(type => type is not null).Select(type => type!.Value.Name).Distinct().ToArray();
        var types = await ctx.BlockTypes.AsNoTracking()
            .Where(type => ids.Contains(type.Id) || names.Contains(type.Name))
            .Select(type => new { type.Id, type.Name, type.Version })
            .ToListAsync(cancellationToken);
        var resolved = new List<(Guid Id, string Name, int Version)>(blocks.Count);
        for (var index = 0; index < blocks.Count; index++)
        {
            var (typeId, byName) = (blocks[index].BlockTypeId, named[index]);
            var type = (typeId, byName) switch
            {
                ({ } id, _) => types.FirstOrDefault(type => type.Id == id),
                (null, { } name) => types.FirstOrDefault(type => type.Name == name.Name && type.Version == name.Version),
                _ => null,
            } ?? throw new CmsBlockValidationException((typeId, byName) switch
            {
                ({ }, _) => $"Block {index + 1} has a block type that doesn't exist.",
                (null, { } name) => $"Block {index + 1} is a {name.Name} block at version {name.Version}, which isn't registered.",
                _ => $"Block {index + 1} needs a blockTypeId, or data that names its __typename and __version.",
            });
            resolved.Add((type.Id, type.Name, type.Version));
        }

        return resolved;
    }
}
