using System.Collections.Generic;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>Persistent, server-wide cursor. Stored by folder and file name so it survives rescans and restarts.</summary>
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
