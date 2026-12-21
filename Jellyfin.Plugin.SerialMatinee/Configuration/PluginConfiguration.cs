using System.Collections.Generic;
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

    /// <summary>
    /// Jellyfin user IDs (32 hex digits, no dashes) that get a serial chapter. Opt-in: a user who is not listed still gets the
    /// refreshment, Coming Soon and pre-roll slots, but no serial, and their bookmark never moves. Filled in from the plugin page.
    /// </summary>
    public List<string> lstSerialUserIds { get; set; } = new();

    /// <summary>
    /// Optional. User name that inherits the old shared (v0.1 to v0.2) bookmark the first time per-user bookmarks are created.
    /// If blank, the user who last played a chapter, or the only user on the server, is used.
    /// </summary>
    public string strLegacyOwnerUserName { get; set; } = string.Empty;

    /// <summary>
    /// Jellyfin library IDs (the library's ItemId from Library/VirtualFolders, 32 hex digits, no dashes) that never get the
    /// matinee program. A movie that belongs to one of these libraries gets no refreshment, Coming Soon, serial chapter or
    /// pre-roll, whoever is watching. Empty means every library is treated as before. Filled in from the plugin page.
    /// </summary>
    public List<string> lstExcludedLibraryIds { get; set; } = new();
}
