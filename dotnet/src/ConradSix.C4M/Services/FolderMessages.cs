namespace ConradSix.C4M.Services;

// What the engine says when asked to treat a folder as a page with content. Each message points to converting it.
internal static class FolderMessages
{
    public static string NotPublished(Guid pageId) =>
        $"This page is a folder, which is never published. Convert it to a page with POST /pages/{pageId}/convert-to-page, which can publish it as well.";

    public static string NoContent(Guid pageId) =>
        $"This page is a folder, which has no content. Convert it to a page with POST /pages/{pageId}/convert-to-page, which saves its first version.";

    public static string NoCurrentVersion(Guid pageId) =>
        $"This page is a folder, which has no Current version. Convert it to a page with POST /pages/{pageId}/convert-to-page, which saves a new one.";

    public static string NoContentInProcess(Guid pageId) =>
        $"Page {pageId} is a folder, which has no content. Convert it to a page with IPageService.ConvertToPageAsync first.";

    public static string NoCurrentVersionInProcess(Guid pageId) =>
        $"Page {pageId} is a folder, which has no Current version. Convert it to a page with IPageService.ConvertToPageAsync first.";
}
