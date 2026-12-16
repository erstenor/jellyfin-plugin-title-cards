using System.Text.Json;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.TitleCards.Cards;

/// <summary>
/// What the plugin last did for a view.
/// </summary>
public sealed class CardRecord
{
    /// <summary>Gets or sets the view name at the time.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the names of the items in the tiles.</summary>
    public string[] Tiles { get; set; } = [];

    /// <summary>
    /// Gets or sets the view's Primary image path after a version before 0.2 saved the card into
    /// it; null once that image has been handed back to Jellyfin (0.2 keeps cards to itself).
    /// </summary>
    public string? ImagePath { get; set; }

    /// <summary>Gets or sets that image's modification time.</summary>
    public DateTime? ImageModified { get; set; }

    /// <summary>Gets or sets a value indicating whether no card could be built (the image was left alone).</summary>
    public bool Skipped { get; set; }

    /// <summary>Gets or sets how many candidate images the view had.</summary>
    public int Candidates { get; set; }

    /// <summary>
    /// Gets or sets the card format the view was built with (<see cref="CardStateStore.CurrentFormat"/>);
    /// older cards are rebuilt once.
    /// </summary>
    public int Format { get; set; }

    /// <summary>
    /// Gets or sets the card versions (<see cref="CardLook.Variant"/> names) the plugin has tried
    /// to build for the view in the current format, whether or not it could.
    /// </summary>
    public string[] Attempted { get; set; } = [];

    /// <summary>Gets or sets the card versions it saved.</summary>
    public string[] Built { get; set; } = [];

    /// <summary>Gets or sets when the view was last handled.</summary>
    public DateTime CheckedAt { get; set; }
}

/// <summary>
/// Remembers what the plugin last did for each view, so the missing-cards check can tell new
/// views from ones already handled.
/// </summary>
public sealed class CardStateStore
{
    /// <summary>
    /// The current card format. 1: per-user cards (0.2). 2: every card drawn with covers whole,
    /// plus a cropped version where cropping changes it (0.3). 3: card styles, built for the looks
    /// users have chosen (0.4).
    /// </summary>
    public const int CurrentFormat = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private Dictionary<Guid, CardRecord>? _records;

    /// <summary>
    /// Initializes a new instance of the <see cref="CardStateStore"/> class.
    /// </summary>
    /// <param name="dataFolder">The plugin's data folder.</param>
    public CardStateStore(string dataFolder) => _path = Path.Combine(dataFolder, "title-cards-state.json");

    /// <summary>
    /// Which of the wanted card versions a view still needs: those never tried for it, and those
    /// saved but since deleted; every one when the view is new, was built in an older format, or
    /// was empty when last checked (a new library is usually seen before its first scan fills it).
    /// Versions tried without success (all images rejected, or too few for the style) wait for the
    /// nightly refresh, so the text detector isn't rerun on them every check.
    /// </summary>
    /// <param name="viewId">The view.</param>
    /// <param name="wanted">The versions users need (<see cref="CardLook.Variant"/> names).</param>
    /// <param name="isStored">Whether a version is stored for the view.</param>
    /// <returns>The versions to build.</returns>
    public IReadOnlyList<string> VariantsToBuild(Guid viewId, IEnumerable<string> wanted, Func<string, bool> isStored)
    {
        lock (_lock)
        {
            if (!Records.TryGetValue(viewId, out var record) || record.Format < CurrentFormat || record.Candidates == 0)
            {
                return [.. wanted];
            }

            return [.. wanted.Where(variant => !record.Attempted.Contains(variant)
                || (record.Built.Contains(variant) && !isStored(variant)))];
        }
    }

    /// <summary>
    /// Records what the plugin did for a view.
    /// </summary>
    /// <param name="view">The view.</param>
    /// <param name="tiles">Names of the items on the card; empty when nothing was built.</param>
    /// <param name="candidates">How many candidate images the view had.</param>
    /// <param name="attempted">The versions tried this time.</param>
    /// <param name="built">The versions saved this time.</param>
    /// <param name="merge">Add to what was recorded before (a run for missing versions only) rather than replace it.</param>
    public void Record(BaseItem view, IEnumerable<string> tiles, int candidates, IEnumerable<string> attempted, IEnumerable<string> built, bool merge = false)
    {
        var names = tiles.ToArray();
        var tried = attempted.ToHashSet(StringComparer.Ordinal);
        var saved = built.ToHashSet(StringComparer.Ordinal);
        lock (_lock)
        {
            if (merge && Records.TryGetValue(view.Id, out var previous) && previous.Format == CurrentFormat)
            {
                saved.UnionWith(previous.Built.Where(variant => !tried.Contains(variant)));
                tried.UnionWith(previous.Attempted);
                names = names.Length > 0 ? names : previous.Tiles;
            }

            Records[view.Id] = new CardRecord
            {
                Title = view.Name,
                Tiles = names,
                Skipped = saved.Count == 0,
                Candidates = candidates,
                Format = CurrentFormat,
                Attempted = [.. tried.Order(StringComparer.Ordinal)],
                Built = [.. saved.Order(StringComparer.Ordinal)],
                CheckedAt = DateTime.UtcNow,
            };
            Save();
        }
    }

    /// <summary>
    /// Views whose own image slot still holds a card saved by a version before 0.2, with the
    /// image recorded at the time.
    /// </summary>
    /// <returns>View ids, image paths and modification times.</returns>
    public List<(Guid ViewId, string ImagePath, DateTime? ImageModified)> CardsInImageSlots()
    {
        lock (_lock)
        {
            return [.. Records
                .Where(entry => entry.Value.ImagePath is not null && !entry.Value.Skipped)
                .Select(entry => (entry.Key, entry.Value.ImagePath!, entry.Value.ImageModified))];
        }
    }

    /// <summary>
    /// Forgets that a view's image slot held a card (it has been handed back to Jellyfin).
    /// </summary>
    /// <param name="viewId">The view.</param>
    public void ForgetImageSlot(Guid viewId)
    {
        lock (_lock)
        {
            if (Records.TryGetValue(viewId, out var record))
            {
                record.ImagePath = null;
                record.ImageModified = null;
                Save();
            }
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        SafeFile.WriteAllText(_path, JsonSerializer.Serialize(Records, JsonOptions));
    }

    private Dictionary<Guid, CardRecord> Records
    {
        get
        {
            if (_records is null)
            {
                try
                {
                    _records = File.Exists(_path)
                        ? JsonSerializer.Deserialize<Dictionary<Guid, CardRecord>>(File.ReadAllText(_path), JsonOptions) ?? []
                        : [];
                }
                catch (JsonException)
                {
                    _records = [];
                }
            }

            return _records;
        }
    }
}
