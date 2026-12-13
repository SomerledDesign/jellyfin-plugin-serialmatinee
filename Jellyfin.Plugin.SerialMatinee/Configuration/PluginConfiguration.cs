using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SerialMatinee.Configuration;

/// <summary>Plugin settings. Each slot path may be a folder (a random video is picked) or a single file. Empty or missing slots are skipped.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    public bool bEnabled { get; set; } = true;

    public string strSerialsPath { get; set; } = string.Empty;

    public string strRefreshmentPath { get; set; } = string.Empty;

    public string strComingSoonPath { get; set; } = string.Empty;

    public string strPreRollPath { get; set; } = string.Empty;

    /// <summary>Comma-separated slot order. Known slots: refreshment, comingsoon, serial, preroll.</summary>
    public string strSlotOrder { get; set; } = "refreshment,comingsoon,serial,preroll";

    /// <summary>A chapter counts as played once playback stops at or past this percentage.</summary>
    public int i32PlayedPercent { get; set; } = 90;

    /// <summary>Comma-separated Jellyfin user names that get the matinee. Empty means everyone.</summary>
    public string strAllowedUserNames { get; set; } = string.Empty;
}
