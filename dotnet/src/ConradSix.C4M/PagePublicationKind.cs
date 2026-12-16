namespace ConradSix.C4M;

// What a change to a page's publication did.
public enum PagePublicationKind
{
    // A version went live: the page was published, or a published page's Current version changed.
    Published,

    // The page was taken offline.
    Unpublished,
}
