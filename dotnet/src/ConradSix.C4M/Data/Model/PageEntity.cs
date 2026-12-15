namespace ConradSix.C4M.Data.Model;

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

[Index(nameof(ParentId), nameof(Slug), IsUnique = true)]
[Index(nameof(Path), IsUnique = true)]
internal sealed class PageEntity : EntityBase
{
    private readonly ILazyLoader? _lazyLoader;

    public PageEntity()
    {
    }

#pragma warning disable IDE0051 // Remove unused private members
    private PageEntity(ILazyLoader lazyLoader) => this._lazyLoader = lazyLoader;
#pragma warning restore IDE0051 // Remove unused private members

    public Guid? ParentId { get; set; }

    public Guid? NavigationMenuId { get; set; }

    // A folder is never published and has no Current version. One that was a page keeps that page's versions as
    // history.
    public PageKind Kind { get; set; }

    public bool IsPublished { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Path { get; set; } = null!;

    // The host's metadata for the page: a JSON object the engine stores and filters by, but never interprets. It isn't
    // versioned, and delivery never shows it.
    [Column(TypeName = "jsonb")]
    public string Metadata { get; set; } = "{}";

    [Timestamp]
    public uint Version { get; set; }

    [ForeignKey(nameof(ParentId))]
    public PageEntity? Parent
    {
        get => this._lazyLoader?.Load(this, ref field)
            ?? throw new InvalidOperationException($"{nameof(this.Parent)} must be loaded before accessing.");
        set;
    }

    [ForeignKey(nameof(NavigationMenuId))]
    public MenuEntity? NavigationMenu
    {
        get => this._lazyLoader?.Load(this, ref field) ?? field;
        set;
    }

    public ICollection<PageEntity> Children =>
        this._lazyLoader?.Load(this, ref field) ?? (field = new HashSet<PageEntity>());

    public ICollection<PageVersionEntity> Versions =>
        this._lazyLoader?.Load(this, ref field) ?? (field = new HashSet<PageVersionEntity>());
}
