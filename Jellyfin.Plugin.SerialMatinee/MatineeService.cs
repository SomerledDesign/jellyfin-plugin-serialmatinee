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

/// <summary>
/// Owns the serial list, the per-user on-disk bookmarks, the matinee program and the "chapter actually played" listener.
/// Each opted-in user has their own bookmark; everybody else only gets the non-serial slots.
/// </summary>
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
    private readonly IUserManager _userManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<MatineeService> _logger;
    private readonly object _objLock = new();
    private readonly Random _rng = new();
    private List<SerialInfo> _lstSerials = new();
    private UserStore _store = new();
    private bool _bScanned;

    public MatineeService(ILibraryManager libraryManager, ISessionManager sessionManager, IProviderManager providerManager, IUserManager userManager, IFileSystem fileSystem, ILogger<MatineeService> logger)
    {
        _libraryManager = libraryManager;
        _sessionManager = sessionManager;
        _providerManager = providerManager;
        _userManager = userManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private static string ConfigDir
    {
        get
        {
            string? strDir = Path.GetDirectoryName(Plugin.Instance?.ConfigurationFilePath ?? string.Empty);
            return string.IsNullOrEmpty(strDir) ? "." : strDir;
        }
    }

    /// <summary>The 0.1.x shared bookmark. Read once for migration; never modified or deleted by this version.</summary>
    private static string LegacyStatePath => Path.Combine(ConfigDir, "SerialMatinee.state.json");

    /// <summary>The per-user bookmarks.</summary>
    private static string StatePath => Path.Combine(ConfigDir, "SerialMatinee.users.json");

    private static string KeyOf(Guid guidUser) => guidUser.ToString("N");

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

    // ---------- users ----------

    /// <summary>Users who opted in to serials (by ID, as stored on the plugin page).</summary>
    private static HashSet<Guid> EnabledUserIds()
    {
        var hsIds = new HashSet<Guid>();
        foreach (string strId in Config.lstSerialUserIds ?? new List<string>())
        {
            if (Guid.TryParse(strId, out Guid guidId) && guidId != Guid.Empty)
            {
                hsIds.Add(guidId);
            }
        }

        return hsIds;
    }

    private string NameOfUser(Guid guidUser)
    {
        try
        {
            return _userManager.GetUserById(guidUser)?.Username ?? "(unknown user)";
        }
        catch
        {
            return "(unknown user)";
        }
    }

    /// <summary>Gets the user's bookmark, creating one at the start of the serial order if the user has none yet.</summary>
    private MatineeState StateFor(Guid guidUser)
    {
        string strKey = KeyOf(guidUser);
        if (!_store.dicUsers.TryGetValue(strKey, out var st))
        {
            st = new MatineeState();
            _store.dicUsers[strKey] = st;
            if (_lstSerials.Count > 0)
            {
                MoveToNextSerialLocked(st, -1);
            }

            _logger.LogInformation("SerialMatinee: new bookmark for user {User} ({Id}); starts at {Serial} / {Chapter}", NameOfUser(guidUser), strKey, st.strNextSerial ?? "(none yet)", st.strNextChapter ?? "(none yet)");
            SaveStateLocked();
        }

        return st;
    }

    // ---------- migration of the shared 0.1.x bookmark ----------

    /// <summary>
    /// The first time per-user bookmarks exist, the old shared bookmark becomes one user's bookmark (that user keeps their place)
    /// and that user is switched on for serials. Everyone else starts unticked and at the beginning when they are ticked.
    /// </summary>
    private void MigrateLegacyLocked()
    {
        if (_store.bMigrationDone)
        {
            return;
        }

        if (!File.Exists(LegacyStatePath))
        {
            _store.bMigrationDone = true;
            SaveStateLocked();
            return;
        }

        MatineeState? legacy;
        try
        {
            legacy = JsonSerializer.Deserialize<MatineeState>(File.ReadAllText(LegacyStatePath));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not read the old shared bookmark {Path}; will retry on the next scan", LegacyStatePath);
            return;
        }

        if (legacy is null)
        {
            _store.bMigrationDone = true;
            SaveStateLocked();
            return;
        }

        User? owner = FindLegacyOwner(legacy);
        if (owner is null)
        {
            _logger.LogWarning("SerialMatinee: found the old shared bookmark ({Serial} / {Chapter}) but cannot tell whose it is. Set 'legacy owner user name' in the plugin configuration; will retry on the next scan", legacy.strNextSerial ?? "(none)", legacy.strNextChapter ?? "(none)");
            return;
        }

        var st = new MatineeState
        {
            strNextSerial = legacy.strNextSerial,
            strNextChapter = legacy.strNextChapter,
            lstFinishedSerials = new List<string>(legacy.lstFinishedSerials),
            strLastPlayedUtc = legacy.strLastPlayedUtc,
            strLastPlayedBy = legacy.strLastPlayedBy,
            lstHistory = new List<HistoryEntry>(legacy.lstHistory)
        };
        _store.dicUsers[KeyOf(owner.Id)] = st;
        _store.bMigrationDone = true;
        _store.strMigratedLegacyTo = KeyOf(owner.Id);

        var cfg = Config;
        cfg.lstSerialUserIds ??= new List<string>();
        if (!EnabledUserIds().Contains(owner.Id))
        {
            cfg.lstSerialUserIds.Add(KeyOf(owner.Id));
            Plugin.Instance?.SaveConfiguration();
        }

        SaveStateLocked();
        _logger.LogInformation("SerialMatinee: migrated the shared bookmark to user {User} ({Id}): {Serial} / {Chapter}. The old file {Path} is left untouched", owner.Username, KeyOf(owner.Id), st.strNextSerial ?? "(none)", st.strNextChapter ?? "(none)", LegacyStatePath);
    }

    private User? FindLegacyOwner(MatineeState legacy)
    {
        foreach (string? strName in new[] { Config.strLegacyOwnerUserName, legacy.strLastPlayedBy })
        {
            if (!string.IsNullOrWhiteSpace(strName))
            {
                var user = _userManager.GetUserByName(strName);
                if (user is not null)
                {
                    return user;
                }
            }
        }

        var lstUsers = _userManager.GetUsers().ToList();
        return lstUsers.Count == 1 ? lstUsers[0] : null;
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
                _logger.LogError(ex, "SerialMatinee: permission denied reading serials folder {Path}; keeping the previously saved places", strRoot);
                return;
            }
        }

        _lstSerials = lstSerials;
        _bScanned = true;
        _store.lstSkippedOnLastScan = lstSkipped;
        _store.strLastScanUtc = DateTime.UtcNow.ToString("o");

        for (int i32Index = 0; i32Index < lstSerials.Count; i32Index++)
        {
            _logger.LogInformation("SerialMatinee: serial {Index}: {Name} ({Count} chapters)", i32Index + 1, lstSerials[i32Index].strName, lstSerials[i32Index].lstChapters.Count);
        }

        MigrateLegacyLocked();

        var lstNext = new List<string>();
        foreach (Guid guidUser in EnabledUserIds())
        {
            var st = StateFor(guidUser);
            ValidateCursorLocked(st);
            lstNext.Add(NameOfUser(guidUser) + "=" + (st.strNextSerial ?? "(none)") + " / " + (st.strNextChapter ?? "(none)"));

            // Pre-register the next chapter so the first showing is ready (and its runtime gets probed).
            string? strNextPath = CurrentChapterPathLocked(st);
            if (strNextPath is not null)
            {
                EnsureItem(strNextPath);
            }
        }

        SaveStateLocked();

        foreach (string strSlotFile in AllSlotFiles())
        {
            EnsureItem(strSlotFile);
        }

        _logger.LogInformation(
            "SerialMatinee: scan ({Reason}) found {Serials} serial(s), skipped {Skipped} item(s). Next up: {Next}",
            strReason,
            lstSerials.Count,
            lstSkipped.Count,
            lstNext.Count == 0 ? "(no users have serials switched on)" : string.Join("; ", lstNext));
    }

    /// <summary>
    /// A chapter is a video file directly in the serial folder, or a subfolder ("Chapter 1") holding a video.
    /// Returns chapter ids relative to the serial folder (e.g. "Chapter 2 - B.mkv" or "Chapter 1/Captain America_ 1944 Serial - #1.mp4"),
    /// ordered naturally by the chapter file or folder name.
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

    // ---------- cursor (one per user) ----------

    private void ValidateCursorLocked(MatineeState st)
    {
        if (_lstSerials.Count == 0)
        {
            return; // keep whatever was saved; nothing to play right now
        }

        int i32Serial = IndexOfSerial(st.strNextSerial);
        if (i32Serial < 0)
        {
            // Unknown or removed serial: go to the first unfinished serial that sorts after it.
            int i32After = -1;
            if (st.strNextSerial is not null)
            {
                i32After = _lstSerials.FindLastIndex(s => NaturalComparer.Instance.Compare(s.strName, st.strNextSerial) < 0);
                _logger.LogWarning("SerialMatinee: saved serial {Serial} is gone; moving on", st.strNextSerial);
            }

            MoveToNextSerialLocked(st, i32After);
            return;
        }

        var serial = _lstSerials[i32Serial];
        if (st.strNextChapter is null || !serial.lstChapters.Contains(st.strNextChapter))
        {
            string? strFallback = st.strNextChapter is null
                ? serial.lstChapters[0]
                : serial.lstChapters.FirstOrDefault(c => NaturalComparer.Instance.Compare(c, st.strNextChapter) > 0);
            if (strFallback is null)
            {
                _logger.LogWarning("SerialMatinee: saved chapter {Chapter} is gone and nothing follows it; serial {Serial} treated as finished", st.strNextChapter, serial.strName);
                MarkFinishedLocked(st, serial.strName);
                MoveToNextSerialLocked(st, i32Serial);
            }
            else
            {
                if (st.strNextChapter is not null)
                {
                    _logger.LogWarning("SerialMatinee: saved chapter {Chapter} is gone; using {Fallback}", st.strNextChapter, strFallback);
                }

                st.strNextChapter = strFallback;
            }
        }
    }

    private int IndexOfSerial(string? strName) =>
        strName is null ? -1 : _lstSerials.FindIndex(s => string.Equals(s.strName, strName, StringComparison.Ordinal));

    private static void MarkFinishedLocked(MatineeState st, string strName)
    {
        if (!st.lstFinishedSerials.Contains(strName))
        {
            st.lstFinishedSerials.Add(strName);
        }
    }

    /// <summary>Moves to the next serial after index i32From that is not finished, wrapping around. If every serial is finished, starts a fresh round.</summary>
    private void MoveToNextSerialLocked(MatineeState st, int i32From)
    {
        int u32Count = _lstSerials.Count;
        if (u32Count == 0)
        {
            st.strNextSerial = null;
            st.strNextChapter = null;
            return;
        }

        for (int i32Step = 1; i32Step <= u32Count; i32Step++)
        {
            int i32Index = (((i32From + i32Step) % u32Count) + u32Count) % u32Count;
            var serial = _lstSerials[i32Index];
            if (!st.lstFinishedSerials.Contains(serial.strName))
            {
                st.strNextSerial = serial.strName;
                st.strNextChapter = serial.lstChapters[0];
                return;
            }
        }

        _logger.LogInformation("SerialMatinee: every serial has been finished; starting a new round");
        st.lstFinishedSerials.Clear();
        int i32Wrap = (((i32From + 1) % u32Count) + u32Count) % u32Count;
        st.strNextSerial = _lstSerials[i32Wrap].strName;
        st.strNextChapter = _lstSerials[i32Wrap].lstChapters[0];
    }

    private string? CurrentChapterPathLocked(MatineeState st)
    {
        int i32Serial = IndexOfSerial(st.strNextSerial);
        if (i32Serial < 0 || st.strNextChapter is null)
        {
            return null;
        }

        return Path.Combine(_lstSerials[i32Serial].strFolderPath, st.strNextChapter.Replace('/', Path.DirectorySeparatorChar));
    }

    private void AdvanceLocked(MatineeState st, string strBy, string strHow)
    {
        int i32Serial = IndexOfSerial(st.strNextSerial);
        if (i32Serial < 0)
        {
            MoveToNextSerialLocked(st, -1);
            SaveStateLocked();
            return;
        }

        var serial = _lstSerials[i32Serial];
        st.lstHistory.Insert(0, new HistoryEntry { strSerial = serial.strName, strChapter = st.strNextChapter ?? string.Empty, strUtc = DateTime.UtcNow.ToString("o"), strBy = strBy, strHow = strHow });
        if (st.lstHistory.Count > 50)
        {
            st.lstHistory.RemoveRange(50, st.lstHistory.Count - 50);
        }

        st.strLastPlayedUtc = DateTime.UtcNow.ToString("o");
        st.strLastPlayedBy = strBy;

        int i32Chapter = st.strNextChapter is null ? -1 : serial.lstChapters.IndexOf(st.strNextChapter);
        if (i32Chapter >= 0 && i32Chapter + 1 < serial.lstChapters.Count)
        {
            st.strNextChapter = serial.lstChapters[i32Chapter + 1];
        }
        else
        {
            _logger.LogInformation("SerialMatinee: {By} finished serial {Serial}", strBy, serial.strName);
            MarkFinishedLocked(st, serial.strName);
            MoveToNextSerialLocked(st, i32Serial);
        }

        SaveStateLocked();
        _logger.LogInformation("SerialMatinee: advanced {By}'s bookmark ({How}). Next up: {Serial} / {Chapter}", strBy, strHow, st.strNextSerial, st.strNextChapter);
        string? strNext = CurrentChapterPathLocked(st);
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
            if (e.Item is null || e.Users is null)
            {
                return;
            }

            lock (_objLock)
            {
                var hsEnabled = EnabledUserIds();
                foreach (User user in e.Users)
                {
                    // A user who is switched off never moves; a user with no bookmark yet has nothing to move.
                    if (!hsEnabled.Contains(user.Id) || !_store.dicUsers.TryGetValue(KeyOf(user.Id), out var st))
                    {
                        continue;
                    }

                    string? strPath = CurrentChapterPathLocked(st);
                    if (strPath is null || e.Item.Id != ItemIdFor(strPath))
                    {
                        continue;
                    }

                    long? i64Runtime = _libraryManager.GetItemById(e.Item.Id)?.RunTimeTicks ?? e.Item.RunTimeTicks ?? e.MediaInfo?.RunTimeTicks;
                    long i64Position = e.PlaybackPositionTicks ?? 0;
                    bool bPlayed = e.PlayedToCompletion;
                    if (!bPlayed && i64Runtime.HasValue && i64Runtime.Value > 0 && i64Position > 0)
                    {
                        int i32Pct = Math.Clamp(Config.i32PlayedPercent, 1, 100);
                        bPlayed = (i64Position * 100) >= (i64Runtime.Value * i32Pct) || i64Position >= i64Runtime.Value - (TimeSpan.TicksPerSecond * 5);
                    }

                    _logger.LogInformation(
                        "SerialMatinee: {User} stopped chapter {Chapter} at {Pos} of {Runtime} ticks (played-to-completion={Ptc}); counts as played: {Played}",
                        user.Username,
                        st.strNextChapter,
                        i64Position,
                        i64Runtime?.ToString() ?? "unknown",
                        e.PlayedToCompletion,
                        bPlayed);
                    if (bPlayed)
                    {
                        AdvanceLocked(st, user.Username, "played");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: error handling PlaybackStopped");
        }
    }

    /// <summary>
    /// Returns the name of the excluded library the item belongs to, or null when none of its libraries is excluded.
    /// Library IDs are compared without dashes and case-insensitively, so IDs saved in either form match.
    /// </summary>
    private string? ExcludedLibraryName(BaseItem item, PluginConfiguration cfg)
    {
        if (cfg.lstExcludedLibraryIds is null || cfg.lstExcludedLibraryIds.Count == 0)
        {
            return null;
        }

        var hsExcluded = new HashSet<string>(cfg.lstExcludedLibraryIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(NormalizeId), StringComparer.Ordinal);
        if (hsExcluded.Count == 0)
        {
            return null;
        }

        try
        {
            foreach (var folder in _libraryManager.GetCollectionFolders(item) ?? new List<MediaBrowser.Controller.Entities.Folder>())
            {
                if (hsExcluded.Contains(folder.Id.ToString("N")))
                {
                    return folder.Name;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SerialMatinee: could not find the library of {Movie}; treating it as not excluded", item.Name);
        }

        return null;
    }

    private static string NormalizeId(string strId) => strId.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToLowerInvariant();

    // ---------- program ----------

    public IEnumerable<IntroInfo> GetProgram(BaseItem item, User user)
    {
        var cfg = Config;
        if (!cfg.bEnabled || item is not Movie)
        {
            return Enumerable.Empty<IntroInfo>();
        }

        string? strExcludedLibrary = ExcludedLibraryName(item, cfg);
        if (strExcludedLibrary is not null)
        {
            _logger.LogInformation("SerialMatinee: no program for {Movie} ({User}); library {Library} is excluded", item.Name, user.Username, strExcludedLibrary);
            return Enumerable.Empty<IntroInfo>();
        }

        bool bSerials = EnabledUserIds().Contains(user.Id);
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
                    "serial" => bSerials ? CurrentChapterPathLocked(StateFor(user.Id)) : null,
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

        _logger.LogInformation("SerialMatinee: program for {Movie} ({User}, serials {Serials}): {Program}", item.Name, user.Username, bSerials ? "on" : "off", lstNames.Count == 0 ? "(empty)" : string.Join(" | ", lstNames));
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
                _store = JsonSerializer.Deserialize<UserStore>(File.ReadAllText(StatePath)) ?? new UserStore();
                _logger.LogInformation("SerialMatinee: loaded {Count} per-user bookmark(s)", _store.dicUsers.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not read {Path}; keeping it untouched and starting with no bookmarks in memory", StatePath);
            _store = new UserStore { bMigrationDone = true };
        }
    }

    private void SaveStateLocked()
    {
        try
        {
            string strTemp = StatePath + ".tmp";
            File.WriteAllText(strTemp, JsonSerializer.Serialize(_store, _jsonOptions));
            File.Move(strTemp, StatePath, true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: could not write {Path}", StatePath);
        }
    }

    // ---------- admin ----------

    /// <summary>Status for the plugin page. The bookmark shown is for strUserId (a ticked user), or the first ticked user.</summary>
    public object GetStatus(Guid? guidUser = null)
    {
        lock (_objLock)
        {
            var hsEnabled = EnabledUserIds();
            var lstUsers = hsEnabled
                .Select(g => new { guid = g, st = _store.dicUsers.TryGetValue(KeyOf(g), out var s) ? s : null })
                .Select(x => new
                {
                    strUserId = KeyOf(x.guid),
                    strUserName = NameOfUser(x.guid),
                    strNextSerial = x.st?.strNextSerial,
                    strNextChapter = x.st?.strNextChapter
                })
                .OrderBy(u => u.strUserName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string? strSelected = guidUser.HasValue && hsEnabled.Contains(guidUser.Value) ? KeyOf(guidUser.Value) : lstUsers.FirstOrDefault()?.strUserId;
            MatineeState? st2 = strSelected is not null && _store.dicUsers.TryGetValue(strSelected, out var s2) ? s2 : null;
            return new
            {
                strStatePath = StatePath,
                strLastScanUtc = _store.strLastScanUtc,
                lstUsers,
                strSelectedUserId = strSelected,
                strNextSerial = st2?.strNextSerial,
                strNextChapter = st2?.strNextChapter,
                lstSerials = _lstSerials.Select(s => new
                {
                    s.strName,
                    u32Chapters = s.lstChapters.Count,
                    bFinished = st2 is not null && st2.lstFinishedSerials.Contains(s.strName),
                    lstChapters = s.lstChapters
                }).ToList(),
                lstSkipped = _store.lstSkippedOnLastScan,
                lstHistory = st2?.lstHistory.Take(10).ToList() ?? new List<HistoryEntry>()
            };
        }
    }

    private MatineeState? AdminStateLocked(Guid guidUser) =>
        EnabledUserIds().Contains(guidUser) ? StateFor(guidUser) : null;

    public bool Skip(Guid guidUser, string strBy)
    {
        lock (_objLock)
        {
            var st = AdminStateLocked(guidUser);
            if (st is null)
            {
                return false;
            }

            AdvanceLocked(st, strBy, "admin skip");
            return true;
        }
    }

    public bool Previous(Guid guidUser)
    {
        lock (_objLock)
        {
            var st = AdminStateLocked(guidUser);
            if (st is null)
            {
                return false;
            }

            int i32Serial = IndexOfSerial(st.strNextSerial);
            if (i32Serial < 0)
            {
                return true;
            }

            var serial = _lstSerials[i32Serial];
            int i32Chapter = st.strNextChapter is null ? 0 : serial.lstChapters.IndexOf(st.strNextChapter);
            if (i32Chapter > 0)
            {
                st.strNextChapter = serial.lstChapters[i32Chapter - 1];
            }
            else
            {
                int i32Prev = (i32Serial - 1 + _lstSerials.Count) % _lstSerials.Count;
                var prev = _lstSerials[i32Prev];
                st.lstFinishedSerials.Remove(prev.strName);
                st.strNextSerial = prev.strName;
                st.strNextChapter = prev.lstChapters[^1];
            }

            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin stepped {User} back. Next up: {Serial} / {Chapter}", NameOfUser(guidUser), st.strNextSerial, st.strNextChapter);
            return true;
        }
    }

    public bool Jump(Guid guidUser, string strSerial, string? strChapter)
    {
        lock (_objLock)
        {
            var st = AdminStateLocked(guidUser);
            int i32Serial = IndexOfSerial(strSerial);
            if (st is null || i32Serial < 0)
            {
                return false;
            }

            var serial = _lstSerials[i32Serial];
            string strTarget = strChapter is not null && serial.lstChapters.Contains(strChapter) ? strChapter : serial.lstChapters[0];
            st.lstFinishedSerials.Remove(serial.strName);
            st.strNextSerial = serial.strName;
            st.strNextChapter = strTarget;
            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin jumped {User}. Next up: {Serial} / {Chapter}", NameOfUser(guidUser), st.strNextSerial, st.strNextChapter);
            return true;
        }
    }

    public bool Reset(Guid guidUser)
    {
        lock (_objLock)
        {
            var st = AdminStateLocked(guidUser);
            if (st is null)
            {
                return false;
            }

            st.lstFinishedSerials.Clear();
            st.strNextSerial = null;
            st.strNextChapter = null;
            MoveToNextSerialLocked(st, -1);
            SaveStateLocked();
            _logger.LogInformation("SerialMatinee: admin reset {User}. Next up: {Serial} / {Chapter}", NameOfUser(guidUser), st.strNextSerial ?? "(none)", st.strNextChapter ?? "(none)");
            return true;
        }
    }
}
