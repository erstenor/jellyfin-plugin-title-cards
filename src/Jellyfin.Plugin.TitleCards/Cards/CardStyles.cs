using SkiaSharp;

namespace Jellyfin.Plugin.TitleCards.Cards;

/// <summary>
/// How a card arranges its artwork.
/// </summary>
public enum CardStyle
{
    /// <summary>Up to four images in a grid.</summary>
    Grid,

    /// <summary>Images side by side, cut by diagonal lines.</summary>
    Slices,

    /// <summary>Framed photos scattered at angles over a blurred background.</summary>
    Scatter,

    /// <summary>A stack of framed images receding into the card.</summary>
    Cascade,

    /// <summary>Posters or covers fanned out like a hand of cards.</summary>
    Fan,

    /// <summary>A row of posters or covers, largest in the middle.</summary>
    CoverFlow,

    /// <summary>Three whole posters or covers side by side, cut by diagonal lines.</summary>
    PosterSlices,

    /// <summary>A tilted wall of posters or covers.</summary>
    PosterWall,
}

/// <summary>
/// How an image is fitted into its slot.
/// </summary>
public enum TileFit
{
    /// <summary>Cropped when the shapes are close, otherwise shown whole on a blurred fill (or cropped, by user choice).</summary>
    Auto,

    /// <summary>Always cropped to fill.</summary>
    Crop,

    /// <summary>Always shown whole on a blurred fill.</summary>
    Whole,
}

/// <summary>
/// Where one image goes on a card.
/// </summary>
/// <param name="Box">The image's rectangle before rotation; it turns about its centre.</param>
/// <param name="Angle">Clockwise rotation in degrees.</param>
/// <param name="Border">Width of a light frame around the image, in pixels.</param>
/// <param name="Shadow">Whether a soft shadow is drawn under it.</param>
/// <param name="Clip">An outline in card coordinates the image is clipped to; null for none.</param>
public sealed record Slot(Box Box, float Angle = 0, float Border = 0, bool Shadow = false, SKPoint[]? Clip = null);

/// <summary>
/// A style's name and description, as the settings pages show them.
/// </summary>
/// <param name="Style">The style.</param>
/// <param name="Key">Its stable name in settings and the API.</param>
/// <param name="Label">Its display name.</param>
/// <param name="Description">One line on what it looks like.</param>
/// <param name="UsesPosters">Whether it draws from posters and covers rather than backdrops.</param>
public sealed record StyleInfo(CardStyle Style, string Key, string Label, string Description, bool UsesPosters);

/// <summary>
/// What a user's cards look like: the style, whether covers are cropped to fill, and whether the
/// library name is drawn on the card.
/// </summary>
/// <param name="Style">The style.</param>
/// <param name="CropToFill">Crop square and portrait covers to fill their slots.</param>
/// <param name="ShowTitle">Draw the library name on the card.</param>
public readonly record struct CardLook(CardStyle Style, bool CropToFill, bool ShowTitle)
{
    /// <summary>The look of cards made before styles existed.</summary>
    public static readonly CardLook Default = new(CardStyle.Grid, false, true);

    /// <summary>
    /// Gets the name the card is stored under. The grid's names are those of earlier versions
    /// ("card", "cardcrop"), so cards and clients' cached tags carry over.
    /// </summary>
    public string Variant => (Style == CardStyle.Grid ? "card" : CardStyles.Info(Style).Key)
        + (CropToFill ? "crop" : string.Empty)
        + (ShowTitle ? string.Empty : "plain");

    /// <summary>Gets the same look with covers shown whole.</summary>
    public CardLook Uncropped => this with { CropToFill = false };

    /// <summary>
    /// The looks to fall back on, in order, when this one has no card: the cropped version only
    /// exists where cropping changes it, and some styles can't be filled from every library.
    /// </summary>
    /// <returns>This look, then fallbacks, each once.</returns>
    public IEnumerable<CardLook> WithFallbacks()
        => new[]
        {
            this,
            Uncropped,
            new CardLook(CardStyle.Grid, CropToFill, ShowTitle),
            new CardLook(CardStyle.Grid, false, ShowTitle),
            Default,
        }.Distinct();
}

/// <summary>
/// The styles and their arrangements on the 960x540 card.
/// </summary>
public static class CardStyles
{
    /// <summary>Gap between slices, in pixels.</summary>
    public const float SliceGap = 6;

    /// <summary>Horizontal lean of a slice's edges across the card's height, in pixels.</summary>
    public const float SliceSlant = 90;

    /// <summary>Every style, in the order the settings show them.</summary>
    public static readonly IReadOnlyList<StyleInfo> All =
    [
        new(CardStyle.Grid, "grid", "Grid", "Up to four images in a grid.", false),
        new(CardStyle.Slices, "slices", "Slices", "Four images side by side, cut by diagonal lines.", false),
        new(CardStyle.Scatter, "scatter", "Scatter", "Framed photos scattered at angles, overlapping.", false),
        new(CardStyle.Cascade, "cascade", "Cascade", "A stack of framed images receding into the card.", false),
        new(CardStyle.Fan, "fan", "Fan", "Posters or covers fanned out like a hand of cards.", true),
        new(CardStyle.CoverFlow, "coverflow", "Cover flow", "A row of posters or covers, largest in the middle.", true),
        new(CardStyle.PosterSlices, "posterslices", "Poster slices", "Three whole posters or covers, cut by diagonal lines.", true),
        new(CardStyle.PosterWall, "posterwall", "Poster wall", "A tilted wall of posters or covers.", true),
    ];

    /// <summary>
    /// A style's details.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <returns>Its details.</returns>
    public static StyleInfo Info(CardStyle style) => All.First(info => info.Style == style);

    /// <summary>
    /// The style with a given key.
    /// </summary>
    /// <param name="key">A key such as "fan" (any case).</param>
    /// <returns>The style, or null for an unknown key.</returns>
    public static CardStyle? Parse(string? key)
        => All.FirstOrDefault(info => string.Equals(info.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase))?.Style;

    /// <summary>
    /// Whether the style keeps lettering out from behind the title. Poster styles don't: nearly
    /// every poster and cover carries its own title, so the check would leave nothing to draw.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <returns>True for styles built from backdrops.</returns>
    public static bool FiltersText(CardStyle style) => !Info(style).UsesPosters;

    /// <summary>
    /// Whether the style is drawn over a blurred copy of its first image.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <returns>True when slots leave the background showing.</returns>
    public static bool HasBackground(CardStyle style)
        => style is CardStyle.Scatter or CardStyle.Cascade or CardStyle.Fan or CardStyle.CoverFlow;

    /// <summary>
    /// How images are fitted into the style's slots.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <param name="aspect">Typical width/height of the library's images.</param>
    /// <returns>The fit.</returns>
    public static TileFit FitFor(CardStyle style, float aspect) => style switch
    {
        // Narrow diagonal strips of backdrops only work cropped.
        CardStyle.Slices => TileFit.Crop,
        // Posters are shown whole, the point of the style; landscape art can't be, so it's cropped.
        CardStyle.PosterSlices => aspect <= 1.05f ? TileFit.Whole : TileFit.Crop,
        CardStyle.PosterWall => TileFit.Crop,
        _ => TileFit.Auto,
    };

    /// <summary>
    /// The style's arrangements, largest first; the largest that can be filled is used.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <param name="aspect">Typical width/height of the library's images (posters 2:3, albums 1:1).</param>
    /// <param name="seed">Varies the scatter's angles; the same seed gives the same card layout.</param>
    /// <returns>Arrangements of slots.</returns>
    public static IReadOnlyList<Slot[]> Arrangements(CardStyle style, float aspect, int seed) => style switch
    {
        CardStyle.Grid => [.. CardLayout.Layouts.OrderByDescending(entry => entry.Key).Select(entry => entry.Value.Select(box => new Slot(box)).ToArray())],
        CardStyle.Slices => [Slices(4), Slices(3), Slices(2)],
        CardStyle.Scatter => [Scatter(7, seed), Scatter(5, seed), Scatter(3, seed)],
        CardStyle.Cascade => [Cascade(5), Cascade(4), Cascade(3)],
        CardStyle.Fan => [Fan(7, aspect), Fan(5, aspect), Fan(3, aspect)],
        CardStyle.CoverFlow => [CoverFlow(7, aspect), CoverFlow(5, aspect), CoverFlow(3, aspect)],
        CardStyle.PosterSlices => [Slices(3)],
        CardStyle.PosterWall => [WallImages(12, aspect), WallImages(8, aspect)],
        _ => [],
    };

    /// <summary>
    /// Size of one poster on the wall.
    /// </summary>
    /// <param name="aspect">Typical width/height of the images.</param>
    /// <returns>Width and height.</returns>
    public static (float Width, float Height) WallTile(float aspect)
    {
        // About the same area whatever the shape: 150x225 posters, 184x184 albums, 245x138 stills.
        var width = 150 * MathF.Sqrt(aspect / (2f / 3));
        return (width, width / aspect);
    }

    private static Slot[] Slices(int count)
    {
        var step = (CardLayout.Width + SliceSlant) / count;
        var slots = new Slot[count];
        for (var i = 0; i < count; i++)
        {
            var left = (i * step) - SliceSlant;
            var half = SliceGap / 2;
            // A parallelogram leaning right: its top edge sits SliceSlant further right than its bottom.
            SKPoint[] clip =
            [
                new(left + SliceSlant + (i == 0 ? -SliceSlant : half), 0),
                new(left + step + SliceSlant - (i == count - 1 ? -SliceSlant : half), 0),
                new(left + step - (i == count - 1 ? -SliceSlant : half), CardLayout.Height),
                new(left + (i == 0 ? -SliceSlant : half), CardLayout.Height),
            ];
            slots[i] = new Slot(new Box(MathF.Round(left), 0, MathF.Round(left + step + SliceSlant), CardLayout.Height), Clip: clip);
        }

        return slots;
    }

    private static Slot[] Scatter(int count, int seed)
    {
        // Centres as fractions of the card; the middle one first, so the corners overlap it.
        (float X, float Y)[] spots = count switch
        {
            7 => [(0.5f, 0.5f), (0.2f, 0.25f), (0.78f, 0.22f), (0.18f, 0.76f), (0.8f, 0.78f), (0.5f, 0.15f), (0.52f, 0.88f)],
            5 => [(0.5f, 0.5f), (0.22f, 0.27f), (0.78f, 0.25f), (0.2f, 0.75f), (0.8f, 0.76f)],
            _ => [(0.27f, 0.36f), (0.73f, 0.4f), (0.5f, 0.7f)],
        };
        var random = new Random(seed);
        var (width, height) = count == 3 ? (480f, 270f) : (400f, 225f);
        return [.. spots.Select(spot =>
        {
            var x = (spot.X * CardLayout.Width) + ((float)random.NextDouble() * 40) - 20;
            var y = spot.Y * CardLayout.Height;
            var angle = ((float)random.NextDouble() * 28) - 14;
            return new Slot(new Box(x - (width / 2), y - (height / 2), x + (width / 2), y + (height / 2)), angle, 5, true);
        })];
    }

    private static Slot[] Cascade(int count)
    {
        // Back to front: smaller and higher at the back left, larger and lower at the front right.
        var slots = new Slot[count];
        for (var i = 0; i < count; i++)
        {
            var step = 4f * i / (count - 1); // 0..4 whatever the count, so the stack spans the card
            var scale = 0.62f + (0.09f * step);
            var width = 560 * scale;
            var height = 315 * scale;
            var x = CardLayout.Width * (0.24f + (0.13f * step));
            var y = CardLayout.Height * (0.3f + (0.1f * step));
            slots[i] = new Slot(new Box(x - (width / 2), y - (height / 2), x + (width / 2), y + (height / 2)), 3, 6, true);
        }

        return slots;
    }

    private static (float Width, float Height) PosterSize(float aspect, float height, float maxWidth)
    {
        var width = height * aspect;
        return width > maxWidth ? (maxWidth, maxWidth / aspect) : (width, height);
    }

    private static Slot[] Fan(int count, float aspect)
    {
        var (width, height) = PosterSize(aspect, 420, 360);
        var pivotX = CardLayout.Width / 2f;
        var pivotY = CardLayout.Height + 700f;
        var radius = 700f + (CardLayout.Height / 2f);
        var spread = count == 7 ? 13f : count == 5 ? 15f : 17f;
        var slots = new Slot[count];
        for (var i = 0; i < count; i++)
        {
            var angle = (i - ((count - 1) / 2f)) * spread;
            var radians = angle * MathF.PI / 180;
            var x = pivotX + (radius * MathF.Sin(radians));
            var y = pivotY - (radius * MathF.Cos(radians));
            slots[i] = new Slot(new Box(x - (width / 2), y - (height / 2), x + (width / 2), y + (height / 2)), angle, 3, true);
        }

        return slots;
    }

    private static Slot[] CoverFlow(int count, float aspect)
    {
        var middle = (count - 1) / 2;
        // Spaced so the outermost ones still sit on the card, partly hidden behind their neighbours.
        var spacing = MathF.Min(205, 420f / Math.Max(middle, 1));
        // Outside first, so each one nearer the middle overlaps the one beyond it.
        return [.. Enumerable.Range(0, count)
            .OrderByDescending(i => Math.Abs(i - middle))
            .Select(i =>
            {
                var distance = Math.Abs(i - middle);
                var (width, height) = PosterSize(aspect, 470 - (70 * distance), 420 - (60 * distance));
                var x = (CardLayout.Width / 2f) + ((i - middle) * spacing);
                var y = CardLayout.Height / 2f;
                return new Slot(new Box(x - (width / 2), y - (height / 2), x + (width / 2), y + (height / 2)), 0, 2, true);
            })];
    }

    private static Slot[] WallImages(int count, float aspect)
    {
        // The wall repeats its images across a tilted grid (see CardStyleRenderer); the slots
        // here only set how many images it needs and the size they're fitted to.
        var (width, height) = WallTile(aspect);
        return [.. Enumerable.Range(0, count).Select(_ => new Slot(new Box(0, 0, MathF.Round(width), MathF.Round(height))))];
    }
}
