using Jellyfin.Plugin.TitleCards.Cards;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Plugin.TitleCards.Tests;

public sealed class CardStyleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "titlecards-styles-" + Guid.NewGuid().ToString("N"));

    public CardStyleTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void GridKeepsTheVariantNamesOfEarlierVersions()
    {
        Assert.Equal("card", CardLook.Default.Variant);
        Assert.Equal("cardcrop", new CardLook(CardStyle.Grid, true, true).Variant);
        Assert.Equal("cardplain", new CardLook(CardStyle.Grid, false, false).Variant);
        Assert.Equal("fancropplain", new CardLook(CardStyle.Fan, true, false).Variant);
    }

    [Fact]
    public void EveryLookHasAValidDistinctVariantName()
    {
        var names = CardStyles.All
            .SelectMany(info => new[] { false, true }.SelectMany(crop => new[] { false, true }.Select(title => new CardLook(info.Style, crop, title).Variant)))
            .ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, name => Assert.Matches("^[a-z]{1,32}$", name));
    }

    [Fact]
    public void LooksFallBackToTheirUncroppedVersionThenTheGrid()
    {
        var fallbacks = new CardLook(CardStyle.Fan, true, false).WithFallbacks().ToList();
        Assert.Equal(
            [
                new CardLook(CardStyle.Fan, true, false),
                new CardLook(CardStyle.Fan, false, false),
                new CardLook(CardStyle.Grid, true, false),
                new CardLook(CardStyle.Grid, false, false),
                CardLook.Default,
            ],
            fallbacks);
        Assert.Equal([CardLook.Default], CardLook.Default.WithFallbacks());
    }

    [Theory]
    [InlineData("fan", CardStyle.Fan)]
    [InlineData("CoverFlow", CardStyle.CoverFlow)]
    [InlineData(" posterwall ", CardStyle.PosterWall)]
    [InlineData("nope", null)]
    [InlineData(null, null)]
    public void StylesAreParsedByKey(string? key, CardStyle? expected) => Assert.Equal(expected, CardStyles.Parse(key));

    [Theory]
    [MemberData(nameof(Styles))]
    public void EveryArrangementCoversTheCardAndShrinks(CardStyle style)
    {
        foreach (var aspect in new[] { 2f / 3, 1f, 16f / 9 })
        {
            var arrangements = CardStyles.Arrangements(style, aspect, seed: 1);
            Assert.NotEmpty(arrangements);
            Assert.Equal(arrangements.Select(slots => slots.Length).OrderDescending(), arrangements.Select(slots => slots.Length));
            foreach (var slot in arrangements.SelectMany(slots => slots))
            {
                Assert.True(slot.Box.Width >= 40 && slot.Box.Height >= 40, $"{style}: slot too small ({slot.Box})");
                if (style != CardStyle.PosterWall)
                {
                    // Every slot is at least partly on the card.
                    Assert.True(slot.Box.Overlaps(new Box(0, 0, CardLayout.Width, CardLayout.Height)), $"{style}: slot off the card ({slot.Box})");
                }
            }
        }
    }

    [Fact]
    public void PosterStylesDontKeepTextOutButBackdropStylesDo()
    {
        Assert.True(CardStyles.FiltersText(CardStyle.Grid));
        Assert.True(CardStyles.FiltersText(CardStyle.Scatter));
        Assert.False(CardStyles.FiltersText(CardStyle.Fan));
        Assert.False(CardStyles.FiltersText(CardStyle.PosterWall));
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void EveryStyleDrawsACardFromPostersAndFromBackdrops(CardStyle style)
    {
        var posters = Images("poster", 14, 400, 600);
        var backdrops = Images("backdrop", 14, 960, 540);
        using var images = new CardImages(null!, null, NullLogger.Instance);
        foreach (var candidates in new[] { posters, backdrops })
        {
            var pick = CardStyleRenderer.Pick(style, candidates, images, CardRenderer.TitleBand("Movies"), seed: 3);
            Assert.False(pick.IsEmpty);
            using var titled = CardStyleRenderer.Render(pick, images, "Movies", cropToFill: false);
            using var plain = CardStyleRenderer.Render(pick, images, null, cropToFill: true);
            Assert.Equal((CardLayout.Width, CardLayout.Height), (titled.Width, titled.Height));
            // The title is white in the middle; without it, the middle is the artwork's colour.
            Assert.NotEqual(titled.GetPixel(480, 270), plain.GetPixel(480, 270));
        }
    }

    [Fact]
    public void StylesNeedingMoreImagesThanALibraryHasGiveNoCard()
    {
        using var images = new CardImages(null!, null, NullLogger.Instance);
        var two = Images("poster", 2, 400, 600);
        Assert.True(CardStyleRenderer.Pick(CardStyle.Fan, two, images, null, 1).IsEmpty);
        Assert.False(CardStyleRenderer.Pick(CardStyle.Grid, two, images, null, 1).IsEmpty);
    }

    [Fact]
    public void PosterSlotsFollowTheLibrarysShape()
    {
        using var images = new CardImages(null!, null, NullLogger.Instance);
        var albums = CardStyleRenderer.Pick(CardStyle.Fan, Images("album", 9, 500, 500), images, null, 1);
        var films = CardStyleRenderer.Pick(CardStyle.Fan, Images("film", 9, 400, 600), images, null, 1);
        Assert.Equal(1f, albums.Slots[0].Slot.Box.Width / albums.Slots[0].Slot.Box.Height, 2);
        Assert.Equal(2f / 3, films.Slots[0].Slot.Box.Width / films.Slots[0].Slot.Box.Height, 2);
    }

    [Fact]
    public void OnlyCoverStylesHaveACroppedVersion()
    {
        using var images = new CardImages(null!, null, NullLogger.Instance);
        var albums = Images("album", 9, 500, 500);
        Assert.True(CardStyleRenderer.Pick(CardStyle.Grid, albums, images, null, 1).CropChangesIt(images));
        Assert.False(CardStyleRenderer.Pick(CardStyle.Fan, albums, images, null, 1).CropChangesIt(images)); // square slots for square art
        Assert.False(CardStyleRenderer.Pick(CardStyle.Slices, albums, images, null, 1).CropChangesIt(images)); // always cropped
    }

    /// <summary>
    /// Draws every style from the openly licensed artwork that build/fetch_example_art.py
    /// downloads (books = posters, photos = backdrops) and writes the settings pages' example
    /// thumbnails. Runs only with TITLECARDS_EXAMPLES_ART set to that folder:
    ///   TITLECARDS_EXAMPLES_ART=art TITLECARDS_EXAMPLES_OUT=$PWD/src/Jellyfin.Plugin.TitleCards/Examples dotnet test --filter WriteExampleThumbnails
    /// (art/photos/Earth-Observations-taken-by-the-Expedition-23-Crew.jpg has a white border; remove it first).
    /// Set TITLECARDS_EXAMPLES_FONT to DejaVuSans-Bold.ttf where it isn't the system's sans-serif.
    /// </summary>
    [Fact]
    public void WriteExampleThumbnails()
    {
        var art = Environment.GetEnvironmentVariable("TITLECARDS_EXAMPLES_ART");
        var output = Environment.GetEnvironmentVariable("TITLECARDS_EXAMPLES_OUT");
        if (string.IsNullOrEmpty(art) || string.IsNullOrEmpty(output))
        {
            return;
        }

        Directory.CreateDirectory(output);
        // Full-size cards for a closer look, if asked for.
        var full = Environment.GetEnvironmentVariable("TITLECARDS_EXAMPLES_FULL");
        List<CardCandidate> Folder(string name) => [.. Directory.EnumerateFiles(Path.Combine(art, name), "*.jpg")
            .Order(StringComparer.Ordinal)
            .Select(path => new CardCandidate(Guid.NewGuid(), Path.GetFileNameWithoutExtension(path), path))];
        var posters = Folder("books");
        var backdrops = Folder("photos");

        // Jellyfin's Docker images draw titles in DejaVu Sans Bold; use it here too, if given.
        var font = Environment.GetEnvironmentVariable("TITLECARDS_EXAMPLES_FONT");
        using var typeface = string.IsNullOrEmpty(font) ? null : SKTypeface.FromFile(font);
        CardRenderer.TitleTypefaceOverride = typeface;
        try
        {
            WriteExamples(output, full, posters, backdrops);
        }
        finally
        {
            CardRenderer.TitleTypefaceOverride = null;
        }
    }

    private static void WriteExamples(string output, string? full, List<CardCandidate> posters, List<CardCandidate> backdrops)
    {
        using var images = new CardImages(null!, null, NullLogger.Instance);

        // Jellyfin's own library image, for the "Jellyfin's images" choice: one backdrop under the
        // same darkening and title, which is the recipe the cards copy.
        var single = CardStyleRenderer.Pick(CardStyle.Grid, [backdrops[2]], images, null, seed: 7);
        using (var jellyfin = CardStyleRenderer.Render(single, images, "Library", cropToFill: false))
        {
            WriteExample(output, full, "jellyfin", jellyfin);
        }

        foreach (var info in CardStyles.All)
        {
            var pick = CardStyleRenderer.Pick(info.Style, info.UsesPosters ? posters : backdrops, images, null, seed: 7);
            Assert.False(pick.IsEmpty, info.Key);
            foreach (var (title, suffix) in new[] { ((string?)"Library", string.Empty), (null, "-plain") })
            {
                using var card = CardStyleRenderer.Render(pick, images, title, cropToFill: false);
                WriteExample(output, full, info.Key + suffix, card);
            }
        }
    }

    private static void WriteExample(string output, string? full, string name, SKBitmap card)
    {
        if (!string.IsNullOrEmpty(full))
        {
            Directory.CreateDirectory(full);
            File.WriteAllBytes(Path.Combine(full, name + ".png"), CardRenderer.EncodePng(card));
        }

        using var small = card.Resize(new SKImageInfo(400, 225), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var encoded = SKImage.FromBitmap(small).Encode(SKEncodedImageFormat.Jpeg, 82);
        File.WriteAllBytes(Path.Combine(output, name + ".jpg"), encoded.ToArray());
    }

    public static TheoryData<CardStyle> Styles() => [.. Enum.GetValues<CardStyle>()];

    [Fact]
    public void ThePictureIsRecognisedAtAnotherSizeButOtherPicturesAreNot()
    {
        using var picture = Picture(1, 600, 600);
        using var smaller = Picture(1, 300, 300);
        using var other = Picture(2, 600, 600);

        var hash = CardImages.DifferenceHash(picture);
        Assert.True(ulong.PopCount(hash ^ CardImages.DifferenceHash(smaller)) <= CardImages.SameImageBits);
        Assert.True(ulong.PopCount(hash ^ CardImages.DifferenceHash(other)) > CardImages.SameImageBits);
    }

    [Fact]
    public void TheSamePictureSavedTwiceIsUsedOnceOnACard()
    {
        // Two albums sharing one cover, saved as two files at different sizes.
        var shared = Path.Combine(_root, "shared-a.png");
        var copy = Path.Combine(_root, "shared-b.png");
        using (var big = Picture(99, 600, 600))
        {
            File.WriteAllBytes(shared, CardRenderer.EncodePng(big));
        }

        using (var small = Picture(99, 400, 400))
        {
            File.WriteAllBytes(copy, CardRenderer.EncodePng(small));
        }

        List<CardCandidate> candidates =
        [
            new(Guid.NewGuid(), "Album A", shared),
            new(Guid.NewGuid(), "Album B", copy),
            .. Images("album", 6, 500, 500),
        ];
        using var images = new CardImages(null!, null, NullLogger.Instance);
        foreach (var style in Enum.GetValues<CardStyle>().Where(style => style != CardStyle.PosterWall))
        {
            var pick = CardStyleRenderer.Pick(style, candidates, images, null, seed: 1);
            Assert.False(pick.IsEmpty, style.ToString());
            var names = pick.Slots.Select(slot => slot.Candidate.Name).ToList();
            Assert.Contains("Album A", names);
            Assert.DoesNotContain("Album B", names);
        }
    }

    [Fact]
    public void TilePickerSkipsCandidatesThatMatchOneAlreadyPlaced()
    {
        string[] candidates = ["a", "a2", "b", "c", "d"];
        var placed = TilePicker.Pick(candidates, new Box(0, 0, 1, 1), (_, _) => [], (x, y) => x[0] == y[0]);
        Assert.Equal(["a", "b", "c", "d"], placed.Select(entry => entry.Candidate));
    }

    // A picture of its own for each seed: blocks of colour, so fingerprints tell them apart.
    private static SKBitmap Picture(int seed, int width, int height)
    {
        var random = new Random(seed);
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        using var paint = new SKPaint();
        for (var block = 0; block < 12; block++)
        {
            paint.Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            var x = (float)random.NextDouble();
            var y = (float)random.NextDouble();
            canvas.DrawRect(x * width, y * height, (0.15f + (0.35f * (float)random.NextDouble())) * width, (0.15f + (0.35f * (float)random.NextDouble())) * height, paint);
        }

        return bitmap;
    }

    private List<CardCandidate> Images(string name, int count, int width, int height)
    {
        var list = new List<CardCandidate>();
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(_root, $"{name}{i}.png");
            if (!File.Exists(path))
            {
                using var bitmap = Picture(i, width, height);
                File.WriteAllBytes(path, CardRenderer.EncodePng(bitmap));
            }

            list.Add(new CardCandidate(Guid.NewGuid(), $"{name} {i}", path));
        }

        return list;
    }
}
