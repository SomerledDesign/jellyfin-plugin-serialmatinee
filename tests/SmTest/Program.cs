using System.Reflection;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.SerialMatinee;
using Jellyfin.Plugin.SerialMatinee.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

public class Fake<T> : DispatchProxy where T : class
{
    public static T Make() => Create<T, Fake<T>>();
    public static Func<MethodInfo, object?[]?, object?>? Handler;
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        var rt = m!.ReturnType;
        if (m.Name == "GetNewItemId") { using var md5 = System.Security.Cryptography.MD5.Create(); return new Guid(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes((string)a![0]!))); }
        if (typeof(T) == typeof(IUserManager) && Handler is not null) return Handler(m, a);
        if (typeof(T) == typeof(ILibraryManager) && m.Name == "GetCollectionFolders")
        {
            var item = (BaseItem)a![0]!;
            return Program.dicLibraries.TryGetValue(item.Name, out var lib) ? new List<Folder> { lib } : new List<Folder>();
        }
        if (rt == typeof(string)) return "/tmp/smtest/cfg";
        if (rt == typeof(void)) return null;
        return rt.IsValueType ? Activator.CreateInstance(rt) : null;
    }
}

public static class Program
{
    static int i32Fail = 0;
    static List<User> lstUsers = new();
    static MatineeService svc = null!;
    static ILoggerFactory lf = null!;
    const string strRoot = "/tmp/smtest/Serials";
    const string strCfg = "/tmp/smtest/cfg";
    public static Dictionary<string, Folder> dicLibraries = new();

    static User MakeUser(string strName)
    {
        var user = new User(strName, "Default", "Default");
        typeof(User).GetProperty("Id")!.SetValue(user, Guid.NewGuid());
        lstUsers.Add(user);
        return user;
    }

    static MatineeService NewService()
    {
        Fake<IUserManager>.Handler = (m, a) => m.Name switch
        {
            "GetUsers" => lstUsers.ToList(),
            "GetUserById" => lstUsers.FirstOrDefault(u => u.Id == (Guid)a![0]!),
            "GetUserByName" => lstUsers.FirstOrDefault(u => string.Equals(u.Username, (string)a![0]!, StringComparison.OrdinalIgnoreCase)),
            _ => m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null
        };
        return new MatineeService(Fake<ILibraryManager>.Make(), Fake<ISessionManager>.Make(), Fake<IProviderManager>.Make(), Fake<IUserManager>.Make(), Fake<IFileSystem>.Make(), lf.CreateLogger<MatineeService>());
    }

    static void SetConfig(IEnumerable<User> enabled, string strOwner = "", string strPre = "", IEnumerable<string>? excludedLibraries = null)
    {
        Plugin.Instance!.UpdateConfiguration(new PluginConfiguration
        {
            strSerialsPath = strRoot,
            strPreRollPath = strPre,
            strLegacyOwnerUserName = strOwner,
            lstSerialUserIds = enabled.Select(u => u.Id.ToString("N")).ToList(),
            lstExcludedLibraryIds = (excludedLibraries ?? Array.Empty<string>()).ToList()
        });
    }

    static Folder MakeLibrary(string strName)
    {
        var lib = new CollectionFolder { Name = strName, Id = Guid.NewGuid() };
        return lib;
    }

    static List<string> ProgramForItem(User user, string strName)
    {
        var movie = new Movie { Name = strName };
        return svc.GetProgram(movie, user).Select(i => Path.GetFileName(i.Path)).ToList();
    }

    static dynamic Status(User? u = null) => svc.GetStatus(u?.Id);
    static string Cur(User u)
    {
        var st = svc.GetStatus(u.Id);
        var p = st.GetType();
        var users = ((System.Collections.IEnumerable)p.GetProperty("lstUsers")!.GetValue(st)!).Cast<object>();
        foreach (var x in users)
        {
            var t = x.GetType();
            if ((string)t.GetProperty("strUserId")!.GetValue(x)! == u.Id.ToString("N")) return t.GetProperty("strNextSerial")!.GetValue(x) + " / " + t.GetProperty("strNextChapter")!.GetValue(x);
        }
        return "(not enabled)";
    }

    static void Expect(string strLabel, string strActual, string strExpected)
    {
        bool bOk = strActual == strExpected;
        if (!bOk) i32Fail++;
        Console.WriteLine((bOk ? "PASS " : "FAIL ") + strLabel + ": " + strActual + (bOk ? "" : "  (expected " + strExpected + ")"));
    }

    static void ExpectTrue(string strLabel, bool bOk)
    {
        if (!bOk) i32Fail++;
        Console.WriteLine((bOk ? "PASS " : "FAIL ") + strLabel);
    }

    static void Mk(string p) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }

    static Guid ItemId(string strPath)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        return new Guid(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes("serialmatinee:" + strPath)));
    }

    /// <summary>Simulates user playing the given file and stopping at pct percent of a 1000-tick runtime.</summary>
    static void Play(User user, string strPath, int i32Pct)
    {
        var video = new Video { Id = ItemId(strPath), Path = strPath, RunTimeTicks = 6_000_000_000L };
        var e = new PlaybackStopEventArgs { Item = video, Users = new List<User> { user }, PlaybackPositionTicks = i32Pct * 60_000_000L, PlayedToCompletion = false };
        typeof(MatineeService).GetMethod("OnPlaybackStopped", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(svc, new object?[] { null, e });
    }

    static string Ch(string strSerial, string strChapter) => Path.Combine(strRoot, strSerial, strChapter);

    static List<string> ProgramFor(User user)
    {
        var movie = new Movie { Name = "Feature" };
        return svc.GetProgram(movie, user).Select(i => Path.GetFileName(i.Path)).ToList();
    }

    static void Setup()
    {
        if (Directory.Exists("/tmp/smtest")) Directory.Delete("/tmp/smtest", true);
        Directory.CreateDirectory(strCfg);
        lstUsers.Clear();
        for (int i = 1; i <= 3; i++) Mk($"{strRoot}/01 Flash Gordon/Chapter {i} - x.mkv");
        for (int i = 1; i <= 2; i++) Mk($"{strRoot}/02 Buck Rogers/Chapter {i}/Buck - #{i}.mp4");
        Mk("/tmp/smtest/preroll.mp4");
    }

    public static void Main()
    {
        lf = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
        Setup();
        var plugin = new Plugin(Fake<IApplicationPaths>.Make(), Fake<IXmlSerializer>.Make());

        // ---- 1. two users, independent bookmarks ----
        var A = MakeUser("alice"); var B = MakeUser("bob"); var C = MakeUser("carol");
        SetConfig(new[] { A, B }, strPre: "/tmp/smtest/preroll.mp4");
        svc = NewService(); svc.Rescan("test");
        Expect("A starts at the beginning", Cur(A), "01 Flash Gordon / Chapter 1 - x.mkv");
        Expect("B starts at the beginning", Cur(B), "01 Flash Gordon / Chapter 1 - x.mkv");
        Play(A, Ch("01 Flash Gordon", "Chapter 1 - x.mkv"), 95);
        Expect("A advanced", Cur(A), "01 Flash Gordon / Chapter 2 - x.mkv");
        Expect("B did NOT move when A played", Cur(B), "01 Flash Gordon / Chapter 1 - x.mkv");
        Play(B, Ch("01 Flash Gordon", "Chapter 1 - x.mkv"), 50);
        Expect("B stopping at 50% does not advance", Cur(B), "01 Flash Gordon / Chapter 1 - x.mkv");
        Play(A, Ch("01 Flash Gordon", "Chapter 1 - x.mkv"), 95);
        Expect("A playing a chapter that is not its next one does nothing", Cur(A), "01 Flash Gordon / Chapter 2 - x.mkv");

        // A finishes the serial and moves to the next, B stays
        Play(A, Ch("01 Flash Gordon", "Chapter 2 - x.mkv"), 99);
        Play(A, Ch("01 Flash Gordon", "Chapter 3 - x.mkv"), 99);
        Expect("A rolled to next serial", Cur(A), "02 Buck Rogers / Chapter 1/Buck - #1.mp4");
        Expect("B still on serial 1", Cur(B), "01 Flash Gordon / Chapter 1 - x.mkv");

        // ---- 2. disabled user ----
        var progC = ProgramFor(C);
        ExpectTrue("disabled user C gets no serial chapter but still gets the pre-roll", progC.SequenceEqual(new[] { "preroll.mp4" }));
        var progA = ProgramFor(A);
        ExpectTrue("enabled user A gets serial chapter then pre-roll", progA.SequenceEqual(new[] { "Buck - #1.mp4", "preroll.mp4" }));
        Play(C, Ch("01 Flash Gordon", "Chapter 1 - x.mkv"), 99);
        Expect("disabled user's play moves nothing", Cur(C), "(not enabled)");
        string strUsersJson = File.ReadAllText($"{strCfg}/SerialMatinee.users.json");
        ExpectTrue("disabled user has no bookmark on disk", !strUsersJson.Contains(C.Id.ToString("N")));

        // ---- 3. tick C later: starts at the beginning; untick A then re-tick keeps A's place ----
        SetConfig(new[] { A, B, C }, strPre: "/tmp/smtest/preroll.mp4"); svc.Rescan("tick C");
        Expect("newly ticked user starts at the beginning", Cur(C), "01 Flash Gordon / Chapter 1 - x.mkv");
        SetConfig(new[] { B, C }, strPre: "/tmp/smtest/preroll.mp4"); svc.Rescan("untick A");
        Play(A, Ch("02 Buck Rogers", "Chapter 1/Buck - #1.mp4"), 99);
        SetConfig(new[] { A, B, C }, strPre: "/tmp/smtest/preroll.mp4"); svc.Rescan("re-tick A");
        Expect("unticked user's bookmark did not move and is kept", Cur(A), "02 Buck Rogers / Chapter 1/Buck - #1.mp4");

        // ---- 4. restart persistence ----
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("restart");
        Expect("restart keeps A", Cur(A), "02 Buck Rogers / Chapter 1/Buck - #1.mp4");
        Expect("restart keeps B", Cur(B), "01 Flash Gordon / Chapter 1 - x.mkv");

        // ---- 5. migration of the old shared bookmark ----
        Setup();
        var K = MakeUser("kevin"); var T = MakeUser("todd");
        string strLegacy = @"{ ""i32Version"": 1, ""strNextSerial"": ""01 Flash Gordon"", ""strNextChapter"": ""Chapter 3 - x.mkv"", ""lstFinishedSerials"": [], ""strLastPlayedUtc"": ""2026-12-12T20:00:00Z"", ""strLastPlayedBy"": ""kevin"", ""lstSkippedOnLastScan"": [], ""lstHistory"": [] }";
        File.WriteAllText($"{strCfg}/SerialMatinee.state.json", strLegacy);
        string strLegacyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes($"{strCfg}/SerialMatinee.state.json")));
        SetConfig(Array.Empty<User>(), strOwner: "kevin");
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("migrate");
        Expect("migration keeps Kevin's position", Cur(K), "01 Flash Gordon / Chapter 3 - x.mkv");
        Expect("other user is not enabled after migration", Cur(T), "(not enabled)");
        ExpectTrue("Kevin is ticked after migration", Plugin.Instance!.Configuration.lstSerialUserIds.SequenceEqual(new[] { K.Id.ToString("N") }));
        ExpectTrue("old shared file left untouched", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes($"{strCfg}/SerialMatinee.state.json"))) == strLegacyHash);
        ExpectTrue("Todd gets no serial", !ProgramFor(T).Any(f => f.StartsWith("Chapter")));
        ExpectTrue("Kevin gets his chapter", ProgramFor(K).SequenceEqual(new[] { "Chapter 3 - x.mkv" }));
        svc.Rescan("again");
        Expect("rescan does not re-migrate or reset", Cur(K), "01 Flash Gordon / Chapter 3 - x.mkv");
        Play(T, Ch("01 Flash Gordon", "Chapter 3 - x.mkv"), 99);
        Expect("Todd's play does not move Kevin", Cur(K), "01 Flash Gordon / Chapter 3 - x.mkv");
        Play(K, Ch("01 Flash Gordon", "Chapter 3 - x.mkv"), 99);
        Expect("Kevin's play moves Kevin (serial rolls on)", Cur(K), "02 Buck Rogers / Chapter 1/Buck - #1.mp4");

        // ---- 6. migration fallbacks ----
        Setup(); var K2 = MakeUser("kevin"); MakeUser("todd");
        File.WriteAllText($"{strCfg}/SerialMatinee.state.json", strLegacy);
        SetConfig(Array.Empty<User>());
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("migrate by last player");
        Expect("owner found from the last player's name", Cur(K2), "01 Flash Gordon / Chapter 3 - x.mkv");

        Setup(); var Solo = MakeUser("onlyone");
        File.WriteAllText($"{strCfg}/SerialMatinee.state.json", strLegacy.Replace("\"strLastPlayedBy\": \"kevin\"", "\"strLastPlayedBy\": null"));
        SetConfig(Array.Empty<User>());
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("migrate sole user");
        Expect("owner found when only one user exists", Cur(Solo), "01 Flash Gordon / Chapter 3 - x.mkv");

        Setup(); MakeUser("a"); MakeUser("b");
        File.WriteAllText($"{strCfg}/SerialMatinee.state.json", strLegacy.Replace("\"strLastPlayedBy\": \"kevin\"", "\"strLastPlayedBy\": null"));
        SetConfig(Array.Empty<User>());
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("ambiguous");
        ExpectTrue("ambiguous owner: nobody is ticked and nothing is guessed", Plugin.Instance!.Configuration.lstSerialUserIds.Count == 0);
        ExpectTrue("ambiguous owner: no users file entries", !File.ReadAllText($"{strCfg}/SerialMatinee.users.json").Contains("\"strNextSerial\""));

        // ---- 7. no legacy file: fresh install, nobody ticked ----
        Setup(); var F = MakeUser("fresh");
        SetConfig(Array.Empty<User>());
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("fresh");
        ExpectTrue("fresh install: nobody is ticked", Plugin.Instance!.Configuration.lstSerialUserIds.Count == 0);
        Expect("fresh install: user not enabled", Cur(F), "(not enabled)");

        // ---- 8. excluded libraries (0.1.4.0) ----
        Setup();
        var E = MakeUser("erin");
        var libMovies = MakeLibrary("Movies"); var libEdu = MakeLibrary("Edumication");
        dicLibraries["Feature"] = libMovies; dicLibraries["Lesson"] = libEdu;
        SetConfig(new[] { E }, strPre: "/tmp/smtest/preroll.mp4");
        svc = NewService(); svc.Rescan("libraries");
        ExpectTrue("default config has an empty excluded-library list", Plugin.Instance!.Configuration.lstExcludedLibraryIds.Count == 0);
        var progMoviesDefault = ProgramForItem(E, "Feature");
        var progEduDefault = ProgramForItem(E, "Lesson");
        ExpectTrue("empty exclusion list: Movies item gets serial chapter then pre-roll", progMoviesDefault.SequenceEqual(new[] { "Chapter 1 - x.mkv", "preroll.mp4" }));
        ExpectTrue("empty exclusion list: Edumication item gets the same program as before", progEduDefault.SequenceEqual(progMoviesDefault));

        SetConfig(new[] { E }, strPre: "/tmp/smtest/preroll.mp4", excludedLibraries: new[] { libEdu.Id.ToString("N") });
        ExpectTrue("excluded library: Edumication item gets no program", ProgramForItem(E, "Lesson").Count == 0);
        ExpectTrue("non-excluded library: Movies item still gets serial chapter then pre-roll", ProgramForItem(E, "Feature").SequenceEqual(progMoviesDefault));
        Expect("excluded library does not move the bookmark", Cur(E), "01 Flash Gordon / Chapter 1 - x.mkv");
        ExpectTrue("item with no library found is not excluded", ProgramForItem(E, "Orphan").SequenceEqual(progMoviesDefault));

        SetConfig(new[] { E }, strPre: "/tmp/smtest/preroll.mp4", excludedLibraries: new[] { libEdu.Id.ToString("D").ToUpperInvariant() });
        ExpectTrue("excluded library ID saved with dashes and upper case still matches", ProgramForItem(E, "Lesson").Count == 0);

        SetConfig(new[] { E }, strPre: "/tmp/smtest/preroll.mp4", excludedLibraries: new[] { libMovies.Id.ToString("N"), libEdu.Id.ToString("N") });
        ExpectTrue("two excluded libraries: Movies item gets no program", ProgramForItem(E, "Feature").Count == 0);
        ExpectTrue("two excluded libraries: Edumication item gets no program", ProgramForItem(E, "Lesson").Count == 0);

        SetConfig(new[] { E }, strPre: "/tmp/smtest/preroll.mp4");
        ExpectTrue("clearing the exclusion list restores the program for Edumication", ProgramForItem(E, "Lesson").SequenceEqual(progEduDefault));

        Console.WriteLine(i32Fail == 0 ? "ALL PASS" : i32Fail + " FAILED");
        if (i32Fail != 0) Environment.Exit(1);
    }
}
