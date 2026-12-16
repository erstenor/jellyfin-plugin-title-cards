using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Jellyfin.Plugin.TitleCards.Cards;

/// <summary>
/// Loads, fits and text-checks candidate images during one run, caching each step.
/// </summary>
public sealed class CardImages : IDisposable
{
    /// <summary>Tiles are scaled up to at least this width before text detection, so small lettering is found.</summary>
    public const int DetectionMinWidth = 960;

    private const int MaxSourceWidth = 1920;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TextDetector? _detector;
    private readonly ILogger _logger;
    private readonly Dictionary<CardCandidate, SKBitmap?> _sources = [];
    private readonly Dictionary<(CardCandidate, int, int, int), SKBitmap> _tiles = [];
    private readonly Dictionary<(CardCandidate, int, int, bool), IReadOnlyList<Box>?> _text = [];
    private readonly Dictionary<CardCandidate, ulong> _fingerprints = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="CardImages"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory, for remote guide images.</param>
    /// <param name="detector">Text detector, or null to skip the text filter.</param>
    /// <param name="logger">Logger.</param>
    public CardImages(IHttpClientFactory httpClientFactory, TextDetector? detector, ILogger logger)
    {
        _httpClientFactory = httpClientFactory;
        _detector = detector is { IsAvailable: true } ? detector : null;
        _logger = logger;
    }

    /// <summary>
    /// Text in a candidate drawn into a tile of the given size, in tile coordinates.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="size">Tile size.</param>
    /// <param name="cropToFill">Crop square and portrait art to fill the tile.</param>
    /// <returns>Text boxes; null when the image cannot be used.</returns>
    public IReadOnlyList<Box>? TextBoxes(CardCandidate candidate, (int Width, int Height) size, bool cropToFill)
    {
        if (Source(candidate) is not { } source)
        {
            return null;
        }

        var crop = cropToFill && CardRenderer.CropChangesFit((source.Width, source.Height), size);
        var key = (candidate, size.Width, size.Height, crop);
        if (_text.TryGetValue(key, out var cached))
        {
            return cached;
        }

        IReadOnlyList<Box>? boxes = [];
        if (_detector is not null)
        {
            var scale = Math.Max(1f, (float)DetectionMinWidth / size.Width);
            var scaled = ((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
            var tile = Tile(candidate, scaled, crop);
            boxes = tile is null
                ? null
                : _detector.Detect(tile).Select(box => new Box(box.Left / scale, box.Top / scale, box.Right / scale, box.Bottom / scale)).ToList();
        }

        _text[key] = boxes;
        return boxes;
    }

    /// <summary>
    /// Text in a candidate drawn both ways (shown whole and cropped to fill), so a cover is only
    /// used where its lettering clears the title in both versions of the card.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="size">Tile size.</param>
    /// <returns>Text boxes from both fits; null when the image cannot be used.</returns>
    public IReadOnlyList<Box>? TextBoxesBothFits(CardCandidate candidate, (int Width, int Height) size)
    {
        var whole = TextBoxes(candidate, size, cropToFill: false);
        if (whole is null || !CropChangesFit(candidate, size))
        {
            return whole;
        }

        return TextBoxes(candidate, size, cropToFill: true) is { } cropped ? [.. whole, .. cropped] : null;
    }

    /// <summary>
    /// Whether cropping to fill draws this candidate differently in a tile of the given size.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="size">Tile size.</param>
    /// <returns>True for covers shown whole on a blurred copy unless cropped.</returns>
    public bool CropChangesFit(CardCandidate candidate, (int Width, int Height) size)
        => Source(candidate) is { } source && CardRenderer.CropChangesFit((source.Width, source.Height), size);

    /// <summary>
    /// A candidate fitted to a tile size.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="size">Tile size.</param>
    /// <param name="cropToFill">Crop square and portrait art to fill the tile.</param>
    /// <returns>The tile image; null when the image cannot be used.</returns>
    public SKBitmap? Tile(CardCandidate candidate, (int Width, int Height) size, bool cropToFill)
        => Tile(candidate, size, TileFit.Auto, cropToFill);

    /// <summary>
    /// A candidate fitted to a tile size.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="size">Tile size.</param>
    /// <param name="fit">How the style fits images.</param>
    /// <param name="cropToFill">With <see cref="TileFit.Auto"/>, crop square and portrait art to fill the tile.</param>
    /// <returns>The tile image; null when the image cannot be used.</returns>
    public SKBitmap? Tile(CardCandidate candidate, (int Width, int Height) size, TileFit fit, bool cropToFill)
    {
        var source = Source(candidate);
        if (source is null)
        {
            return null;
        }

        // Shapes close to the tile's are cropped either way, so both fits share one tile.
        var mode = fit switch
        {
            TileFit.Crop => 1,
            TileFit.Whole => 2,
            _ => cropToFill && CardRenderer.CropChangesFit((source.Width, source.Height), size) ? 1 : 0,
        };
        var key = (candidate, size.Width, size.Height, mode);
        if (_tiles.TryGetValue(key, out var tile))
        {
            return tile;
        }

        tile = CardRenderer.FitTile(source, size, cropToFill: mode == 1, whole: mode == 2);
        _tiles[key] = tile;
        return tile;
    }

    /// <summary>Fingerprint bits two copies of one picture may differ in (resizing and recompression).</summary>
    public const int SameImageBits = 6;

    /// <summary>
    /// Whether two candidates show the same picture, even when stored as different files (two
    /// albums sharing a cover, an image saved at two sizes): their shapes match and their
    /// fingerprints differ in at most <see cref="SameImageBits"/> of 64 bits.
    /// </summary>
    /// <param name="first">One candidate.</param>
    /// <param name="second">The other.</param>
    /// <returns>True when they look the same.</returns>
    public bool LookAlike(CardCandidate first, CardCandidate second)
    {
        if (first == second)
        {
            return true;
        }

        if (Source(first) is not { } a || Source(second) is not { } b)
        {
            return false;
        }

        var shapes = ((float)a.Width / a.Height) / ((float)b.Width / b.Height);
        return shapes is > 0.95f and < 1.05f
            && ulong.PopCount(Fingerprint(first, a) ^ Fingerprint(second, b)) <= SameImageBits;
    }

    /// <summary>
    /// A 64-bit difference hash of an image: shrunk to 9x8 grey pixels, one bit per pair of
    /// neighbours, set where the left one is brighter. Unchanged by size and small colour shifts.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <returns>The fingerprint.</returns>
    public static ulong DifferenceHash(SKBitmap image)
    {
        using var small = image.Resize(new SKImageInfo(9, 8, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (small is null)
        {
            return 0;
        }

        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                if (Brightness(small.GetPixel(x, y)) > Brightness(small.GetPixel(x + 1, y)))
                {
                    hash |= 1UL << bit;
                }

                bit++;
            }
        }

        return hash;

        static float Brightness(SKColor colour) => (0.299f * colour.Red) + (0.587f * colour.Green) + (0.114f * colour.Blue);
    }

    /// <summary>
    /// Whether a candidate's image loads (and has the shape the candidate requires).
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns>True when it can be drawn.</returns>
    public bool IsUsable(CardCandidate candidate) => Source(candidate) is not null;

    /// <summary>
    /// A candidate's image, as loaded (at most 1920 pixels wide).
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns>The image; null when it cannot be used. Owned by this cache.</returns>
    public SKBitmap? SourceOf(CardCandidate candidate) => Source(candidate);

    /// <summary>
    /// The typical shape (width/height) of a list of candidates' images: the median of the first
    /// few that load, so a library of albums gets square slots and one of films gets 2:3 ones.
    /// </summary>
    /// <param name="candidates">Candidates, most preferred first.</param>
    /// <param name="sample">How many images to look at.</param>
    /// <returns>The shape, between 1:2 and 2:1; 2:3 when nothing loads.</returns>
    public float TypicalAspect(IEnumerable<CardCandidate> candidates, int sample = 9)
    {
        var aspects = candidates
            .Take(sample * 3)
            .Select(Source)
            .OfType<SKBitmap>()
            .Take(sample)
            .Select(image => (float)image.Width / image.Height)
            .Order()
            .ToList();
        return aspects.Count == 0 ? 2f / 3 : Math.Clamp(aspects[aspects.Count / 2], 0.5f, 2f);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var bitmap in _tiles.Values)
        {
            bitmap.Dispose();
        }

        foreach (var bitmap in _sources.Values)
        {
            bitmap?.Dispose();
        }
    }

    private ulong Fingerprint(CardCandidate candidate, SKBitmap source)
    {
        if (!_fingerprints.TryGetValue(candidate, out var fingerprint))
        {
            fingerprint = DifferenceHash(source);
            _fingerprints[candidate] = fingerprint;
        }

        return fingerprint;
    }

    private SKBitmap? Source(CardCandidate candidate)
    {
        if (_sources.TryGetValue(candidate, out var source))
        {
            return source;
        }

        source = null;
        try
        {
            var bytes = candidate.ImagePath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? _httpClientFactory.CreateClient(NamedClient.Default).GetByteArrayAsync(new Uri(candidate.ImagePath)).GetAwaiter().GetResult()
                : File.ReadAllBytes(candidate.ImagePath);
            var decoded = SKBitmap.Decode(bytes);
            if (decoded is not null && (!candidate.RequireLandscape || (double)decoded.Width / decoded.Height > 1.3))
            {
                source = decoded.Width > MaxSourceWidth ? Shrink(decoded) : decoded;
            }
            else
            {
                decoded?.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException or UriFormatException)
        {
            _logger.LogDebug(ex, "Title Cards: could not load {Path}", candidate.ImagePath);
        }

        _sources[candidate] = source;
        return source;
    }

    private static SKBitmap Shrink(SKBitmap bitmap)
    {
        var height = (int)Math.Round((double)bitmap.Height * MaxSourceWidth / bitmap.Width);
        var smaller = bitmap.Resize(new SKImageInfo(MaxSourceWidth, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (smaller is null)
        {
            return bitmap;
        }

        bitmap.Dispose();
        return smaller;
    }
}
