using Jellyfin.Plugin.TitleCards.Cards;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TitleCards.Configuration;

/// <summary>
/// Title Cards settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether images with text where the title goes are skipped.
    /// Needs the bundled text detection, which runs on Linux x64 and ARM64.
    /// </summary>
    public bool EnableTextFilter { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether sports listings are left out of Live TV cards
    /// (their team-logo graphics clash with the title and aren't caught by text detection).
    /// </summary>
    public bool ExcludeSports { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether square and portrait art (album, book and audiobook
    /// covers) is cropped to fill its tile, rather than shown whole on a blurred copy of itself.
    /// </summary>
    public bool CropToFill { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether cards are built as soon as a user's home settings
    /// change or a library is added, rather than waiting for the scheduled check.
    /// </summary>
    public bool ReactToChanges { get; set; } = true;

    /// <summary>
    /// Gets or sets views the plugin leaves alone.
    /// </summary>
    public Guid[] ExcludedViewIds { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether users who haven't chosen in their own settings see
    /// title cards (otherwise they see Jellyfin's images until they turn cards on).
    /// </summary>
    public bool ShowTitleCardsByDefault { get; set; } = true;

    /// <summary>
    /// Gets or sets the card style for users who haven't chosen (a <see cref="CardStyles"/> key, such as "grid").
    /// </summary>
    public string DefaultStyle { get; set; } = "grid";

    /// <summary>
    /// Gets or sets a value indicating whether cards carry the library name for users who haven't
    /// chosen (otherwise the artwork alone; most apps show the name under the card).
    /// </summary>
    public bool ShowTitleByDefault { get; set; } = true;

    /// <summary>
    /// What users who haven't chosen see. A method, not a property: Jellyfin serializes this class
    /// (JSON for the settings page, XML on disk), and a look isn't a setting of its own.
    /// </summary>
    /// <returns>The default look.</returns>
    public CardLook GetDefaultLook() => new(CardStyles.Parse(DefaultStyle) ?? CardStyle.Grid, CropToFill, ShowTitleByDefault);

    /// <summary>
    /// Gets or sets a value indicating whether cards saved into views' own image slots by versions
    /// before 0.2 have been handed back to Jellyfin.
    /// </summary>
    public bool ImageSlotsReturned { get; set; }
}
