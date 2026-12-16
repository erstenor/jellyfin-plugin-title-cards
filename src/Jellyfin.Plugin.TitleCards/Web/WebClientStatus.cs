namespace Jellyfin.Plugin.TitleCards.Web;

/// <summary>
/// Whether the web client's Settings &gt; Display page shows the Title Cards choices: whether the
/// script is added to the web client at all (needs File Transformation), and what the script
/// last reported from a browser. The script finds its place on that page by one of Jellyfin's
/// own settings, so a Jellyfin update that changes the page can hide the choices; the plugin's
/// settings page warns the admin when that happens.
/// </summary>
public sealed class WebClientStatus
{
    private readonly object _lock = new();

    /// <summary>Gets a value indicating whether the script was added to the web client this server start.</summary>
    public bool ScriptAdded { get; private set; }

    /// <summary>Gets when a browser last showed the choices on the Display page.</summary>
    public DateTime? LastShown { get; private set; }

    /// <summary>Gets when a browser last opened the Display page and found no place for the choices.</summary>
    public DateTime? LastMissing { get; private set; }

    /// <summary>Gets what the script reported about the page that time (its version and layout).</summary>
    public string? MissingDetail { get; private set; }

    /// <summary>Gets a value indicating whether the latest report is of the choices missing.</summary>
    public bool IsMissing
    {
        get
        {
            lock (_lock)
            {
                return LastMissing is { } missing && (LastShown is not { } shown || missing > shown);
            }
        }
    }

    /// <summary>
    /// Records that the script was added to the web client.
    /// </summary>
    public void MarkScriptAdded() => ScriptAdded = true;

    /// <summary>
    /// Records what a browser reported from the Display page.
    /// </summary>
    /// <param name="shown">Whether the choices were shown.</param>
    /// <param name="detail">For a page with no place for them, what the page looked like.</param>
    public void Report(bool shown, string? detail)
    {
        lock (_lock)
        {
            if (shown)
            {
                LastShown = DateTime.UtcNow;
            }
            else
            {
                LastMissing = DateTime.UtcNow;
                MissingDetail = detail is null ? null : detail[..Math.Min(detail.Length, 300)];
            }
        }
    }
}
