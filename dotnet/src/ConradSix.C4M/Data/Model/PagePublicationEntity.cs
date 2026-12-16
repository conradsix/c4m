namespace ConradSix.C4M.Data.Model;

using System.ComponentModel.DataAnnotations;

using Microsoft.EntityFrameworkCore;

// A change to what a page delivers: a version went live, or the page was taken offline. It's written in the
// transaction that made the change, with the actor the host gave for it, and never changes.
[Index(nameof(PageId), nameof(CreatedAt))]
internal sealed class PagePublicationEntity : IHasGuidId, IHasCreatedAt
{
    public Guid Id { get; set; }

    public Guid PageId { get; set; }

    public PagePublicationKind Kind { get; set; }

    // The version that went live; none when the page was taken offline.
    public Guid? PageVersionId { get; set; }

    [MaxLength(CmsActor.MaxLength)]
    public string? ActorId { get; set; }

    [MaxLength(CmsActor.MaxLength)]
    public string? ActorName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
