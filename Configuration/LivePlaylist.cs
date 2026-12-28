namespace PhoenicxTorBox.Configuration;

/// <summary>One Live TV slot in the settings.</summary>
public class LivePlaylist
{
    /// <summary>Gets or sets the name users see.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the M3U link. It can hold a username and password: never log or return it to users.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the playlist is switched on.</summary>
    public bool Enabled { get; set; }
}
