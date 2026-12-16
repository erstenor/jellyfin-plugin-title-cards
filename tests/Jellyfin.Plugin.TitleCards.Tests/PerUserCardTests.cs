using Jellyfin.Plugin.TitleCards.Cards;
using Jellyfin.Plugin.TitleCards.Preferences;
using Jellyfin.Plugin.TitleCards.Variants;
using Jellyfin.Plugin.TitleCards.Web;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.TitleCards.Tests;

public sealed class PerUserCardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "titlecards-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private VariantImageStore Store() => new(() => Path.Combine(_root, "images"));

    [Fact]
    public async Task SavedCardIsFoundByItsTag()
    {
        var store = Store();
        var viewId = Guid.NewGuid();

        await store.SaveAsync(viewId, VariantImageStore.Card, [1, 2, 3], CancellationToken.None);
        var tag = store.TagFor(viewId, VariantImageStore.Card);

        Assert.NotNull(tag);
        Assert.True(VariantImageStore.TryParseTag(tag, out var variant));
        Assert.Equal(VariantImageStore.Card, variant);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(store.Find(viewId, variant)!));
    }

    [Fact]
    public async Task ReplacingACardChangesItsTag()
    {
        var store = Store();
        var viewId = Guid.NewGuid();
        await store.SaveAsync(viewId, VariantImageStore.Card, [1], CancellationToken.None);
        var first = store.TagFor(viewId, VariantImageStore.Card);
        await store.SaveAsync(viewId, VariantImageStore.Card, [2], CancellationToken.None);
        var second = store.TagFor(viewId, VariantImageStore.Card);
        await store.SaveAsync(viewId, VariantImageStore.Card, [2], CancellationToken.None);

        Assert.NotEqual(first, second);
        Assert.Equal(second, store.TagFor(viewId, VariantImageStore.Card)); // same image, same tag
    }

    [Fact]
    public async Task ACardInUseIsReplacedOnceItIsReleased()
    {
        var store = Store();
        var viewId = Guid.NewGuid();
        await store.SaveAsync(viewId, VariantImageStore.Card, [1], CancellationToken.None);

        // A reader without delete sharing (as on Windows while a client downloads the card)
        // blocks the replace until it lets go.
        var reader = new FileStream(store.Find(viewId, VariantImageStore.Card)!, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(500).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);
        await store.SaveAsync(viewId, VariantImageStore.Card, [2], CancellationToken.None);
        await release;

        Assert.Equal([2], File.ReadAllBytes(store.Find(viewId, VariantImageStore.Card)!));
    }

    [Fact]
    public async Task DeletedCardsHaveNoTag()
    {
        var store = Store();
        var viewId = Guid.NewGuid();
        await store.SaveAsync(viewId, VariantImageStore.Card, [1], CancellationToken.None);

        store.DeleteAll(viewId);

        Assert.Null(store.TagFor(viewId, VariantImageStore.Card));
        Assert.Null(store.TagFor(Guid.NewGuid(), VariantImageStore.Card));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("8d2f0a6c1e4b9f7a3c5d")] // an ordinary Jellyfin tag
    [InlineData("tc-")]
    [InlineData("tc--1a")]
    [InlineData("tc-../../etc-1a")]
    [InlineData("tc-Card-1a")]
    public void OtherTagsAreNotThePlugins(string? tag)
        => Assert.False(VariantImageStore.TryParseTag(tag, out _));

    [Fact]
    public async Task ViewsWithCardsGetTheCardTagAndOtherItemsAreLeftAlone()
    {
        var store = Store();
        var withCard = Guid.NewGuid();
        var excluded = Guid.NewGuid();
        await store.SaveAsync(withCard, VariantImageStore.Card, [1], CancellationToken.None);
        await store.SaveAsync(excluded, VariantImageStore.Card, [1], CancellationToken.None);
        var filter = new VariantImageFilter(store, new UserPreferenceStore(() => Path.Combine(_root, "prefs.json")), NullLogger<VariantImageFilter>.Instance);
        var view = new BaseItemDto
        {
            Id = withCard,
            ImageTags = new Dictionary<ImageType, string> { [ImageType.Primary] = "jellyfin" },
            ImageBlurHashes = new Dictionary<ImageType, Dictionary<string, string>> { [ImageType.Primary] = new() { ["jellyfin"] = "hash" } },
        };
        var liveTv = new BaseItemDto { Id = withCard };
        var excludedView = new BaseItemDto { Id = excluded, ImageTags = new Dictionary<ImageType, string> { [ImageType.Primary] = "jellyfin" } };
        var movie = new BaseItemDto { Id = Guid.NewGuid(), ImageTags = new Dictionary<ImageType, string> { [ImageType.Primary] = "movie" } };

        filter.ApplyCards([view, liveTv, excludedView, movie], [excluded], CardLook.Default);

        Assert.StartsWith("tc-card-", view.ImageTags[ImageType.Primary], StringComparison.Ordinal);
        Assert.False(view.ImageBlurHashes.ContainsKey(ImageType.Primary));
        Assert.StartsWith("tc-card-", liveTv.ImageTags![ImageType.Primary], StringComparison.Ordinal); // views without an image of their own get one
        Assert.Equal("jellyfin", excludedView.ImageTags[ImageType.Primary]);
        Assert.Equal("movie", movie.ImageTags[ImageType.Primary]);
    }

    [Fact]
    public async Task CropUsersGetTheCroppedCardWhereThereIsOne()
    {
        var store = Store();
        var books = Guid.NewGuid();
        var movies = Guid.NewGuid();
        await store.SaveAsync(books, VariantImageStore.Card, [1], CancellationToken.None);
        await store.SaveAsync(books, VariantImageStore.CroppedCard, [2], CancellationToken.None);
        await store.SaveAsync(movies, VariantImageStore.Card, [3], CancellationToken.None);
        var filter = new VariantImageFilter(store, new UserPreferenceStore(() => Path.Combine(_root, "prefs.json")), NullLogger<VariantImageFilter>.Instance);
        BaseItemDto Dto(Guid id) => new() { Id = id, ImageTags = new Dictionary<ImageType, string> { [ImageType.Primary] = "jellyfin" } };

        var (wholeBooks, wholeMovies) = (Dto(books), Dto(movies));
        filter.ApplyCards([wholeBooks, wholeMovies], [], CardLook.Default);
        var (croppedBooks, croppedMovies) = (Dto(books), Dto(movies));
        filter.ApplyCards([croppedBooks, croppedMovies], [], new CardLook(CardStyle.Grid, true, true));

        Assert.Equal(store.TagFor(books, VariantImageStore.Card), wholeBooks.ImageTags![ImageType.Primary]);
        Assert.Equal(store.TagFor(books, VariantImageStore.CroppedCard), croppedBooks.ImageTags![ImageType.Primary]);
        Assert.NotEqual(wholeBooks.ImageTags[ImageType.Primary], croppedBooks.ImageTags[ImageType.Primary]);
        // Nothing to crop: both get the one card.
        Assert.Equal(wholeMovies.ImageTags![ImageType.Primary], croppedMovies.ImageTags![ImageType.Primary]);
    }

    [Fact]
    public async Task DeletingTheCroppedCardLeavesTheCard()
    {
        var store = Store();
        var view = Guid.NewGuid();
        await store.SaveAsync(view, VariantImageStore.Card, [1], CancellationToken.None);
        await store.SaveAsync(view, VariantImageStore.CroppedCard, [2], CancellationToken.None);

        store.Delete(view, VariantImageStore.CroppedCard);

        Assert.Null(store.TagFor(view, VariantImageStore.CroppedCard));
        Assert.NotNull(store.TagFor(view, VariantImageStore.Card));
    }

    [Fact]
    public void PreferenceChangesMergeAndResetReturnsToTheDefault()
    {
        var current = new UserPreference { ShowTitleCards = false, CropToFill = true };

        // An update naming one field leaves the other alone (e.g. an older web script).
        var showOnly = new Jellyfin.Plugin.TitleCards.Api.PreferenceRequest { ShowTitleCards = true }.ApplyTo(current);
        Assert.Equal((true, true), (showOnly.ShowTitleCards, showOnly.CropToFill));

        var reset = new Jellyfin.Plugin.TitleCards.Api.PreferenceRequest { Reset = ["CropToFill"] }.ApplyTo(current);
        Assert.Equal((false, (bool?)null), (reset.ShowTitleCards, reset.CropToFill));
    }

    [Theory]
    [InlineData(1920, 1080, 480, 270, false)] // backdrop in a quarter tile: cropped either way
    [InlineData(1000, 1000, 480, 270, true)]  // square album cover
    [InlineData(600, 900, 480, 270, true)]    // portrait book cover
    [InlineData(1000, 1000, 480, 540, false)] // square cover in a two-tile half: close enough to crop anyway
    public void CroppingOnlyChangesCoversFarFromTheTileShape(int width, int height, int tileWidth, int tileHeight, bool changes)
        => Assert.Equal(changes, Jellyfin.Plugin.TitleCards.Cards.CardRenderer.CropChangesFit((width, height), (tileWidth, tileHeight)));

    [Fact]
    public void CardsFromEarlierFormatsAreRebuiltOnce()
    {
        var path = Path.Combine(_root, "title-cards-state.json");
        var old = Guid.NewGuid();
        Directory.CreateDirectory(_root);
        File.WriteAllText(path, "{\"" + old + "\": {\"Title\": \"Books\", \"Tiles\": [\"A\"], \"Candidates\": 10, \"Format\": 2}}");
        var state = new CardStateStore(_root);

        Assert.Equal(["card"], state.VariantsToBuild(old, ["card"], _ => true));
        state.Record(new MediaBrowser.Controller.Entities.Folder { Id = old, Name = "Books" }, ["A"], 10, ["card"], ["card"]);
        Assert.Empty(state.VariantsToBuild(old, ["card"], _ => true));
    }

    [Fact]
    public void PreferencesPersistAndUnsetFollowsTheServerDefault()
    {
        var path = Path.Combine(_root, "prefs.json");
        var user = Guid.NewGuid();
        var store = new UserPreferenceStore(() => path);

        Assert.True(store.ShowsTitleCards(user, serverDefault: true));
        store.Set(user, new UserPreference { ShowTitleCards = false });
        Assert.DoesNotContain("IsUnset", File.ReadAllText(path), StringComparison.Ordinal); // computed, not saved

        var reloaded = new UserPreferenceStore(() => path);
        Assert.False(reloaded.ShowsTitleCards(user, serverDefault: true));
        reloaded.Set(user, new UserPreference { ShowTitleCards = null });
        Assert.False(new UserPreferenceStore(() => path).ShowsTitleCards(user, serverDefault: false));
        Assert.True(new UserPreferenceStore(() => path).ShowsTitleCards(user, serverDefault: true));
    }

    [Fact]
    public void NewViewsNeedEveryLook()
    {
        var state = new CardStateStore(_root);
        Assert.Equal(["card", "fanplain"], state.VariantsToBuild(Guid.NewGuid(), ["card", "fanplain"], _ => true));
    }

    [Fact]
    public void EmptyViewsAreRetriedButRejectedOnesWaitForTheNightlyRefresh()
    {
        var state = new CardStateStore(_root);
        var empty = new MediaBrowser.Controller.Entities.Folder { Id = Guid.NewGuid(), Name = "New library" };
        var rejected = new MediaBrowser.Controller.Entities.Folder { Id = Guid.NewGuid(), Name = "Logos everywhere" };
        var carded = new MediaBrowser.Controller.Entities.Folder { Id = Guid.NewGuid(), Name = "Movies" };

        state.Record(empty, [], 0, ["card"], []);
        state.Record(rejected, [], 40, ["card"], []);
        state.Record(carded, ["A", "B"], 40, ["card"], ["card"]);

        Assert.Equal(["card"], state.VariantsToBuild(empty.Id, ["card"], _ => false));
        Assert.Empty(state.VariantsToBuild(rejected.Id, ["card"], _ => false));
        Assert.Empty(state.VariantsToBuild(carded.Id, ["card"], _ => true));
        Assert.Equal(["card"], state.VariantsToBuild(carded.Id, ["card"], _ => false)); // its card was deleted
    }

    [Fact]
    public void ANewlyChosenLookIsBuiltOnceAndAddedToTheRecord()
    {
        var state = new CardStateStore(_root);
        var movies = new MediaBrowser.Controller.Entities.Folder { Id = Guid.NewGuid(), Name = "Movies" };
        state.Record(movies, ["A"], 40, ["card"], ["card"]);

        // A user picks the fan without the title; only that is missing.
        Assert.Equal(["fanplain"], state.VariantsToBuild(movies.Id, ["card", "fanplain"], _ => true));
        state.Record(movies, ["B"], 40, ["fanplain"], ["fanplain"], merge: true);
        Assert.Empty(state.VariantsToBuild(movies.Id, ["card", "fanplain"], _ => true));

        // A look that couldn't be filled waits for the nightly refresh instead of being retried.
        state.Record(movies, [], 40, ["posterwall"], [], merge: true);
        Assert.Empty(state.VariantsToBuild(movies.Id, ["card", "fanplain", "posterwall"], _ => true));
        Assert.Equal(["card"], state.VariantsToBuild(movies.Id, ["card", "fanplain"], variant => variant != "card"));
    }

    [Fact]
    public async Task UsersGetTheirLookOrTheNearestCardTheViewHas()
    {
        var store = Store();
        var movies = Guid.NewGuid();
        await store.SaveAsync(movies, "card", [1], CancellationToken.None);
        await store.SaveAsync(movies, "fanplain", [2], CancellationToken.None);
        await store.SaveAsync(movies, "cardplain", [3], CancellationToken.None);
        var filter = new VariantImageFilter(store, new UserPreferenceStore(() => Path.Combine(_root, "prefs.json")), NullLogger<VariantImageFilter>.Instance);
        string TagFor(CardLook look)
        {
            var dto = new BaseItemDto { Id = movies, ImageTags = new Dictionary<ImageType, string> { [ImageType.Primary] = "jellyfin" } };
            filter.ApplyCards([dto], [], look);
            return dto.ImageTags[ImageType.Primary];
        }

        Assert.Equal(store.TagFor(movies, "fanplain"), TagFor(new CardLook(CardStyle.Fan, false, false)));
        Assert.Equal(store.TagFor(movies, "fanplain"), TagFor(new CardLook(CardStyle.Fan, true, false))); // nothing to crop
        Assert.Equal(store.TagFor(movies, "cardplain"), TagFor(new CardLook(CardStyle.Scatter, false, false))); // not built yet
        Assert.Equal(store.TagFor(movies, "card"), TagFor(new CardLook(CardStyle.Scatter, false, true)));
    }

    [Fact]
    public void LooksCombineUserChoicesWithServerDefaults()
    {
        var preferences = new UserPreferenceStore(() => Path.Combine(_root, "prefs.json"));
        var config = new Jellyfin.Plugin.TitleCards.Configuration.PluginConfiguration { DefaultStyle = "scatter", ShowTitleByDefault = false, CropToFill = true };
        var user = Guid.NewGuid();

        Assert.Equal(new CardLook(CardStyle.Scatter, true, false), preferences.LookFor(user, config));
        preferences.Set(user, new UserPreference { Style = "fan", ShowTitle = true });
        Assert.Equal(new CardLook(CardStyle.Fan, true, true), preferences.LookFor(user, config));

        // An unknown style (say, from a newer version) follows the server default.
        preferences.Set(user, new UserPreference { Style = "hologram" });
        Assert.Equal(CardStyle.Scatter, preferences.LookFor(user, config).Style);
        config.DefaultStyle = "nonsense";
        Assert.Equal(CardStyle.Grid, preferences.LookFor(user, config).Style);
    }

    [Fact]
    public void SettingsSerializeTheWayJellyfinStoresAndServesThem()
    {
        var config = new Jellyfin.Plugin.TitleCards.Configuration.PluginConfiguration { DefaultStyle = "fan", ShowTitleByDefault = false };

        // The settings page reads them as JSON (a computed look in here once broke that with a cycle)...
        var json = System.Text.Json.JsonSerializer.Serialize(config);
        var fromJson = System.Text.Json.JsonSerializer.Deserialize<Jellyfin.Plugin.TitleCards.Configuration.PluginConfiguration>(json)!;
        Assert.Equal(("fan", false), (fromJson.DefaultStyle, fromJson.ShowTitleByDefault));

        // ...and Jellyfin keeps them on disk as XML.
        var xml = new System.Xml.Serialization.XmlSerializer(typeof(Jellyfin.Plugin.TitleCards.Configuration.PluginConfiguration));
        using var writer = new StringWriter();
        xml.Serialize(writer, config);
        using var reader = new StringReader(writer.ToString());
        var fromXml = (Jellyfin.Plugin.TitleCards.Configuration.PluginConfiguration)xml.Deserialize(reader)!;
        Assert.Equal(new CardLook(CardStyle.Fan, false, false), fromXml.GetDefaultLook());
    }

    [Fact]
    public void TheSettingsPageWarnsOnlyWhileTheLatestBrowserFoundNoPlaceForTheChoices()
    {
        var status = new WebClientStatus();
        Assert.False(status.IsMissing);

        status.Report(shown: false, detail: "web 12.5.0; React page; fields: language");
        Assert.True(status.IsMissing);
        Assert.StartsWith("web 12.5.0", status.MissingDetail, StringComparison.Ordinal);

        Thread.Sleep(20);
        status.Report(shown: true, detail: null);
        Assert.False(status.IsMissing); // seen working since
    }

    [Fact]
    public void StyleRequestsAreValidatedAndNormalised()
    {
        var current = new UserPreference { Style = "grid", ShowTitle = false };
        Assert.False(new Jellyfin.Plugin.TitleCards.Api.PreferenceRequest { Style = "hologram" }.IsValid);

        var fan = new Jellyfin.Plugin.TitleCards.Api.PreferenceRequest { Style = "Fan" }.ApplyTo(current);
        Assert.Equal(("fan", (bool?)false), (fan.Style, fan.ShowTitle));

        var reset = new Jellyfin.Plugin.TitleCards.Api.PreferenceRequest { Reset = ["Style", "ShowTitle"] }.ApplyTo(current);
        Assert.True(reset.IsUnset);
    }

    [Fact]
    public async Task StoredVariantsAreListed()
    {
        var store = Store();
        var view = Guid.NewGuid();
        await store.SaveAsync(view, "card", [1], CancellationToken.None);
        await store.SaveAsync(view, "fancrop", [2], CancellationToken.None);

        Assert.Equal(["card", "fancrop"], store.Variants(view).Order());
        Assert.Empty(store.Variants(Guid.NewGuid()));
    }

    [Theory]
    // The shared "index.html" pipeline is also matched as a pattern against chunks like these.
    [InlineData("\"use strict\";(self.webpackChunk=self.webpackChunk||[]).push([[94889],{16343:function(e,a,d){a.default='<div id=\"homeScreenPreferencesPage\"></div>'}}]);")]
    [InlineData("var t='<html><body></body></html>';")]
    [InlineData("<div>template</div></body>")]
    public void OnlyHtmlPagesAreChanged(string contents)
        => Assert.Equal(contents, WebClientInjection.AddScript(new TransformationContents { Contents = contents }));

    [Fact]
    public void ScriptIsAddedToIndexHtmlOnce()
    {
        var once = WebClientInjection.AddScript(new TransformationContents { Contents = "<!doctype html><html><body><div></div></body></html>" });
        var twice = WebClientInjection.AddScript(new TransformationContents { Contents = once });

        Assert.Contains("TitleCards/ClientScript?v=", once, StringComparison.Ordinal);
        Assert.EndsWith(WebClientInjection.ScriptTag + "</body></html>", once, StringComparison.Ordinal);
        Assert.Matches(@"ClientScript\?v=\d+\.\d+\.\d+\.\d+""", once); // the plugin version, so an update changes the address
        Assert.Equal(once, twice);
    }
}
