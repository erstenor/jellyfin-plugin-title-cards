using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.TitleCards.Configuration;
using Jellyfin.Plugin.TitleCards.Preferences;
using Jellyfin.Plugin.TitleCards.Variants;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TitleCards.Cards;

/// <summary>
/// Builds and saves title cards for home-screen views.
/// </summary>
public sealed class TitleCardService : IDisposable
{
    private readonly IUserManager _userManager;
    private readonly IUserViewManager _userViewManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CandidateSource _candidates;
    private readonly VariantImageStore _store;
    private readonly UserPreferenceStore _preferences;
    private readonly ILogger<TitleCardService> _logger;
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly Lazy<TextDetector> _detector;
    private CardStateStore? _state;

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleCardService"/> class.
    /// </summary>
    /// <param name="userManager">User manager.</param>
    /// <param name="userViewManager">User view manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="providerManager">Provider manager, which refreshes Jellyfin's own images.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="candidates">Candidate source.</param>
    /// <param name="store">Where cards are kept.</param>
    /// <param name="preferences">Per-user choices, which decide the looks to build.</param>
    /// <param name="logger">Logger.</param>
    public TitleCardService(
        IUserManager userManager,
        IUserViewManager userViewManager,
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        IHttpClientFactory httpClientFactory,
        CandidateSource candidates,
        VariantImageStore store,
        UserPreferenceStore preferences,
        ILogger<TitleCardService> logger)
    {
        _userManager = userManager;
        _userViewManager = userViewManager;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _httpClientFactory = httpClientFactory;
        _candidates = candidates;
        _store = store;
        _preferences = preferences;
        _logger = logger;
        // Loaded on first use, so runs with nothing to do never load the model.
        _detector = new Lazy<TextDetector>(() => TextDetector.Create(logger));
    }

    private CardStateStore State => _state ??= new CardStateStore(Plugin.Instance!.DataFolderPath);

    /// <summary>
    /// Builds cards for every view any enabled user sees.
    /// </summary>
    /// <param name="missingOnly">Only card versions not yet built (new views, or looks a user has just chosen).</param>
    /// <param name="progress">Progress, 0 to 100.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(bool missingOnly, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReturnImageSlotsAsync(cancellationToken).ConfigureAwait(false);
            var config = Plugin.Instance!.Configuration;
            var looks = WantedLooks(config);
            var wanted = looks.Select(look => look.Variant).ToList();
            var views = DiscoverViews()
                .Where(entry => !config.ExcludedViewIds.Contains(entry.View.Id))
                .Select(entry => (entry.View, entry.User, Looks: missingOnly ? LooksToBuild(entry.View.Id, looks, wanted) : looks))
                .Where(entry => entry.Looks.Count > 0)
                .ToList();
            if (views.Count == 0)
            {
                progress?.Report(100);
                return;
            }

            var detector = config.EnableTextFilter ? _detector.Value : null;
            for (var index = 0; index < views.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (view, user, viewLooks) = views[index];
                try
                {
                    await BuildCardsAsync(view, user, viewLooks, detector, config.ExcludeSports, merge: missingOnly, cancellationToken).ConfigureAwait(false);
                    if (!missingOnly)
                    {
                        // Versions no one uses any more (a style everyone has moved on from).
                        foreach (var variant in _store.Variants(view.Id).Except(wanted))
                        {
                            _store.Delete(view.Id, variant);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Title Cards: failed to build the card for {View}", view.Name);
                }

                progress?.Report(100.0 * (index + 1) / views.Count);
            }
        }
        finally
        {
            _runLock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _runLock.Dispose();
        if (_detector.IsValueCreated)
        {
            _detector.Value.Dispose();
        }
    }

    /// <summary>
    /// Every home-screen view any enabled user sees, once each, with a user who can see it.
    /// </summary>
    /// <remarks>
    /// Users with grouped folders get combined views (one per combination of grouped libraries),
    /// while other users see the libraries themselves, so all of them need cards.
    /// </remarks>
    /// <returns>Views and users.</returns>
    private List<(Folder View, User User)> DiscoverViews()
    {
        var views = new Dictionary<Guid, (Folder, User)>();
        foreach (var user in _userManager.GetUsers().Where(user => !user.HasPermission(PermissionKind.IsDisabled)))
        {
            foreach (var view in _userViewManager.GetUserViews(new UserViewQuery { User = user }))
            {
                views.TryAdd(view.Id, (view, user));
            }
        }

        return [.. views.Values];
    }

    /// <summary>
    /// The looks someone needs: every enabled user's who sees cards, and the server default (for
    /// users who haven't chosen, and new ones). Each with its uncropped version, which stands in
    /// where cropping would change nothing.
    /// </summary>
    /// <param name="config">The plugin settings.</param>
    /// <returns>The looks, each once.</returns>
    private List<CardLook> WantedLooks(PluginConfiguration config)
    {
        var looks = new List<CardLook> { config.GetDefaultLook() };
        foreach (var user in _userManager.GetUsers().Where(user => !user.HasPermission(PermissionKind.IsDisabled)))
        {
            if (_preferences.ShowsTitleCards(user.Id, config.ShowTitleCardsByDefault))
            {
                looks.Add(_preferences.LookFor(user.Id, config));
            }
        }

        return [.. looks.SelectMany(look => new[] { look.Uncropped, look }).Distinct()];
    }

    private List<CardLook> LooksToBuild(Guid viewId, List<CardLook> looks, List<string> wanted)
    {
        var missing = State.VariantsToBuild(viewId, wanted, variant => _store.TagFor(viewId, variant) is not null);
        return [.. looks.Where(look => missing.Contains(look.Variant))];
    }

    private async Task BuildCardsAsync(Folder view, User user, IReadOnlyList<CardLook> looks, TextDetector? detector, bool excludeSports, bool merge, CancellationToken cancellationToken)
    {
        var title = view.Name;
        var missing = CardRenderer.MissingCharacters(title);
        if (missing.Count > 0)
        {
            _logger.LogWarning("Title Cards: {View}: no installed font has {Characters}; they will show as boxes until a font with them is installed", title, string.Join(" ", missing));
        }

        IReadOnlyList<CardCandidate>? backdrops = null;
        IReadOnlyList<CardCandidate>? posters = null;
        IReadOnlyList<CardCandidate> CandidatesFor(CardStyle style) => CardStyles.Info(style).UsesPosters
            ? posters ??= _candidates.ForView(view, user, excludeSports, posters: true)
            : backdrops ??= _candidates.ForView(view, user, excludeSports);

        using var images = new CardImages(_httpClientFactory, detector, _logger);
        var band = CardRenderer.TitleBand(title);
        var seed = view.Id.GetHashCode();
        var attempted = new List<string>();
        var built = new List<string>();
        var failed = new List<string>();
        IReadOnlyList<string> tiles = [];

        foreach (var group in looks.GroupBy(look => look.Style))
        {
            var style = group.Key;
            var candidates = CandidatesFor(style);
            // A cover is used only where its lettering clears the title both shown whole and cropped,
            // so the two versions of the card show the same artwork. Cards without the title can use
            // any image, but share the titled card's where there is one.
            var titled = group.Any(look => look.ShowTitle) ? CardStyleRenderer.Pick(style, candidates, images, band, seed) : null;
            StyledPick? plain = null;
            if (group.Any(look => !look.ShowTitle))
            {
                plain = titled is { IsEmpty: false } ? titled : CardStyleRenderer.Pick(style, candidates, images, null, seed);
            }

            foreach (var (showTitle, pick) in new[] { (true, titled), (false, plain) })
            {
                if (pick is null)
                {
                    continue;
                }

                var whole = new CardLook(style, false, showTitle);
                var cropped = whole with { CropToFill = true };
                var wantCropped = group.Contains(cropped);
                attempted.Add(whole.Variant);
                if (wantCropped)
                {
                    attempted.Add(cropped.Variant);
                }

                if (pick.IsEmpty)
                {
                    // The previous card of this look, if any, is kept.
                    failed.Add(CardStyles.Info(style).Label + (showTitle ? string.Empty : " without title"));
                    continue;
                }

                await SaveAsync(view.Id, whole, pick, images, title, cancellationToken).ConfigureAwait(false);
                built.Add(whole.Variant);
                if (wantCropped && pick.CropChangesIt(images))
                {
                    await SaveAsync(view.Id, cropped, pick, images, title, cancellationToken).ConfigureAwait(false);
                    built.Add(cropped.Variant);
                }
                else if (wantCropped)
                {
                    // Nothing to crop (backdrops fill their slots already): the whole version stands in.
                    _store.Delete(view.Id, cropped.Variant);
                }

                if (tiles.Count == 0)
                {
                    tiles = [.. pick.Slots.Select(slot => slot.Candidate.Name)];
                }
            }
        }

        var count = Math.Max(backdrops?.Count ?? 0, posters?.Count ?? 0);
        State.Record(view, tiles, count, attempted, built, merge);
        if (built.Count > 0)
        {
            _logger.LogInformation("Title Cards: {View}: saved {Variants} [{Tiles}]", title, string.Join(", ", built), string.Join(", ", tiles));
        }

        if (failed.Count > 0)
        {
            _logger.LogInformation(
                "Title Cards: {View}: no images clear the title, or too few, for {Styles} ({Count} candidates); its current card (or Jellyfin's image) is kept for those",
                title,
                string.Join(", ", failed),
                count);
        }
    }

    private async Task SaveAsync(Guid viewId, CardLook look, StyledPick pick, CardImages images, string title, CancellationToken cancellationToken)
    {
        using var card = CardStyleRenderer.Render(pick, images, look.ShowTitle ? title : null, look.CropToFill);
        await _store.SaveAsync(viewId, look.Variant, CardRenderer.EncodePng(card), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Versions before 0.2 saved cards into views' own image slots, where Jellyfin then stopped
    /// refreshing its images. Removes those cards (only where the slot still holds the card the
    /// plugin saved) and lets Jellyfin rebuild its own images. Runs once.
    /// </summary>
    private async Task ReturnImageSlotsAsync(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance!;
        if (plugin.Configuration.ImageSlotsReturned)
        {
            return;
        }

        foreach (var (viewId, imagePath, imageModified) in State.CardsInImageSlots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var view = _libraryManager.GetItemById(viewId);
                var image = view?.GetImageInfo(ImageType.Primary, 0);
                if (view is not null && image is not null
                    && string.Equals(image.Path, imagePath, StringComparison.Ordinal)
                    && image.DateModified == imageModified)
                {
                    await view.DeleteImageAsync(ImageType.Primary, 0).ConfigureAwait(false);
                    _providerManager.QueueRefresh(
                        view.Id,
                        new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { ImageRefreshMode = MetadataRefreshMode.Default },
                        RefreshPriority.High);
                    _logger.LogInformation("Title Cards: {View}: returned its image to Jellyfin", view.Name);
                }

                State.ForgetImageSlot(viewId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Title Cards: could not return the image of view {ViewId} to Jellyfin", viewId);
            }
        }

        plugin.Configuration.ImageSlotsReturned = true;
        plugin.SaveConfiguration();
    }
}
