namespace ConradSix.C4M.Testing;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

public static class C4MTestingBuilderExtensions
{
    // Resolves images and files from a FakeAssetResolver singleton, which tests add them to.
    public static C4MBuilder UseFakeAssetResolver(this C4MBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<FakeAssetResolver>();
        builder.Services.Replace(ServiceDescriptor.Scoped<IAssetResolver>(provider => provider.GetRequiredService<FakeAssetResolver>()));
        return builder;
    }

    // Takes the actor from a FakeActorAccessor singleton, which tests set it on.
    public static C4MBuilder UseFakeActorAccessor(this C4MBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<FakeActorAccessor>();
        builder.Services.Replace(ServiceDescriptor.Scoped<ICmsActorAccessor>(provider => provider.GetRequiredService<FakeActorAccessor>()));
        return builder;
    }

    // Reports changes to a RecordingChangeHandler singleton, which tests read them from.
    public static C4MBuilder UseRecordingChangeHandler(this C4MBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<RecordingChangeHandler>();
        builder.Services.Replace(ServiceDescriptor.Singleton<ICmsChangeHandler>(provider => provider.GetRequiredService<RecordingChangeHandler>()));
        return builder;
    }
}
