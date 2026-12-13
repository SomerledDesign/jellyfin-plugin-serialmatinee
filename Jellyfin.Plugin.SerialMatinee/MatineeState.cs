using System.Collections.Generic;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>
/// One user's bookmark. Stored by folder and file name so it survives rescans and restarts.
/// The same shape was the single shared bookmark in 0.1.x (SerialMatinee.state.json), which is why the scan fields are still here.
/// </summary>
public class MatineeState
{
    public int i32Version { get; set; } = 1;

    public string? strNextSerial { get; set; }

    public string? strNextChapter { get; set; }

    public List<string> lstFinishedSerials { get; set; } = new();

    public string? strLastPlayedUtc { get; set; }

    public string? strLastPlayedBy { get; set; }

    public string? strLastScanUtc { get; set; }

    public List<string> lstSkippedOnLastScan { get; set; } = new();

    public List<HistoryEntry> lstHistory { get; set; } = new();
}

/// <summary>0.1.3 and later: per-user bookmarks, keyed by Jellyfin user ID (32 hex digits). Lives in SerialMatinee.users.json.</summary>
public class UserStore
{
    public int i32Version { get; set; } = 2;

    /// <summary>True once the old shared bookmark has been handed to a user (or there was none to hand over).</summary>
    public bool bMigrationDone { get; set; }

    public string? strMigratedLegacyTo { get; set; }

    public string? strLastScanUtc { get; set; }

    public List<string> lstSkippedOnLastScan { get; set; } = new();

    public Dictionary<string, MatineeState> dicUsers { get; set; } = new();
}

public class HistoryEntry
{
    public string strSerial { get; set; } = string.Empty;

    public string strChapter { get; set; } = string.Empty;

    public string strUtc { get; set; } = string.Empty;

    public string strBy { get; set; } = string.Empty;

    public string strHow { get; set; } = string.Empty;
}

public class SerialInfo
{
    public string strName { get; set; } = string.Empty;

    public string strFolderPath { get; set; } = string.Empty;

    public List<string> lstChapters { get; set; } = new();
}
