using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.TitleCards.Cards;
using Jellyfin.Plugin.TitleCards.Preferences;
using Jellyfin.Plugin.TitleCards.ScheduledTasks;
using Jellyfin.Plugin.TitleCards.Web;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TitleCards.Api;

/// <summary>
/// The signed-in user's Title Cards choices, the styles and their example images, and the web
/// client script that shows the choices in Settings &gt; Display.
/// </summary>
[ApiController]
[Route("TitleCards")]
public partial class TitleCardsController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";

    /// <summary>The settings' key for Jellyfin's own library images (title cards off).</summary>
    private const string JellyfinKey = "jellyfin";

    private readonly UserPreferenceStore _preferences;
    private readonly IUserManager _userManager;
    private readonly ChangeMonitor _monitor;
    private readonly WebClientStatus _webClient;
    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleCardsController"/> class.
    /// </summary>
    /// <param name="preferences">Per-user choices.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="monitor">Builds cards for newly chosen looks.</param>
    /// <param name="webClient">Whether the web client shows the choices.</param>
    /// <param name="taskManager">Runs the refresh task on request.</param>
    public TitleCardsController(UserPreferenceStore preferences, IUserManager userManager, ChangeMonitor monitor, WebClientStatus webClient, ITaskManager taskManager)
    {
        _preferences = preferences;
        _userManager = userManager;
        _monitor = monitor;
        _webClient = webClient;
        _taskManager = taskManager;
    }

    /// <summary>
    /// The signed-in user's choice.
    /// </summary>
    /// <returns>The choice, and what applies when it is unset.</returns>
    [HttpGet("Preference")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PreferenceDto> GetPreference()
    {
        if (CurrentUser() is not { } userId)
        {
            return Unauthorized();
        }

        var config = Plugin.Instance!.Configuration;
        var preference = _preferences.Get(userId);
        return new PreferenceDto
        {
            ShowTitleCards = preference.ShowTitleCards ?? config.ShowTitleCardsByDefault,
            IsDefault = preference.ShowTitleCards is null,
            ServerDefault = config.ShowTitleCardsByDefault,
            CropToFill = preference.CropToFill ?? config.CropToFill,
            CropIsDefault = preference.CropToFill is null,
            ServerCropDefault = config.CropToFill,
            Style = CardStyles.Info(_preferences.LookFor(userId, config).Style).Key,
            StyleIsDefault = CardStyles.Parse(preference.Style) is null,
            ServerStyle = CardStyles.Info(config.GetDefaultLook().Style).Key,
            ShowTitle = preference.ShowTitle ?? config.ShowTitleByDefault,
            TitleIsDefault = preference.ShowTitle is null,
            ServerShowTitle = config.ShowTitleByDefault,
        };
    }

    /// <summary>
    /// Saves the signed-in user's choice. Applies in every client from its next home-screen load.
    /// </summary>
    /// <param name="request">The changes; fields left out stay as they are.</param>
    /// <returns>The saved choice.</returns>
    [HttpPost("Preference")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PreferenceDto> SetPreference([FromBody] PreferenceRequest request)
    {
        if (CurrentUser() is not { } userId)
        {
            return Unauthorized();
        }

        if (!request.IsValid)
        {
            return BadRequest("Unknown style");
        }

        _preferences.Set(userId, request.ApplyTo(_preferences.Get(userId)));
        _monitor.ChoicesChanged();
        return GetPreference();
    }

    /// <summary>
    /// Every user's choice, for the admin settings page.
    /// </summary>
    /// <returns>Users and their choices (null follows the server default).</returns>
    [HttpGet("Preferences")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IEnumerable<UserPreferenceDto>> GetPreferences()
        => _userManager.GetUsers()
            .OrderBy(user => user.Username, StringComparer.OrdinalIgnoreCase)
            .Select(user => new UserPreferenceDto
            {
                UserId = user.Id,
                Name = user.Username,
                ShowTitleCards = _preferences.Get(user.Id).ShowTitleCards,
                CropToFill = _preferences.Get(user.Id).CropToFill,
                Style = CardStyles.Parse(_preferences.Get(user.Id).Style) is { } style ? CardStyles.Info(style).Key : null,
                ShowTitle = _preferences.Get(user.Id).ShowTitle,
            })
            .ToList();

    /// <summary>
    /// Sets a user's choice on their behalf (the same choice they can make in Settings &gt; Display).
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The changes; fields left out stay as they are.</param>
    /// <returns>No content.</returns>
    [HttpPost("Preferences/{userId}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult SetUserPreference([FromRoute] Guid userId, [FromBody] PreferenceRequest request)
    {
        if (_userManager.GetUserById(userId) is null)
        {
            return NotFound();
        }

        if (!request.IsValid)
        {
            return BadRequest("Unknown style");
        }

        _preferences.Set(userId, request.ApplyTo(_preferences.Get(userId)));
        _monitor.ChoicesChanged();
        return NoContent();
    }

    /// <summary>
    /// Rebuilds every card now, as the nightly refresh does (Scheduled Tasks &gt; Refresh title cards).
    /// </summary>
    /// <returns>No content; the task runs in the background.</returns>
    [HttpPost("Refresh")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Refresh()
    {
        _taskManager.QueueScheduledTask<RefreshTitleCardsTask>();
        return NoContent();
    }

    /// <summary>
    /// What a browser found on Settings &gt; Display: whether it could show the choices there.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <returns>No content.</returns>
    [HttpPost("ClientReport")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult ReportClient([FromBody] ClientReportRequest report)
    {
        _webClient.Report(report.Shown, report.Detail);
        return NoContent();
    }

    /// <summary>
    /// Whether the web client shows the choices, for the plugin's settings page.
    /// </summary>
    /// <returns>The status.</returns>
    [HttpGet("ClientStatus")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ClientStatusDto> GetClientStatus() => new ClientStatusDto
    {
        ScriptAdded = _webClient.ScriptAdded,
        LastShown = _webClient.LastShown,
        LastMissing = _webClient.LastMissing,
        IsMissing = _webClient.IsMissing,
        MissingDetail = _webClient.MissingDetail,
    };

    /// <summary>
    /// The choices for a user's library images, in the order the settings show them: Jellyfin's
    /// own images (key "jellyfin", the same as turning title cards off), then the card styles.
    /// </summary>
    /// <returns>Each choice's key, name and description.</returns>
    [HttpGet("Styles")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IEnumerable<StyleDto>> GetStyles()
        => new List<StyleDto>
        {
            new StyleDto
            {
                Key = JellyfinKey,
                Label = "Jellyfin's images",
                Description = "Jellyfin's own library images: one backdrop with the library name, made and refreshed by Jellyfin. No title cards.",
                IsJellyfin = true,
            },
        }.Concat(CardStyles.All.Select(info => new StyleDto { Key = info.Key, Label = info.Label, Description = info.Description })).ToList();

    /// <summary>
    /// An example card for a style, drawn from public domain artwork, for the settings pages.
    /// </summary>
    /// <param name="name">"&lt;style&gt;.jpg", or "&lt;style&gt;-plain.jpg" for the version without the library name.</param>
    /// <returns>The image.</returns>
    [HttpGet("Examples/{name}")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult GetExample([FromRoute] string name)
    {
        var match = ExampleName().Match(name);
        if (!match.Success || (CardStyles.Parse(match.Groups[1].Value) is null && match.Groups[1].Value != JellyfinKey))
        {
            return NotFound();
        }

        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("examples." + name);
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        return File(stream, "image/jpeg");
    }

    /// <summary>
    /// The web client script that adds the setting to Settings &gt; Display (loaded through the
    /// File Transformation plugin).
    /// </summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetClientScript()
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("title-cards-client.js");
        if (stream is null)
        {
            return NotFound();
        }

        // Checked with the server on every load, so a plugin update reaches browsers straight away.
        Response.Headers.CacheControl = "no-cache";
        return File(stream, "application/javascript; charset=utf-8");
    }

    private Guid? CurrentUser()
        => Guid.TryParse(User.FindFirst(UserIdClaim)?.Value, out var userId) && userId != Guid.Empty ? userId : null;

    [GeneratedRegex("^([a-z]+)(-plain)?\\.jpg$")]
    private static partial Regex ExampleName();
}

/// <summary>
/// What the web client script found on Settings &gt; Display.
/// </summary>
public sealed class ClientReportRequest
{
    /// <summary>Gets or sets a value indicating whether the choices were shown.</summary>
    public bool Shown { get; set; }

    /// <summary>Gets or sets, when they weren't, what the page looked like (for a bug report).</summary>
    public string? Detail { get; set; }
}

/// <summary>
/// Whether the web client shows the Title Cards choices.
/// </summary>
public sealed class ClientStatusDto
{
    /// <summary>Gets or sets a value indicating whether the script was added to the web client (File Transformation is installed).</summary>
    public bool ScriptAdded { get; set; }

    /// <summary>Gets or sets when a browser last showed the choices.</summary>
    public DateTime? LastShown { get; set; }

    /// <summary>Gets or sets when a browser last found no place for them.</summary>
    public DateTime? LastMissing { get; set; }

    /// <summary>Gets or sets a value indicating whether the latest report is of them missing.</summary>
    public bool IsMissing { get; set; }

    /// <summary>Gets or sets what the page looked like when they were missing.</summary>
    public string? MissingDetail { get; set; }
}

/// <summary>
/// A card style as the settings pages show it.
/// </summary>
public sealed class StyleDto
{
    /// <summary>Gets or sets the style's key, as saved in choices.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the style's name.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets one line on what it looks like.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this is Jellyfin's own images (title cards off) rather than a style.</summary>
    public bool IsJellyfin { get; set; }
}

/// <summary>
/// A user's choice as the API reports it.
/// </summary>
public sealed class PreferenceDto
{
    /// <summary>Gets or sets a value indicating whether the user sees title cards.</summary>
    public bool ShowTitleCards { get; set; }

    /// <summary>Gets or sets a value indicating whether that comes from the server default.</summary>
    public bool IsDefault { get; set; }

    /// <summary>Gets or sets a value indicating whether users who haven't chosen see cards.</summary>
    public bool ServerDefault { get; set; }

    /// <summary>Gets or sets a value indicating whether the user's cards crop covers to fill their tiles.</summary>
    public bool CropToFill { get; set; }

    /// <summary>Gets or sets a value indicating whether that comes from the server default.</summary>
    public bool CropIsDefault { get; set; }

    /// <summary>Gets or sets a value indicating whether users who haven't chosen get cropped covers.</summary>
    public bool ServerCropDefault { get; set; }

    /// <summary>Gets or sets the user's card style (a key from TitleCards/Styles).</summary>
    public string Style { get; set; } = "grid";

    /// <summary>Gets or sets a value indicating whether that comes from the server default.</summary>
    public bool StyleIsDefault { get; set; }

    /// <summary>Gets or sets the style for users who haven't chosen.</summary>
    public string ServerStyle { get; set; } = "grid";

    /// <summary>Gets or sets a value indicating whether the user's cards carry the library name.</summary>
    public bool ShowTitle { get; set; }

    /// <summary>Gets or sets a value indicating whether that comes from the server default.</summary>
    public bool TitleIsDefault { get; set; }

    /// <summary>Gets or sets a value indicating whether cards carry the library name for users who haven't chosen.</summary>
    public bool ServerShowTitle { get; set; }
}

/// <summary>
/// A user's choice as the admin settings page shows it.
/// </summary>
public sealed class UserPreferenceDto
{
    /// <summary>Gets or sets the user's id.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the user's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the choice; null follows the server default.</summary>
    public bool? ShowTitleCards { get; set; }

    /// <summary>Gets or sets the crop choice; null follows the server default.</summary>
    public bool? CropToFill { get; set; }

    /// <summary>Gets or sets the style choice; null follows the server default.</summary>
    public string? Style { get; set; }

    /// <summary>Gets or sets the library-name choice; null follows the server default.</summary>
    public bool? ShowTitle { get; set; }
}

/// <summary>
/// Changes to a user's choices. Fields left out (or null) stay as they are; fields named in
/// <see cref="Reset"/> return to the server default.
/// </summary>
public sealed class PreferenceRequest
{
    /// <summary>Gets or sets whether the user sees title cards.</summary>
    public bool? ShowTitleCards { get; set; }

    /// <summary>Gets or sets whether the user's cards crop covers to fill their tiles.</summary>
    public bool? CropToFill { get; set; }

    /// <summary>Gets or sets the card style (a key from TitleCards/Styles).</summary>
    public string? Style { get; set; }

    /// <summary>Gets or sets whether the user's cards carry the library name.</summary>
    public bool? ShowTitle { get; set; }

    /// <summary>
    /// Gets or sets the fields to return to the server default ("ShowTitleCards", "CropToFill",
    /// "Style", "ShowTitle").
    /// </summary>
    public string[]? Reset { get; set; }

    /// <summary>Gets a value indicating whether the style, if given, is one the plugin knows.</summary>
    public bool IsValid => Style is null || CardStyles.Parse(Style) is not null;

    /// <summary>
    /// Applies these changes to a user's current choices.
    /// </summary>
    /// <param name="current">The current choices.</param>
    /// <returns>The new choices.</returns>
    public UserPreference ApplyTo(UserPreference current)
    {
        bool Resets(string field) => Reset?.Contains(field, StringComparer.OrdinalIgnoreCase) == true;
        return new UserPreference
        {
            ShowTitleCards = Resets(nameof(ShowTitleCards)) ? null : ShowTitleCards ?? current.ShowTitleCards,
            CropToFill = Resets(nameof(CropToFill)) ? null : CropToFill ?? current.CropToFill,
            Style = Resets(nameof(Style)) ? null : (CardStyles.Parse(Style) is { } style ? CardStyles.Info(style).Key : current.Style),
            ShowTitle = Resets(nameof(ShowTitle)) ? null : ShowTitle ?? current.ShowTitle,
        };
    }
}
