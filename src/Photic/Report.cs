using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace Photic
{
    /// "Create Report": the logs, the settings and the newest crash report in one zip, to be sent by the player. Nothing leaves the PC by itself. Names of the player and of the PC are taken out of every text.
    /// crash.dmp stays out: it holds parts of the game's memory, and nobody could check what is in there.
    public static class Report
    {
        /// Where the game keeps its logs. The report goes there too.
        public static string Folder => Path.GetDirectoryName(Settings.Folder);
        private static string PlayerLog => Application.consoleLogPath;
        private static string PlayerLogBefore => Path.Combine(Path.GetDirectoryName(PlayerLog), "Player-prev.log");
        public static string ModLog => Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");
        private static string CrashLog => Path.Combine(Settings.Folder, "last-crash.log");
        /// Where the game puts its crash reports.
        internal static string Crashes => Path.Combine(Path.GetTempPath(), "Unknown Worlds", "Subnautica", "Crashes");

        /// For the screen: without the player's name, and it still works in the Explorer.
        internal static string Short(string path) { string own = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return own != "" && path.StartsWith(own, StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%" + path.Substring(own.Length) : path; }

        // ---- The zip, made on another thread: the logs can be long ----
        /// The last report, or what went wrong with it.
        public static string Made { get; private set; } public static string Failed { get; private set; }
        internal static bool Busy { get; private set; }
        /// The test puts its own in place of the Explorer.
        public static Action<string> Show = zip => Process.Start("explorer.exe", "/select,\"" + zip + "\"");
        internal static void Create()
        {
            if (Busy) return; Busy = true; Made = Failed = null; Running.Flush(); string zip = Path.Combine(Folder, $"Photic-Report-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip"), used = Path.Combine(Settings.Folder, "last-used.txt");
            // Asked for here, because Unity answers only on the main thread.
            var files = new List<(string From, string Name)> { (ModLog, "LogOutput.log"), (PlayerLog, "Player.log"), (PlayerLogBefore, "Player-prev.log"), (CrashLog, "last-crash.log"), (used, "last-used.txt") }; var names = new Names();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Pack(zip, files, names); Made = zip; Show(zip); }
                catch (Exception e) { if (Made == null) { Failed = e.Message; try { File.Delete(zip); } catch (Exception) { } } Plugin.Log.LogWarning("report: " + e.Message); }
                Busy = false;
            });
        }
        private static void Pack(string zip, List<(string From, string Name)> files, Names names)
        {
            var crash = Directory.Exists(Crashes) ? new DirectoryInfo(Crashes).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault() : null; bool dump = false;
            if (crash != null) foreach (var f in crash.GetFiles()) { string kind = f.Extension.ToLowerInvariant(); if (kind == ".log" || kind == ".txt") files.Add((f.FullName, crash.Name + "/" + f.Name)); else dump |= kind == ".dmp"; }
            var about = new StringBuilder($"A report of Photic, the graphics mod for Subnautica, made on {DateTime.Now:yyyy-MM-dd HH:mm}.\r\nPlease look through it before you send it. Photic sends nothing by itself.\r\nThe names of the Windows user and of the PC were replaced by and (PC).\r\n\r\n");
            using (var to = new ZipArchive(new FileStream(zip, FileMode.Create), ZipArchiveMode.Create))
            {
                void Put(string name, string text) { using (var w = new StreamWriter(to.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) w.Write(text); }
                foreach (var (from, name) in files)
                {
                    if (!File.Exists(from)) { about.Append($"{name}: not there\r\n"); continue; }
                    try { Put(name, names.TakeOut(Read(from))); about.Append($"{name}: written {File.GetLastWriteTime(from):yyyy-MM-dd HH:mm}\r\n"); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { about.Append($"{name}: could not be read\r\n"); }
                }
                if (crash == null) about.Append("The game has no crash report.\r\n");
                if (dump) about.Append($"\r\nLeft out: crash.dmp of {crash.Name}. It holds parts of the game's memory. It lies in the folder below, in case somebody asks for it.\r\n{names.TakeOut(crash.FullName)}\r\n");
                Put("about this report.txt", about.ToString());
            }
        }
        // Of a very long log the beginning and the end: the PC and the files stand at the top, the fault at the bottom.
        private const int Top = 2 << 20, Bottom = 6 << 20;
        private static string Read(string file)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) // the game is still writing
            {
                string Part(int n) { var b = new byte[n]; int at = 0, got; while (at < n && (got = f.Read(b, at, n - at)) > 0) at += got; return Encoding.UTF8.GetString(b, 0, at); }
                if (f.Length <= Top + Bottom) return Part((int)f.Length); string first = Part(Top); f.Seek(-Bottom, SeekOrigin.End); return first + "\r\n\r\n[... a part is left out here, the log is very long ...]\r\n\r\n" + Part(Bottom);
            }
        }
        /// The game keeps only the log of the start before this one. After a crash that one is put aside, or it would be gone after two more starts.
        internal static void KeepCrashLog()
        {
            string from = PlayerLogBefore, to = CrashLog;
            ThreadPool.QueueUserWorkItem(_ => { try { if (File.Exists(from)) File.WriteAllText(to, Read(from)); } catch (Exception e) { Plugin.Log.LogWarning(e.Message); } });
        }

        // ---- Names ----
        public class Names
        {
            private readonly List<(Regex What, string With)> _all = new List<(Regex, string)>();
            public Names() : this(new[] { Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) }, Environment.MachineName) { }
            public Names(string[] users, string pc)
            {
                void Add(string what, string with) => _all.Add((new Regex(what, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), with));
                Add(@"([a-z]:[\\/]+Users[\\/]+)(?!Public[\\/])[^\\/\r\n""<>|:*?]+(?=[\\/])", "$1(user)"); // every folder of a user, also short ones such as JOHNSM~1
                Add(@"(deviceName|deviceUniqueIdentifier) = [^\r\n]*", "$1 = (left out)");              // the game writes these into Player.log
                // A very short name is part of too many other words.
                void Name(string name, string with) { if (!string.IsNullOrEmpty(name)) Add(name.Length < 4 ? $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])" : Regex.Escape(name), with); }
                foreach (string u in users.Distinct()) Name(u, "(user)"); Name(pc, "(PC)");
            }
            public string TakeOut(string text) { foreach (var (what, with) in _all) text = what.Replace(text, with); return text; }
        }
    }
}
