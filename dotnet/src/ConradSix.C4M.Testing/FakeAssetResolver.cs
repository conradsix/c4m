namespace ConradSix.C4M.Testing;

using System.Collections.Concurrent;

// An asset resolver that knows the images and files a test gives it, and no others.
public sealed class FakeAssetResolver : IAssetResolver
{
    private readonly ConcurrentDictionary<Guid, CmsImageAsset> _images = new();

    private readonly ConcurrentDictionary<Guid, CmsAsset> _assets = new();

    // Adds an image with a new id and returns it.
    public CmsImageAsset Add(int width = 1200, int height = 800, string altText = "An image")
    {
        var id = Guid.CreateVersion7();
        var image = new CmsImageAsset(id, width, height, $"https://images.example.com/{id:N}.jpg", altText);
        this._images[id] = image;
        return image;
    }

    public void Add(CmsImageAsset image)
    {
        ArgumentNullException.ThrowIfNull(image);
        this._images[image.Id] = image;
    }

    // Adds a file with a new id and returns it.
    public CmsAsset AddAsset(string contentType = "application/pdf", string fileName = "document.pdf")
    {
        var id = Guid.CreateVersion7();
        var asset = new CmsAsset(id, $"https://files.example.com/{id:N}/{fileName}", contentType)
        {
            FileName = fileName,
            Size = 1024,
        };
        this._assets[id] = asset;
        return asset;
    }

    public void Add(CmsAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        this._assets[asset.Id] = asset;
    }

    public void Clear()
    {
        this._images.Clear();
        this._assets.Clear();
    }

    public Task<IReadOnlyDictionary<Guid, CmsImageAsset>> ResolveImagesAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CmsImageAsset>>(
            ids.Distinct().Where(this._images.ContainsKey).ToDictionary(id => id, id => this._images[id]));

    public Task<IReadOnlyDictionary<Guid, CmsAsset>> ResolveAssetsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CmsAsset>>(
            ids.Distinct().Where(this._assets.ContainsKey).ToDictionary(id => id, id => this._assets[id]));
}
