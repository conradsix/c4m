namespace ConradSix.C4M.Tests.Services;

using System.Diagnostics;
using System.Text.Json;

using AwesomeAssertions;

using ConradSix.C4M;
using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;

public sealed class PageVersionChangeSummaryServiceTests
{
    private static readonly TestDescriber Describer = new();

    [Fact]
    public void Summarize_ShouldDescribeInitialVersionWithMeaningfulBlockLabels()
    {
        var current = Snapshot(
            Block(Guid.NewGuid(), "hero", 1, 1, /*lang=json,strict*/ "{\"title\":\"Reunion Resort Homes\"}"),
            Block(Guid.NewGuid(), "faq", 1, 2, /*lang=json,strict*/ "{\"items\":[{\"question\":\"Where is Reunion Resort?\"}]}"));

        var summary = PageVersionChangeSummaryService.Summarize(null, current, Describer);

        summary.Headline.Should().Be("Initial page version");
        summary.Changes.Should().Contain("Added Hero “Reunion Resort Homes”");
        summary.Changes.Should().Contain("Added FAQ “Where is Reunion Resort?”");
    }

    [Theory]
    [InlineData("Pool heating (on request)")]
    [InlineData("C# and F# {beta} [draft] snake_case: 5 * 3 > 2 ~ 4")]
    [InlineData("Villas <£1000 & R&D_2 #1")]
    public void Summarize_PlainLabel_ShouldKeepItsPunctuation(string title)
    {
        var current = Snapshot(Block(Guid.NewGuid(), "hero", 1, 1, JsonSerializer.Serialize(new { title })));

        var summary = PageVersionChangeSummaryService.Summarize(null, current, Describer);

        summary.Changes.Should().Equal($"Added Hero “{title}”");
    }

    [Theory]
    [InlineData(
        "## Our *story*\n\nWe began in **1999** (in [Orlando](https://example.com/orlando_(fl))).",
        "Our story We began in 1999 (in Orlando).")]
    [InlineData("> A __bold__, _quiet_ and ~~**old**~~ quote", "A bold, quiet and old quote")]
    [InlineData(
        "- First (1)\r\n* Second\r\n+ Third\r\n\r\n* * *\r\n\r\n### ***Both*** at once ###",
        "First (1) Second Third Both at once")]
    [InlineData(
        "[![Pool at dusk](/pool.jpg \"Pool\")](/pool) Run `npm install` at <https://example.com>",
        "Pool at dusk Run npm install at https://example.com")]
    [InlineData("One<br>two <span class=\"note\">three</span> &amp; <b>four</b>: done", "One two three & four: done")]
    [InlineData(
        "\\# Not a heading, \\*not emphasis\\* and \\[not a link\\](x)",
        "# Not a heading, *not emphasis* and [not a link](x)")]
    public void Summarize_MarkdownLabel_ShouldDropOnlyItsSyntax(string markdown, string expected)
    {
        var current = Snapshot(Block(Guid.NewGuid(), "content", 2, 1, JsonSerializer.Serialize(new { markdown })));

        var summary = PageVersionChangeSummaryService.Summarize(null, current, Describer);

        summary.Changes.Should().Equal($"Added Content “{expected}”");
    }

    [Fact]
    public void Summarize_LongMarkdownLabel_ShouldReadOnlyItsStart()
    {
        // Unclosed emphasis makes each delimiter look to the end of its line, so reading all of this would take minutes.
        var markdown = string.Concat(Enumerable.Repeat("**a *", 40_000));
        var current = Snapshot(Block(Guid.NewGuid(), "content", 2, 1, JsonSerializer.Serialize(new { markdown })));
        var watch = Stopwatch.StartNew();

        var summary = PageVersionChangeSummaryService.Summarize(null, current, Describer);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        summary.Changes.Should().ContainSingle().Which.Should().EndWith("…”");
    }

    [Fact]
    public void Summarize_ShouldDescribeSeoAndKnownBlockFieldChanges()
    {
        var previous = Snapshot(
            Block(Guid.NewGuid(), "content", 2, 1, /*lang=json,strict*/ "{\"title\":\"Ownership\",\"markdown\":\"Old copy\"}"));
        var current = Snapshot(
            Block(Guid.NewGuid(), "content", 2, 1, /*lang=json,strict*/ "{\"title\":\"Ownership\",\"markdown\":\"New copy\"}")) with
        {
            Metadata = previous.Metadata with { SeoTitle = "A new SEO title" },
        };

        var summary = PageVersionChangeSummaryService.Summarize(previous, current, Describer);

        summary.Headline.Should().Be("Updated page content and search settings");
        summary.Changes.Should().Contain("SEO title updated");
        summary.Changes.Should().Contain("Updated body copy in Content “Ownership”");
    }

    [Fact]
    public void Summarize_ShouldDistinguishAddedRemovedAndReorderedBlocks()
    {
        var heroId = Guid.NewGuid();
        var contentId = Guid.NewGuid();
        var removedId = Guid.NewGuid();
        var previous = Snapshot(
            Block(heroId, "hero", 1, 1, /*lang=json,strict*/ "{\"title\":\"Hero\"}"),
            Block(contentId, "content", 2, 2, /*lang=json,strict*/ "{\"title\":\"Content\",\"markdown\":\"Copy\"}"),
            Block(removedId, "faq", 1, 3, /*lang=json,strict*/ "{\"title\":\"Old FAQ\",\"items\":[]}"));
        var current = Snapshot(
            Block(contentId, "content", 2, 1, /*lang=json,strict*/ "{\"title\":\"Content\",\"markdown\":\"Copy\"}"),
            Block(heroId, "hero", 1, 2, /*lang=json,strict*/ "{\"title\":\"Hero\"}"),
            Block(Guid.NewGuid(), "search-results-block", 2, 3, /*lang=json,strict*/ "{\"title\":\"Homes\"}"));

        var summary = PageVersionChangeSummaryService.Summarize(previous, current, Describer);

        summary.Changes.Should().Contain("Added Property results “Homes”");
        summary.Changes.Should().Contain("Removed FAQ “Old FAQ”");
        summary.Changes.Should().Contain(change =>
            change.StartsWith("Reordered page sections", StringComparison.Ordinal));
    }

    [Fact]
    public void Summarize_ShouldFallBackForUnknownOrMalformedBlocks()
    {
        var previous = Snapshot(Block(Guid.NewGuid(), "promo-grid", 1, 1, "not-json"));
        var current = Snapshot(Block(Guid.NewGuid(), "promo-grid", 1, 1, "still-not-json"));

        var summary = PageVersionChangeSummaryService.Summarize(previous, current, Describer);

        summary.Changes.Should().Contain("Updated Promo grid");
    }

    [Fact]
    public void Summarize_ShouldIdentifyVersionsWithoutVersionedChanges()
    {
        var blockId = Guid.NewGuid();
        var previous = Snapshot(Block(blockId, "hero", 1, 1, /*lang=json,strict*/ "{\"title\":\"Hero\"}"));
        var current = Snapshot(Block(blockId, "hero", 1, 1, /*lang=json,strict*/ "{\"title\":\"Hero\"}"));

        var summary = PageVersionChangeSummaryService.Summarize(previous, current, Describer);

        summary.Headline.Should().Be("No versioned content changes");
        summary.Changes.Should().BeEmpty();
    }

    private static PageVersionSummarySnapshot Snapshot(params PageVersionSummaryBlock[] blocks) => new(
        new("SEO title", "SEO description", null, true, true),
        blocks);

    private static PageVersionSummaryBlock Block(
        Guid id,
        string typeName,
        int typeVersion,
        int sortOrder,
        string blockData) => new(id, typeName, typeVersion, sortOrder, blockData);

    // Wording a host gives its own blocks, standing in for a host's describer.
    private sealed class TestDescriber : BlockChangeDescriber
    {
        public override string DisplayName(string blockType) => blockType switch
        {
            "faq" => "FAQ",
            "search-results-block" => "Property results",
            _ => base.DisplayName(blockType),
        };

        public override string? Label(string blockType, JsonElement block) =>
            blockType == "faq" && GetString(block, "title") is null &&
            block.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0
                ? GetString(items[0], "question")
                : base.Label(blockType, block);

        public override IReadOnlyList<string> ChangedFields(string blockType, JsonElement previous, JsonElement current) =>
            blockType == "content" && PropertyChanged(previous, current, "markdown") ? ["body copy"] : [];
    }
}
