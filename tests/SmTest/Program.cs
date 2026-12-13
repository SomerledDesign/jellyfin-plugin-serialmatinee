using System.Reflection;
using Jellyfin.Plugin.SerialMatinee;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

public class Fake<T> : DispatchProxy where T : class
{
    public static T Make() => Create<T, Fake<T>>();
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        var rt = m!.ReturnType;
        if (m.Name == "GetNewItemId") { using var md5 = System.Security.Cryptography.MD5.Create(); return new Guid(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes((string)a![0]!))); }
        if (rt == typeof(string)) return "/tmp/smtest/cfg";
        if (rt == typeof(void)) return null;
        return rt.IsValueType ? Activator.CreateInstance(rt) : null;
    }
}

public static class Program
{
    static int i32Fail = 0;
    static MatineeService svc = null!;
    static ILoggerFactory lf = null!;
    static MatineeService NewService() => new MatineeService(Fake<ILibraryManager>.Make(), Fake<ISessionManager>.Make(), Fake<IProviderManager>.Make(), Fake<IFileSystem>.Make(), lf.CreateLogger<MatineeService>());
    static object Prop(string s) { var st = svc.GetStatus(); return st.GetType().GetProperty(s)!.GetValue(st)!; }
    static string Cur() => Prop("strNextSerial") + " / " + Prop("strNextChapter");
    static void Expect(string strLabel, string strExpected) { string s = Cur(); bool bOk = s == strExpected; if (!bOk) i32Fail++; Console.WriteLine((bOk ? "PASS " : "FAIL ") + strLabel + ": " + s + (bOk ? "" : "  (expected " + strExpected + ")")); }
    static void Advance() { typeof(MatineeService).GetMethod("AdvanceLocked", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(svc, new object[] { "test", "played" }); }
    static void Mk(string p) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }
    public static void Main()
    {
        if (Directory.Exists("/tmp/smtest")) Directory.Delete("/tmp/smtest", true);
        Directory.CreateDirectory("/tmp/smtest/cfg");
        var root = "/tmp/smtest/Serials";
        // Typical layout: serial folder with Chapter N subfolders, one video each
        for (int i = 1; i <= 15; i++) Mk($"{root}/Captain America 1944/Chapter {i}/Captain America_ 1944 Serial - #{i}.mp4");
        Mk($"{root}/Captain America 1944/.DS_Store");
        Mk($"{root}/Captain America 1944/Chapter 3/.DS_Store");
        Mk($"{root}/Captain America 1944/Chapter 12/extra notes.txt");
        // mixed layout: flat files + a chapter folder + a chapter folder with two videos
        Mk($"{root}/Mixed Serial/Chapter 1 - A.mkv");
        Mk($"{root}/Mixed Serial/Chapter 2/Mixed - #2.mp4");
        Mk($"{root}/Mixed Serial/Chapter 10 - J.mkv");
        Mk($"{root}/Mixed Serial/Chapter 11/Mixed - #11 a.mp4");
        Mk($"{root}/Mixed Serial/Chapter 11/Mixed - #11 b.mp4");
        Mk($"{root}/Mixed Serial/Chapter 12/.keep");
        // v0.1 flat layout
        Mk($"{root}/Z Flat Serial/Chapter 2 - B.mkv");
        Mk($"{root}/Z Flat Serial/Chapter 1 - A.mkv");
        Mk($"{root}/Z Flat Serial/Chapter 10 - J.mkv");
        Mk($"{root}/Loose full serial.mp4");
        var plugin = new Plugin(Fake<IApplicationPaths>.Make(), Fake<IXmlSerializer>.Make());
        plugin.UpdateConfiguration(new Jellyfin.Plugin.SerialMatinee.Configuration.PluginConfiguration { strSerialsPath = root, strPreRollPath = "" });
        lf = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
        svc = NewService();
        svc.Rescan("test");
        var lst = (System.Collections.IEnumerable)Prop("lstSerials");
        foreach (var s in lst)
        {
            var t = s.GetType();
            Console.WriteLine("SERIAL " + t.GetProperty("strName")!.GetValue(s));
            foreach (var c in (System.Collections.IEnumerable)t.GetProperty("lstChapters")!.GetValue(s)!) Console.WriteLine("   " + c);
        }
        Console.WriteLine("SKIPPED " + string.Join(" | ", ((System.Collections.IEnumerable)Prop("lstSkipped")).Cast<object>()));
        Expect("start", "Captain America 1944 / Chapter 1/Captain America_ 1944 Serial - #1.mp4");
        for (int i = 2; i <= 15; i++) { Advance(); Expect("advance to " + i, $"Captain America 1944 / Chapter {i}/Captain America_ 1944 Serial - #{i}.mp4"); }
        Advance(); Expect("after Ch15 -> Mixed", "Mixed Serial / Chapter 1 - A.mkv");
        Advance(); Expect("mixed", "Mixed Serial / Chapter 2/Mixed - #2.mp4");
        Advance(); Expect("mixed", "Mixed Serial / Chapter 10 - J.mkv");
        Advance(); Expect("mixed (first of two)", "Mixed Serial / Chapter 11/Mixed - #11 a.mp4");
        Advance(); Expect("after Mixed -> flat", "Z Flat Serial / Chapter 1 - A.mkv");
        Advance(); Expect("flat", "Z Flat Serial / Chapter 2 - B.mkv");
        // restart persistence
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("restart");
        Expect("after restart", "Z Flat Serial / Chapter 2 - B.mkv");
        // v0.1 state compatibility: a v0.1 state pointing at a flat file
        File.WriteAllText("/tmp/smtest/cfg/SerialMatinee.state.json", @"{ ""i32Version"": 1, ""strNextSerial"": ""Z Flat Serial"", ""strNextChapter"": ""Chapter 10 - J.mkv"", ""lstFinishedSerials"": [], ""lstSkippedOnLastScan"": [], ""lstHistory"": [] }");
        svc = NewService(); svc.StartAsync(CancellationToken.None).Wait(); svc.Rescan("v0.1 state");
        Expect("v0.1 state loaded", "Z Flat Serial / Chapter 10 - J.mkv");
        // deleted chapter folder: cursor moves to the next chapter in the serial
        svc.Jump("Captain America 1944", "Chapter 9/Captain America_ 1944 Serial - #9.mp4");
        Directory.Delete($"{root}/Captain America 1944/Chapter 9", true);
        svc.Rescan("deleted chapter 9");
        Expect("deleted chapter folder", "Captain America 1944 / Chapter 10/Captain America_ 1944 Serial - #10.mp4");
        Console.WriteLine(i32Fail == 0 ? "ALL PASS" : i32Fail + " FAILED");
    }
}
