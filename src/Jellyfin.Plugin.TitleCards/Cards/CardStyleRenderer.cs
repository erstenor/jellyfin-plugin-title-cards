using SkiaSharp;

namespace Jellyfin.Plugin.TitleCards.Cards;

/// <summary>
/// The images chosen for one style of a view's card, and where they go.
/// </summary>
/// <param name="Style">The style.</param>
/// <param name="Slots">Each image and its slot, in drawing order.</param>
/// <param name="Fit">How images are fitted into their slots.</param>
/// <param name="Aspect">The typical shape of the images (width/height).</param>
public sealed record StyledPick(CardStyle Style, IReadOnlyList<(CardCandidate Candidate, Slot Slot)> Slots, TileFit Fit, float Aspect)
{
    /// <summary>Gets a value indicating whether nothing could be placed.</summary>
    public bool IsEmpty => Slots.Count == 0;

    /// <summary>
    /// Whether cropping covers to fill would draw this card differently.
    /// </summary>
    /// <param name="images">The run's images.</param>
    /// <returns>True when a cropped version is worth keeping.</returns>
    public bool CropChangesIt(CardImages images)
        => Fit == TileFit.Auto && Slots.Any(slot => images.CropChangesFit(slot.Candidate, slot.Slot.Box.Size));
}

/// <summary>
/// Chooses images for a style and draws the card.
/// </summary>
public static class CardStyleRenderer
{
    private static readonly SKColor FrameColour = new(245, 245, 240);

    /// <summary>
    /// Chooses images for a style: the largest arrangement that can be filled, keeping lettering
    /// out from behind the title where the style does that.
    /// </summary>
    /// <param name="style">The style.</param>
    /// <param name="candidates">Candidates, most preferred first.</param>
    /// <param name="images">The run's images.</param>
    /// <param name="titleBand">The title band; null for cards without the library name.</param>
    /// <param name="seed">Varies the scatter's angles.</param>
    /// <returns>The pick; empty when no arrangement can be filled.</returns>
    public static StyledPick Pick(CardStyle style, IReadOnlyList<CardCandidate> candidates, CardImages images, Box? titleBand, int seed)
    {
        var aspect = CardStyles.Info(style).UsesPosters ? images.TypicalAspect(candidates) : 16f / 9;
        var fit = CardStyles.FitFor(style, aspect);
        var arrangements = CardStyles.Arrangements(style, aspect, seed);
        var band = CardStyles.FiltersText(style) ? titleBand : null;
        Func<CardCandidate, (int Width, int Height), IReadOnlyList<Box>?> textBoxes = band is null
            ? (candidate, _) => images.IsUsable(candidate) ? [] : null
            : fit == TileFit.Auto
                ? images.TextBoxesBothFits
                : (candidate, size) => images.TextBoxes(candidate, size, cropToFill: true);

        var placed = TilePicker.Pick(candidates, arrangements.Select(slots => slots.Select(slot => slot.Box).ToArray()), band, textBoxes, images.LookAlike);
        if (placed.Count == 0)
        {
            return new StyledPick(style, [], fit, aspect);
        }

        var slots = arrangements.First(arrangement => arrangement.Length == placed.Count);
        return new StyledPick(style, [.. placed.Select((entry, index) => (entry.Candidate, slots[index]))], fit, aspect);
    }

    /// <summary>
    /// Draws a card.
    /// </summary>
    /// <param name="pick">The images and their slots.</param>
    /// <param name="images">The run's images.</param>
    /// <param name="title">The view name, or null for a card without it.</param>
    /// <param name="cropToFill">Crop square and portrait covers to fill their slots.</param>
    /// <returns>The finished card.</returns>
    public static SKBitmap Render(StyledPick pick, CardImages images, string? title, bool cropToFill)
    {
        var card = new SKBitmap(CardLayout.Width, CardLayout.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(card);
        canvas.Clear(SKColors.Black);

        if (CardStyles.HasBackground(pick.Style) && images.SourceOf(pick.Slots[0].Candidate) is { } first)
        {
            DrawBackground(canvas, first);
        }

        if (pick.Style == CardStyle.PosterWall)
        {
            DrawWall(canvas, pick, images, cropToFill);
        }
        else
        {
            foreach (var (candidate, slot) in pick.Slots)
            {
                if (images.Tile(candidate, slot.Box.Size, pick.Fit, cropToFill) is { } tile)
                {
                    DrawSlot(canvas, tile, slot);
                }
            }
        }

        if (title is not null)
        {
            CardRenderer.DarkenAndTitle(canvas, title);
        }

        return card;
    }

    private static void DrawBackground(SKCanvas canvas, SKBitmap image)
    {
        var target = new SKRect(0, 0, CardLayout.Width, CardLayout.Height);
        using var blur = SKImageFilter.CreateBlur(18, 18);
        using var darken = SKColorFilter.CreateBlendMode(new SKColor(0, 0, 0, 110), SKBlendMode.SrcOver);
        using var paint = new SKPaint { ImageFilter = blur, ColorFilter = darken };
        canvas.SaveLayer(paint);
        // Drawn a little larger than the card, so the blur doesn't fade in from the edges.
        CardRenderer.DrawCropped(canvas, image, SKRect.Inflate(target, 40, 40), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        canvas.Restore();
    }

    private static void DrawSlot(SKCanvas canvas, SKBitmap tile, Slot slot)
    {
        canvas.Save();
        if (slot.Clip is { } clip)
        {
            using var path = new SKPath();
            path.AddPoly(clip, close: true);
            canvas.ClipPath(path, antialias: true);
        }

        var box = slot.Box;
        canvas.Translate(box.Left + (box.Width / 2), box.Top + (box.Height / 2));
        canvas.RotateDegrees(slot.Angle);
        var rect = SKRect.Create(-tile.Width / 2f, -tile.Height / 2f, tile.Width, tile.Height);
        var frame = SKRect.Inflate(rect, slot.Border, slot.Border);
        if (slot.Shadow)
        {
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 7);
            using var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 170), MaskFilter = blur, IsAntialias = true };
            var offset = frame;
            offset.Offset(3, 5);
            canvas.DrawRect(offset, shadow);
        }

        if (slot.Border > 0)
        {
            using var paint = new SKPaint { Color = FrameColour, IsAntialias = true };
            canvas.DrawRect(frame, paint);
        }

        using var image = SKImage.FromBitmap(tile);
        using var smooth = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image, rect, new SKSamplingOptions(SKCubicResampler.Mitchell), smooth);
        canvas.Restore();
    }

    private static void DrawWall(SKCanvas canvas, StyledPick pick, CardImages images, bool cropToFill)
    {
        var tiles = pick.Slots
            .Select(slot => images.Tile(slot.Candidate, slot.Slot.Box.Size, pick.Fit, cropToFill))
            .OfType<SKBitmap>()
            .Select(SKImage.FromBitmap)
            .ToList();
        if (tiles.Count == 0)
        {
            return;
        }

        const float Gap = 10;
        var (width, height) = (tiles[0].Width, tiles[0].Height);
        canvas.Save();
        canvas.Translate(CardLayout.Width / 2f, CardLayout.Height / 2f);
        canvas.RotateDegrees(14);
        // Enough rows and columns to cover the card at any point of the turn.
        var reach = MathF.Sqrt((CardLayout.Width * CardLayout.Width) + (CardLayout.Height * CardLayout.Height)) / 2;
        var columns = (int)MathF.Ceiling(reach / (width + Gap)) + 1;
        var rows = (int)MathF.Ceiling(reach / (height + Gap)) + 1;
        using var paint = new SKPaint { IsAntialias = true };
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        for (var row = -rows; row <= rows; row++)
        {
            // Alternate rows are offset by half a poster, like bricks.
            var offset = (row & 1) * (width + Gap) / 2;
            for (var column = -columns; column <= columns; column++)
            {
                // Steps of 5 along a row and 3 between rows keep neighbours different.
                var index = (((column * 5) + (row * 3)) % tiles.Count + tiles.Count) % tiles.Count;
                var x = (column * (width + Gap)) + offset - (width / 2f);
                var y = (row * (height + Gap)) - (height / 2f);
                canvas.DrawImage(tiles[index], SKRect.Create(x, y, width, height), sampling, paint);
            }
        }

        canvas.Restore();
        foreach (var tile in tiles)
        {
            tile.Dispose();
        }
    }
}
