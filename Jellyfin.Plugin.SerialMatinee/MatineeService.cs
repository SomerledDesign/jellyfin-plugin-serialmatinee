using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.SerialMatinee.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>Owns the serial list, the on-disk cursor, the matinee program and the "chapter actually played" listener.</summary>
public sealed class MatineeService : IHostedService
{
    private static readonly HashSet<string> _hsVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts", ".wmv", ".divx", ".ogv"
    };

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly ILibraryManager _libraryManager;
    private readonly ISessionManager _sessionManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<MatineeService> _logger;
    private readonly object _objLock = new();
    private readonly Random _rng = new();
    private List<SerialInfo> _lstSerials = new();
    private MatineeState _state = new();
    private bool _bScanned;

    public MatineeService(ILibraryManager libraryManager, ISessionManager sessionManager, IProviderManager providerManager, IFileSystem fileSystem, ILogger<MatineeService> logger)
    {
        _libraryManager = libraryManager;
        _sessionManager = sessionManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private static string StatePath
    {
        get
        {
            string? strDir = Path.GetDirectoryName(Plugin.Instance?.ConfigurationFilePath ?? string.Empty);
            return Path.Combine(string.IsNullOrEmpty(strDir) ? "." : strDir, "SerialMatinee.state.json");
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        lock (_objLock)
        {
            LoadStateLocked();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                Rescan("startup");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SerialMatinee: startup scan failed");
            }
        });
        _logger.LogInformation("SerialMatinee: started, state file {Path}", StatePath);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        return Task.CompletedTask;
    }

    // ---------- scanning ----------

    public void Rescan(string strReason)
    {
        lock (_objLock)
        {
            ScanLocked(strReason);
        }
    }

    private void ScanLocked(string strReason)
    {
        string strRoot = Config.strSerialsPath;
        var lstSerials = new List<SerialInfo>();
        var lstSkipped = new List<string>();

        if (string.IsNullOrWhiteSpace(strRoot) || !Directory.Exists(strRoot))
        {
            _logger.LogWarning("SerialMatinee: serials folder {Path} does not exist; no serials will play (scan: {Reason})", strRoot, strReason);
        }
        else
        {
            try
            {
                foreach (string strFile in Directory.EnumerateFiles(strRoot).Where(IsVideo).OrderBy(Path.GetFileName, NaturalComparer.Instance))
                {
                    lstSkipped.Add(Path.GetFileName(strFile));
                    _logger.LogInformation("SerialMatinee: skipped loose (unsplit) file {File}", Path.GetFileName(strFile));
                }

                foreach (string strDir in Directory.EnumerateDirectories(strRoot).Where(d => !Path.GetFileName(d).StartsWith('.')).OrderBy(Path.GetFileName, NaturalComparer.Instance))
                {
                    string strName = Path.GetFileName(strDir);
                    try
                    {
                        var lstChapters = FindChapters(strDir, strName);
                        if (lstChapters.Count == 0)
                        {
                            lstSkipped.Add(strName + "/");
                            _logger.LogInformation("SerialMatinee: skipped folder {Folder} (no chapter video files or chapter folders)", strName);
                            continue;
                        }

                        lstSerials.Add(new SerialInfo { strName = strName, strFolderPath = strDir, lstChapters = lstChapters });
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        lstSkipped.Add(strName + "/ (permission denied)");
                        _logger.LogWarning(ex, "SerialMatinee: permission denied reading serial folder {Folder}; skipped", strName);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                _bScanned = true;
                _logger.LogError(ex, "SerialMatinee: permission denied reading serials folder {Path}; keeping the previously saved place", strRoot);
                return;
            }
        }

        _lstSerials = lstSerials;
        _bScanned = true;
        _state.lstSkippedOnLastScan = lstSkipped;
        _state.strLastScanUtc = DateTime.UtcNow.ToString("o");

        for (int i32Index = 0; i32Index < lstSerials.Count; i32Index++)
        {
            _logger.LogInformation("SerialMatinee: serial {Index}: {Name} ({Count} chapters)", i32Index + 1, lstSerials[i32Index].strName, lstSerials[i32Index].lstChapters.Count);
        }

        ValidateCursorLocked();
        SaveStateLocked();

        // Pre-register the next chapter and the slot files so the first showing is ready (and runtimes get probed).
        string? strNextPath = CurrentChapterPathLocked();
        if (strNextPath is not null)
        {
            EnsureItem(strNextPath);
        }

        foreach (string strSlotFile in AllSlotFiles())
        {
            EnsureItem(strSlotFile);
        }

        _logger.LogInformation(
            "SerialMatinee: scan ({Reason}) found {Serials} serial(s), skipped {Skipped} item(s). Next up: {Serial} / {Chapter}",
            strReason,
            lstSerials.Count,
            lstSkipped.Count,
            _state.strNextSerial ?? "(none)",
            _state.strNextChapter ?? "(none)");
    }

    /// <summary>
    /// v0.1.1: a chapter is a video file directly in the serial folder, or a subfolder ("Chapter 1") holding a video.
    /// Returns chapter ids relative to the serial folder (e.g. "Chapter 2 - B.mkv" or "Chapter 1/Captain America_ 1944 Serial - #1.mp4"),
    /// ordered naturally by the chapter file or folder name. v0.1 ids (plain file names) are therefore unchanged.
    /// </summary>
    private List<string> FindChapters(string strDir, string strSerialName)
    {
        var lstFound = new List<(string strKey, string strRel)>();
        foreach (string strFile in Directory.EnumerateFiles(strDir).Where(IsVideo))
        {
            string strFileName = Path.GetFileName(strFile);
            lstFound.Add((strFileName, strFileName));
        }

        foreach (string strSub in Directory.EnumerateDirectories(strDir).Where(d => !Path.GetFileName(d).StartsWith('.')).OrderBy(Path.GetFileName, NaturalComparer.Instance))
        {
            string strSubName = Path.GetFileName(strSub);
            var lstVideos = Directory.EnumerateFiles(strSub).Where(IsVideo).Select(f => Path.GetFileName(f)!).OrderBy(f => f, NaturalComparer.Instance).ToList();
            if (lstVideos.Count == 0)
            {
                _logger.LogInformation("SerialMatinee: {Serial}: chapter folder {Folder} has no video; ignored", strSerialName, strSubName);
                continue;
            }

            if (lstVideos.Count > 1)
            {
                _logger.LogWarning("SerialMatinee: {Serial}: chapter folder {Folder} has {Count} videos ({Names}); using {Chosen}", strSerialName, strSubName, lstVideos.Count, string.Join(", ", lstVideos), lstVideos[0]);
            }

            lstFound.Add((strSubName, strSubName + "/" + lstVideos[0]));
        }

        return lstFound
            .OrderBy(c => c.strKey, NaturalComparer.Instance)
            .ThenBy(c => c.strRel, NaturalComparer.Instance)
            .Select(c => c.strRel)
            .ToList();
    }

    private static bool IsVideo(string strPath)
    {
        string strName = Path.GetFileName(strPath);
        return !strName.StartsWith('.') && _hsVideoExtensions.Contains(Path.GetExtension(strPath));
    }

    // ---------- cursor ----------

    private void ValidateCursorLocked()
    {
        if (_lstSerials.Count == 0)
        {
            return; // keep whatever was saved; nothing to play right now
        }

        int i32Serial = IndexOfSerial(_state.strNextSerial);
        if (i32Serial < 0)
        {
            // Unknown or removed serial: go to the first unfinished serial that sorts after it.
            int i32After = -1;
            if (_state.strNextSerial is not null)
            {
                i32After = _lstSerials.FindLastIndex(s => NaturalComparer.Instance.Compare(s.strName, _state.strNextSerial) < 0);
            }

            if (_state.strNextSerial is not null)
            {
                _logger.LogWarning("SerialMatinee: saved serial {Serial} is gone; moving on", _state.strNextSerial);
            }

            MoveToNextSerialLocked(i32After);
            return;
        }

        var serial = _lstSerials[i32Serial];
        if (_state.strNextChapter is null || !serial.lstChapters.Contains(_state.strNextChapter))
        {
            string? strFallback = _state.strNextChapter is null
                ? serial.lstChapters[0]
                : serial.lstChapters.FirstOrDefault(c => NaturalComparer.Instance.Compare(c, _state.strNextChapter) > 0);
            if (strFallback is null)
            {
                _logger.LogWarning("SerialMatinee: saved chapter {Chapter} is gone and nothing follows it; serial {Serial} treated as finished", _state.strNextChapter, serial.strName);
                MarkFinishedLocked(serial.strName);
                MoveToNextSerialLocked(i32Serial);
            }
            else
            {
                if (_state.strNextChapter is not null)
                {
                    _logger.LogWarning("SerialMatinee: saved chapter {Chapter} is gone; using {Fallback}", _state.strNextChapter, strFallback);
                }

                _state.strNextChapter = strFallback;
            }
        }
    }

    private int IndexOfSerial(string? strName) =>
        strName is null ? -1 : _lstSerials.FindIndex(s => string.Equals(s.strName, strName, StringComparison.Ordinal));

    private void MarkFinishedLocked(string strName)
    {
        if (!_state.lstFinishedSerials.Contains(strName))
        {
            _state.lstFinishedSerials.Add(strName);
        }
    }

    /// <summary>Moves to the next serial after index i32From that is not finished, wrapping around. If every serial is finished, starts a fresh round.</summary>
    private void MoveToNextSerialLocked(int i32From)
    {
        int u32Count = _lstSerials.Count;
        if (u32Count == 0)
        {
            _state.strNextSerial = null;
            _state.strNextChapter = null;
            return;
        }

        for (int i32Step = 1; i32Step <= u32Count; i32Step++)
        {
            int i32Index = (((i32From + i32Step) % u32Count) + u32Count) % u32Count;
            var serial = _lstSerials[i32Index];
            if (!_state.lstFinishedSerials.Contains(serial.strName))
            {
                _state.strNextSerial = serial.strName;
                _state.strNextChapter = serial.lstChapters[0];
                return;
            }
        }

        _logger.LogInformation("SerialMatinee: every serial has been finished; starting a new round");
        _state.lstFinishedSerials.Clear();
        int i32Wrap = (((i32From + 1) % u32Count) + u32Count) % u32Count;
        _state.strNextSerial = _lstSerials[i32Wrap].strName;
        _state.strNextChapter = _lstSerials[i32Wrap].lstChapters[0];
    }

    private string? CurrentChapterPathLocked()
    {
        int i32Serial = IndexOfSerial(_state.strNextSerial);
        if (i32Serial < 0 || _state.strNextChapter is null)
        {
            return null;
        }

        return Path.Combine(_lstSerials[i32Serial].strFolderPath, _state.strNextChapter.Replace('/', Path.DirectorySeparatorChar));
    }

    private void AdvanceLocked(string strBy, string strHow)
    {
        int i32Serial = IndexOfSerial(_state.strNextSerial);
        if (i32Serial < 0)
        {
            MoveToNextSerialLocked(-1);
            SaveStateLocked();
            return;
        }

        var serial = _lstSerials[i32Serial];
        _state.lstHistory.Insert(0, new HistoryEntry { strSerial = serial.strName, strChapter = _state.strNextChapter ?? string.Empty, strUtc = DateTime.UtcNow.ToString("o"), strBy = strBy, strHow = strHow });
        if (_state.lstHistory.Count > 50)
        {
            _state.lstHistory.RemoveRange(50, _state.lstHistory.Count - 50);
        }

        _state.strLastPlayedUtc = DateTime.UtcNow.ToString("o");
        _state.strLastPlayedBy = strBy;

        int i32Chapter = _state.strNextChapter is null ? -1 : serial.lstChapters.IndexOf(_state.strNextChapter);
        if (i32Chapter >= 0 && i32Chapter + 1 < serial.lstChapters.Count)
        {
            _state.strNextChapter = serial.lstChapters[i32Chapter + 1];
        }
        else
        {
            _logger.LogInformation("SerialMatinee: finished serial {Serial}", serial.strName);
            MarkFinishedLocked(serial.strName);
            MoveToNextSerialLocked(i32Serial);
        }

        SaveStateLocked();
        _logger.LogInformation("SerialMatinee: advanced ({How} by {By}). Next up: {Serial} / {Chapter}", strHow, strBy, _state.strNextSerial, _state.strNextChapter);
        string? strNext = CurrentChapterPathLocked();
        if (strNext is not null)
        {
            EnsureItem(strNext);
        }
    }

    // ---------- playback listener ----------

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (e.Item is null)
            {
                return;
            }

            lock (_objLock)
            {
                string? strPath = CurrentChapterPathLocked();
                if (strPath is null || e.Item.Id != ItemIdFor(strPath))
                {
                    return;
                }

                long? i64Runtime = _libraryManager.GetItemById(e.Item.Id)?.RunTimeTicks ?? e.Item.RunTimeTicks ?? e.MediaInfo?.RunTimeTicks;
                long i64Position = e.PlaybackPositionTicks ?? 0;
                bool bPlayed = e.PlayedToCompletion;
                if (!bPlayed && i64Runtime.HasValue && i64Runtime.Value > 0 && i64Position > 0)
                {
                    int i32Pct = Math.Clamp(Config.i32PlayedPercent, 1, 100);
                    bPlayed = (i64Position * 100) >= (i64Runtime.Value * i32Pct) || i64Position >= i64Runtime.Value - TimeSpan.TicksPerSecond * 5;
                }

                string strBy = e.Users?.FirstOrDefault()?.Username ?? e.DeviceName ?? "unknown";
                _logger.LogInformation(
                    "SerialMatinee: chapter {Chapter} stopped at {Pos} of {Runtime} ticks (played-to-completion={Ptc}) by {By}; counts as played: {Played}",
                    _state.strNextChapter,
                    i64Position,
                    i64Runtime?.ToString() ?? "unknown",
                    e.PlayedToCompletion,
                    strBy,
                    bPlayed);
                if (bPlayed)
                {
                    AdvanceLocked(strBy, "played");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: error handling PlaybackStopped");
        }
    }

    // ---------- program ----------

    public IEnumerable<IntroInfo> GetProgram(BaseItem item, User user)
    {
        var cfg = Config;
        if (!cfg.bEnabled || item is not Movie)
        {
            return Enumerable.Empty<IntroInfo>();
        }

        if (!string.IsNullOrWhiteSpace(cfg.strAllowedUserNames))
        {
            var hsUsers = cfg.strAllowedUserNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!hsUsers.Contains(user.Username))
            {
                return Enumerable.Empty<IntroInfo>();
            }
        }

        var lstProgram = new List<IntroInfo>();
        var lstNames = new List<string>();
        lock (_objLock)
        {
            if (!_bScanned)
            {
                ScanLocked("first request");
            }

            var hsUsed = new HashSet<string>(AllSlotFixedFiles(), StringComparer.Ordinal);
            foreach (string strSlot in cfg.strSlotOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string? strPath = strSlot.ToLowerInvariant() switch
                {
                    "serial" => CurrentChapterPathLocked(),
                    "refreshment" => PickFrom(cfg.strRefreshmentPath, hsUsed),
                    "comingsoon" => PickFrom(cfg.strComingSoonPath, hsUsed),
                    "preroll" => PickFrom(cfg.strPreRollPath, hsUsed),
                    _ => null
                };
                if (strPath is null || !File.Exists(strPath))
                {
                    continue;
                }

                hsUsed.Add(strPath);
                Guid guidId = EnsureItem(strPath);
                lstProgram.Add(new IntroInfo { ItemId = guidId, Path = strPath });
                lstNames.Add(strSlot + "=" + Path.GetFileName(strPath));
            }
        }

        _logger.LogInformation("SerialMatinee: program for {Movie} ({User}): {Program}", item.Name, user.Username, lstNames.Count == 0 ? "(empty)" : string.Join(" | ", lstNames));
        return lstProgram;
    }

    private static IEnumerable<string> SlotPaths()
    {
        var cfg = Config;
        return new[] { cfg.strRefreshmentPath, cfg.strComingSoonPath, cfg.strPreRollPath }.Where(p => !string.IsNullOrWhiteSpace(p));
    }

    /// <summary>Slot paths that point at a single file; folder slots never pick these, so a bumper set as a file is not reused as a pre-roll.</summary>
    private static IEnumerable<string> AllSlotFixedFiles() => SlotPaths().Where(File.Exists);

    private static IEnumerable<string> AllSlotFiles()
    {
        foreach (string strPath in SlotPaths())
        {
            if (File.Exists(strPath))
            {
                yield return strPath;
            }
            else if (Directory.Exists(strPath))
            {
                foreach (string strFile in Directory.EnumerateFiles(strPath).Where(IsVideo))
                {
                    yield return strFile;
                }
            }
        }
    }

    private string? PickFrom(string strPath, HashSet<string> hsExclude)
    {
        if (string.IsNullOrWhiteSpace(strPath))
        {
            return null;
        }

        if (File.Exists(strPath))
        {
            return IsVideo(strPath) ? strPath : null;
        }

        if (!Directory.Exists(strPath))
        {
            return null;
        }

        var lstFiles = Directory.EnumerateFiles(strPath).Where(IsVideo).Where(f => !hsExclude.Contains(f)).ToList();
        return lstFiles.Count == 0 ? null : lstFiles[_rng.Next(lstFiles.Count)];
    }

    // ---------- library items ----------

    private Guid ItemIdFor(string strPath) => _libraryManager.GetNewItemId("serialmatinee:" + strPath, typeof(Video));

    /// <summary>Intros must be database items. Create a plain Video item (no library, not on the home screen) the way Local Intros does.</summary>
    private Guid EnsureItem(string strPath)
    {
        Guid guidId = ItemIdFor(strPath);
        try
        {
            if (_libraryManager.GetItemById(guidId) is null)
            {
                var video = new Video
                {
                    Id = guidId,
                    Path = strPath,
                    Name = Path.GetFileNameWithoutExtension(strPath),
                    ProviderIds = new Dictionary<string, string> { { "SerialMatinee", strPath } }
                };
                _libraryManager.CreateItem(video, null);
                _providerManager.QueueRefresh(guidId, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Normal);
                _logger.LogDebug("SerialMatinee: registered {Path}", strPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not register {Path}", strPath);
        }

        return guidId;
    }

    // ---------- state file ----------

    private void LoadStateLocked()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                _state = JsonSerializer.Deserialize<MatineeState>(File.ReadAllText(StatePath)) ?? new MatineeState();
                _logger.LogInformation("SerialMatinee: loaded state. Next up: {Serial} / {Chapter}", _state.strNextSerial ?? "(none)", _state.strNextChapter ?? "(none)");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not read {Path}; starting fresh", StatePath);
            _state = new MatineeState();
        }
    }

    private void SaveStateLocked()
    {
        try
        {
            string strTemp = StatePath + ".tmp";
            File.WriteAllText(strTemp, JsonSerializer.Serialize(_state, _jsonOptions));
            File.Move(strTemp, StatePath, true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not write {Path}", StatePath);
        }
    }

    // ---------- admin ----------

    public object GetStatus()
    {
        lock (_objLock)
        {
            return new
            {
                strNextSerial = _state.strNextSerial,
                strNextChapter = _state.strNextChapter,
                strStatePath = StatePath,
                strLastScanUtc = _state.strLastScanUtc,
                lstSerials = _lstSerials.Select(s => new { s.strName, u32Chapters = s.lstChapters.Count, bFinished = _state.lstFinishedSerials.Contains(s.strName), lstChapters = s.lstChapters }).ToList(),
                lstSkipped = _state.lstSkippedOnLastScan,
                lstHistory = _state.lstHistory.Take(10).ToList()
            };
        }
    }

    public void Skip(string strBy)
    {
        lock (_objLock)
        {
            AdvanceLocked(strBy, "admin skip");
        }
    }

    public void Previous()
    {
        lock (_objLock)
        {
            int i32Serial = IndexOfSerial(_state.strNextSerial);
            if (i32Serial < 0)
            {
                return;
            }

            var serial = _lstSerials[i32Serial];
            int i32Chapter = _state.strNextChapter is null ? 0 : serial.lstChapters.IndexOf(_state.strNextChapter);
            if (i32Chapter > 0)
            {
                _state.strNextChapter = serial.lstChapters[i32Chapter - 1];
            }
            else
            {
                int i32Prev = (i32Serial - 1 + _lstSerials.Count) % _lstSerials.Count;
                var prev = _lstSerials[i32Prev];
                _state.lstFinishedSerials.Remove(prev.strName);
                _state.strNextSerial = prev.strName;
                _state.strNextChapter = prev.lstChapters[^1];
            }

            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin stepped back. Next up: {Serial} / {Chapter}", _state.strNextSerial, _state.strNextChapter);
        }
    }

    public bool Jump(string strSerial, string? strChapter)
    {
        lock (_objLock)
        {
            int i32Serial = IndexOfSerial(strSerial);
            if (i32Serial < 0)
            {
                return false;
            }

            var serial = _lstSerials[i32Serial];
            string strTarget = strChapter is not null && serial.lstChapters.Contains(strChapter) ? strChapter : serial.lstChapters[0];
            _state.lstFinishedSerials.Remove(serial.strName);
            _state.strNextSerial = serial.strName;
            _state.strNextChapter = strTarget;
            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin jump. Next up: {Serial} / {Chapter}", _state.strNextSerial, _state.strNextChapter);
            return true;
        }
    }

    public void Reset()
    {
        lock (_objLock)
        {
            _state.lstFinishedSerials.Clear();
            _state.strNextSerial = null;
            _state.strNextChapter = null;
            MoveToNextSerialLocked(-1);
            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin reset. Next up: {Serial} / {Chapter}", _state.strNextSerial ?? "(none)", _state.strNextChapter ?? "(none)");
        }
    }
}
