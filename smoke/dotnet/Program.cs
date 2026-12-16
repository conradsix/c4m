using System.Net;
using System.Reflection;
using System.Text.Json;

using ConradSix.C4M;
using ConradSix.C4M.Testing;

using FastEndpoints;

using Microsoft.AspNetCore.TestHost;

using Npgsql;

var connectionString = Environment.GetEnvironmentVariable("C4M_CONNECTION_STRING")
    ?? throw new InvalidOperationException("C4M_CONNECTION_STRING is required.");
var expectedVersion = Environment.GetEnvironmentVariable("C4M_PACKAGE_VERSION");
foreach (var assembly in new[] { typeof(C4MEndpoints).Assembly, typeof(C4MTestData).Assembly })
{
    Require(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] == expectedVersion,
        $"The installed {assembly.GetName().Name} assembly does not carry version {expectedVersion}.");
}

C4MTestPage page;
await using (var first = CreateHost())
{
    await first.MigrateC4MAsync();
    await first.StartAsync();
    var data = first.Services.GetRequiredService<C4MTestData>();
    var blockTypeId = await data.AddBlockTypeAsync("package-consumer");
    page = await data.AddPageAsync("package-consumer", published: true, withVersion: true);
    await CheckPageAsync(first);

    // An unsaved version is shown as delivery would show it, and nothing is saved.
    using (var client = first.GetTestClient())
    {
        using var preview = await client.PostAsJsonAsync($"/pages/{page.Id}/preview", new
        {
            blocks = new[] { new { blockData = """{"text":"Unsaved"}""", blockTypeId } },
        });
        Require(preview.StatusCode == HttpStatusCode.OK, $"Preview failed: {await preview.Content.ReadAsStringAsync()}");
        using var previewed = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        using var block = JsonDocument.Parse(previewed.RootElement.GetProperty("blocks")[0].GetProperty("blockData").GetString()!);
        Require(block.RootElement.GetProperty("text").GetString() == "Unsaved", "The preview did not show the unsaved block.");
        Require(await data.CountVersionsAsync(page.Id) == 1, "The preview saved a version.");
    }

    // A folder is never delivered, but a published page beneath it is.
    var folder = await data.AddFolderAsync("package-folder");
    await data.AddPageAsync("guide", folder.Id, published: true, withVersion: true);
    using (var client = first.GetTestClient())
    {
        using var beneath = await client.GetAsync("/pages/by-path?path=/package-folder/guide");
        Require(beneath.StatusCode == HttpStatusCode.OK, "A published page beneath a folder was not delivered.");
        using var folderPath = await client.GetAsync("/pages/by-path?path=/package-folder");
        Require(folderPath.StatusCode == HttpStatusCode.NotFound, "A folder was delivered.");
    }

    var assets = first.Services.GetRequiredService<FakeAssetResolver>();
    var image = assets.Add();
    var resolved = await first.Services.GetRequiredService<IAssetResolver>()
        .ResolveImagesAsync([image.Id], CancellationToken.None);
    Require(resolved.ContainsKey(image.Id), "The packaged asset resolver was not registered.");
    var file = assets.AddAsset();
    var files = await first.Services.GetRequiredService<IAssetResolver>()
        .ResolveAssetsAsync([file.Id], CancellationToken.None);
    Require(files.ContainsKey(file.Id), "The packaged asset resolver resolves no files.");
    await first.StopAsync();
}

// A new host over the same database must find the original page without applying the baseline again. This one
// configures editor reads and writes apart, and names who makes each change.
await using (var second = CreateHost(declaredAccess: true))
{
    await second.MigrateC4MAsync();
    await second.StartAsync();
    await CheckPageAsync(second);
    second.Services.GetRequiredService<FakeActorAccessor>().Actor = new CmsActor("package-consumer", "Package Consumer");
    using var client = second.GetTestClient();
    using var unpublished = await client.PostAsJsonAsync($"/pages/{page.Id}/unpublish", new
    {
        expectedCurrentPageVersionId = page.CurrentVersionId,
        expectedIsPublished = true,
    });
    Require(unpublished.StatusCode == HttpStatusCode.NoContent, $"Unpublish failed: {await unpublished.Content.ReadAsStringAsync()}");
    Require(second.Services.GetRequiredService<RecordingChangeHandler>().Changes.Count > 0, "The change handler received no notification.");
    using var hidden = await client.GetAsync("/pages/by-path?path=/package-consumer");
    Require(hidden.StatusCode == HttpStatusCode.NotFound, "An unpublished page was delivered.");
    using var pageHistory = await client.GetAsync($"/pages/{page.Id}/history");
    pageHistory.EnsureSuccessStatusCode();
    using (var changes = JsonDocument.Parse(await pageHistory.Content.ReadAsStringAsync()))
    {
        var publication = changes.RootElement.GetProperty("publications")[0];
        Require(publication.GetProperty("actor").GetProperty("id").GetString() == "package-consumer", "The unpublication did not record who made it.");
    }

    await second.Services.GetRequiredService<C4MTestData>().ResetAsync();
    using var pages = await client.GetAsync("/pages");
    pages.EnsureSuccessStatusCode();
    using var document = JsonDocument.Parse(await pages.Content.ReadAsStringAsync());
    Require(document.RootElement.GetProperty("total").GetInt32() == 0, "The testing package did not clear the engine's tables.");
    await second.StopAsync();
}

await using var connection = new NpgsqlConnection(connectionString);
await connection.OpenAsync();
await using var history = new NpgsqlCommand(
    """
    SELECT string_agg(migration_id, ',' ORDER BY migration_id) FROM cms."__EFMigrationsHistory"
    """, connection);
Require(
    (string?)await history.ExecuteScalarAsync()
        == "20261029180539_InitialCreate,20261214140915_PageMetadata,20261215142534_PageFolders,20261216150159_Authorship",
    "The packaged migration history changed.");
Console.WriteLine($"Installed C4M packages passed on {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}.");

WebApplication CreateHost(bool declaredAccess = false)
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.WebHost.UseTestServer();
    builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.Services
        .AddC4M(c4m =>
        {
            c4m.UsePostgres(_ => connectionString).UseFakeAssetResolver().UseRecordingChangeHandler();
            if (declaredAccess)
            {
                c4m.UseFakeActorAccessor();
            }
        })
        .AddC4MTesting()
        .AddAuthorization()
        .AddFastEndpoints(options =>
        {
            options.DisableAutoDiscovery = true;
            options.Assemblies = [C4MEndpoints.Assembly];
        });
    var app = builder.Build();
    app.UseAuthorization().UseFastEndpoints(options => options.Endpoints.Configurator = endpoint =>
    {
        if (declaredAccess)
        {
            endpoint.ConfigureCmsEndpoint(
                editorRead: definition => definition.AllowAnonymous(),
                editorWrite: definition => definition.AllowAnonymous(),
                delivery: definition => definition.AllowAnonymous());
        }
        else
        {
            endpoint.ConfigureCmsEndpoint(
                editor: definition => definition.AllowAnonymous(),
                delivery: definition => definition.AllowAnonymous());
        }
    });
    return app;
}

async Task CheckPageAsync(WebApplication app)
{
    using var client = app.GetTestClient();
    using var response = await client.GetAsync("/pages/by-path?path=/package-consumer");
    response.EnsureSuccessStatusCode();
    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Require(document.RootElement.GetProperty("pageId").GetGuid() == page.Id, "The installed engine did not return the seeded page.");
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
