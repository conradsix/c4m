#pragma warning disable SA1402 // The view's parts are kept with it.
namespace ConradSix.C4M.Services.Model;

using ConradSix.C4M.Data.Model;

// A version to show, saved or not: its page, its SEO, and its blocks in order with the references their data makes. An
// unsaved version and its blocks have empty ids.
internal sealed record PageVersionView(
    PageEntity Page,
    Guid PageVersionId,
    DateTimeOffset CreatedAt,
    string? SeoTitle,
    string? SeoDescription,
    Guid? SeoImageId,
    bool RobotsIndex,
    bool RobotsFollow,
    IReadOnlyList<PageBlockView> Blocks);

internal sealed record PageBlockView(
    Guid Id,
    Guid InstanceId,
    Guid BlockTypeId,
    string BlockName,
    int BlockVersion,
    string BlockData,
    IReadOnlyList<PageBlockReferenceView> References);

internal sealed record PageBlockReferenceView(string Kind, Guid TargetId, int Ordinal);
