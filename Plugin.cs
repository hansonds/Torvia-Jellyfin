using System.Security.Cryptography;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using PhoenicxTorBox.Configuration;

namespace PhoenicxTorBox;

/// <summary>
/// Torvia: TorBox movies and series as Jellyfin libraries, streamed straight from TorBox.
/// Made by Hanson — https://phoenicx.org
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Plugin id, also in build.yaml.</summary>
    public static readonly Guid PluginId = Guid.Parse("d793e3f9-364f-4640-9ebb-7c807bfcb90e");

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;

        // Three-part versions (3.0.0). .NET always adds a fourth part to the file's own version, and
        // Jellyfin can't disable or uninstall a plugin whose two versions differ.
        var v = GetType().Assembly.GetName().Version!;
        SetAttributes(AssemblyFilePath, DataFolderPath, new Version(v.Major, v.Minor, v.Build));

        DataPath = applicationPaths.DataPath;
        ProgramDataPath = applicationPaths.ProgramDataPath;

        if (string.IsNullOrWhiteSpace(Configuration.SigningSecret))
        {
            Configuration.SigningSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            SaveConfiguration();
        }

        // From 2.0.0.2 every movie added with Search & Add is named with its details from the start.
        // Only adds from now on: titles already in the library keep their names.
        if (Configuration.ConfigVersion < 3)
        {
            Configuration.LabelAddsSinceUtc ??= DateTime.UtcNow;
            Configuration.ConfigVersion = 3;
            SaveConfiguration();
        }
    }

    /// <summary>Gets the running plugin.</summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>Gets Jellyfin's data folder.</summary>
    public string DataPath { get; }

    /// <inheritdoc />
    public override string Name => "Torvia";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description =>
        "Torvia — straight from TorBox to Jellyfin. Your TorBox movies and series as Jellyfin libraries, played straight from TorBox. By Hanson — phoenicx.org";

    /// <summary>Gets the folder the .strm files go to.</summary>
    public string LibraryRoot =>
        !string.IsNullOrWhiteSpace(Configuration.LibraryPath)
            ? Configuration.LibraryPath.Trim()
            : Directory.Exists(OldDefaultRoot) ? OldDefaultRoot : NewDefaultRoot;

    /// <summary>
    /// Gets the folder used before 1.24: inside Jellyfin's data folder. Jellyfin 12 drops the extra
    /// versions of movies kept there, so it is moved to <see cref="NewDefaultRoot"/>.
    /// </summary>
    public string OldDefaultRoot => Path.Combine(DataPath, "phoenicx-torbox");

    /// <summary>Gets the default library folder: "torvia" next to Jellyfin's data folder (e.g. /config/torvia).</summary>
    public string NewDefaultRoot => Path.Combine(ProgramDataPath, "torvia");

    /// <summary>Gets Jellyfin's program data folder (/config in Docker).</summary>
    public string ProgramDataPath { get; }

    /// <summary>Gets the movies folder to add as a Movies library.</summary>
    public string MoviesPath => Path.Combine(LibraryRoot, "Movies");

    /// <summary>Gets the shows folder to add as a Shows library.</summary>
    public string ShowsPath => Path.Combine(LibraryRoot, "Shows");

    /// <summary>Gets the folder holding one folder per TorBox tag.</summary>
    public string TagsPath => Path.Combine(LibraryRoot, "Tags");

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "Torvia",
            EnableInMainMenu = true,
            MenuIcon = "cloud",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
        };
    }

    /// <summary>
    /// "Now" in the time zone set on the Torvia tab (or the server's clock when none is set).
    /// Accepts names like Asia/Kolkata, or an offset like +05:30.
    /// </summary>
    public static DateTime LocalNow() => ToLocal(DateTime.UtcNow);

    /// <summary>Converts a UTC time to the time zone set on the Torvia tab.</summary>
    public static DateTime ToLocal(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Local)
        {
            utc = utc.ToUniversalTime();
        }

        var tz = Instance?.Configuration.TimeZone?.Trim();
        if (string.IsNullOrEmpty(tz))
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var zone))
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Unspecified), zone);
        }

        var m = System.Text.RegularExpressions.Regex.Match(tz, @"^(?:UTC|GMT)?\s*([+-])(\d{1,2})(?::?(\d{2}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var offset = new TimeSpan(int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0, 0);
            return DateTime.SpecifyKind(utc + (m.Groups[1].Value == "-" ? -offset : offset), DateTimeKind.Unspecified);
        }

        return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
    }
}
