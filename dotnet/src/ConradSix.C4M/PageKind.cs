namespace ConradSix.C4M;

// What a page in the tree is. A folder's slug is part of the paths beneath it, and it counts as a published ancestor of
// the pages there, but it has no content, SEO or publication state, it's never delivered and nothing may link to it.
public enum PageKind
{
    Page,
    Folder,
}
