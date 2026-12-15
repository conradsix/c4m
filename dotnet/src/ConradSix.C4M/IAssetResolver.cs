#pragma warning disable SA1402 // The asset contracts are kept with their resolver.
namespace ConradSix.C4M;

public interface IAssetResolver
{
    Task<IReadOnlyDictionary<Guid, CmsImageAsset>> ResolveImagesAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);

    // Turns the asset-ref ids in blocks into file details. A resolver that doesn't implement it resolves no files, so
    // responses leave them out.
    Task<IReadOnlyDictionary<Guid, CmsAsset>> ResolveAssetsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CmsAsset>>(new Dictionary<Guid, CmsAsset>());
}

// The default: resolves no images or files, so responses leave their details out.
public sealed class NullAssetResolver : IAssetResolver
{
    public Task<IReadOnlyDictionary<Guid, CmsImageAsset>> ResolveImagesAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CmsImageAsset>>(new Dictionary<Guid, CmsImageAsset>());

    public Task<IReadOnlyDictionary<Guid, CmsAsset>> ResolveAssetsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CmsAsset>>(new Dictionary<Guid, CmsAsset>());
}

#pragma warning disable CA1054 // URI-like parameters should not be strings
#pragma warning disable CA1056 // URI-like properties should not be strings
public sealed record CmsImageAsset(
    Guid Id,
    int? Width,
    int? Height,
    string Url,
    string AltText);

// A file a block points at with an asset-ref: a video, a PDF or any other content type, an image included.
public sealed record CmsAsset(
    Guid Id,
    string Url,
    string ContentType)
{
    // The file's name, for example for a download.
    public string? FileName { get; init; }

    // The file's size in bytes.
    public long? Size { get; init; }

    // The pixel size of a video or an image.
    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? AltText { get; init; }

    // A title or caption for the file, such as a video's name.
    public string? Title { get; init; }

    // When the file was uploaded, for example for a video's structured data.
    public DateTimeOffset? UploadedAt { get; init; }
}
