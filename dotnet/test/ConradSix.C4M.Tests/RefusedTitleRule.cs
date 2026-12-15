namespace ConradSix.C4M.Tests;

using ConradSix.C4M;
using ConradSix.C4M.Services;

// Refuses to publish a version titled RefusedTitle, standing in for a host's publication rule. No other title is
// refused, so the rule leaves the other tests alone.
public sealed class RefusedTitleRule(ICmsPageReader reader) : IPublicationRule
{
    public const string RefusedTitle = "Refused by the host";

    public const string Error = "The host refuses this title.";

    public async Task<IReadOnlyList<string>> ValidateAsync(Guid pageId, Guid pageVersionId, CancellationToken cancellationToken) =>
        (await reader.GetVersionAsync(pageVersionId, cancellationToken))?.SeoTitle == RefusedTitle ? [Error] : [];
}
