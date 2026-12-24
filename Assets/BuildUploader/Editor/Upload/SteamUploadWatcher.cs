using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BuildUploader
{
    /// <summary>
    /// Follows an upload once its SteamCMD window is open. The upload's batch file writes SteamCMD's exit code
    /// to a file when it ends. That is not yet the end of the upload: after updating itself, SteamCMD starts again
    /// as a new process and the first one exits, so the upload can go on in the same window. The watcher waits
    /// until SteamCMD's log names every app's new build, or until no SteamCMD is left running, then reads what it
    /// logged during the upload, says in a popup whether the build went up, keeps the upload's logs with the
    /// build and deletes the staging folder. What is being watched lives in the session, so a script reload while
    /// uploading does not lose it.
    /// </summary>
    [InitializeOnLoad]
    public static class SteamUploadWatcher
    {
        private const string SessionKey = "SteamBuildUploader.Upload";
        private const string ResultKey = "SteamBuildUploader.UploadResult";
        private const double PollSeconds = 1d;
        /// <summary>SteamCMD updates itself and restarts on launch; it is only taken as closed once it has had time to.</summary>
        private const double StartupGraceSeconds = 30d;
        /// <summary>How long SteamCMD's window may take to run its script before a second window is opened on it.</summary>
        internal const double ReopenSeconds = 15d;
        /// <summary>How long after the second window the script may still begin; after that SteamCMD is taken as never started.</summary>
        internal const double NeverStartedSeconds = 45d;
        /// <summary>How long no SteamCMD may be seen before the upload counts as over: a restart leaves a short gap.</summary>
        private const double GoneSeconds = 5d;
        /// <summary>How long SteamCMD's log may stand still, with a SteamCMD still running, before the watcher stops waiting.</summary>
        private const double StalledSeconds = 600d;
        private const int ShownErrors = 6;
        /// <summary>How long to keep trying to delete a staging folder something still holds open.</summary>
        private const double DeleteRetrySeconds = 60d;

        private static readonly Regex Success = new(@"Successfully finished AppID\s+(?<app>\d+)\s+build\s*\(BuildID\s+(?<build>\d+)\)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Timestamp = new(@"^\[[^\]]*\]:?\s*", RegexOptions.CultureInvariant);

        /// <summary>How long pgrep's answer about a running SteamCMD is kept on macOS.</summary>
        private const double MacCheckSeconds = 3d;

        private static double nextPoll;
        private static readonly List<(string Folder, double GiveUpAt)> pendingDeletes = new();
        private static (string Path, double At, bool Running) macRunning;

        [Serializable]
        private sealed class Upload
        {
            public string FolderName;
            public List<string> BuildPaths = new();
            public string StagingFolder;
            public List<uint> AppIds = new();
            public string DoneFile;
            public string LogFile;
            public long LogOffset;

            /// <summary>On macOS, the log in SteamCMD's other folder, read as well.</summary>
            public string OtherLogFile;
            public long OtherLogOffset;

            /// <summary>The branch each app's build is set live on, in the order of <see cref="AppIds"/>; empty for none.</summary>
            public List<string> SetLive = new();

            /// <summary>The apps whose upload lacks a depot: Steam merges such a build with the build of the branch it is set live on.</summary>
            public List<uint> Lacking = new();
            public string SteamCmdPath;
            public double StartedAt;
            public bool Preview;

            /// <summary>The batch file ended and wrote <see cref="ExitCode"/>; SteamCMD itself may still be uploading.</summary>
            public bool Ended;

            public int ExitCode;

            /// <summary>The log's length at the last poll, and when it last changed.</summary>
            public long SeenLength = -1;

            public double ChangedAt;

            /// <summary>Since when no SteamCMD has been seen running; 0 while one is.</summary>
            public double QuietSince;

            /// <summary>The script SteamCMD's window runs, and the mark it takes when it begins (<see cref="StartedMarkOf"/>). Empty for an upload an older version started.</summary>
            public string Script = string.Empty;
            public string StartedMark = string.Empty;

            /// <summary>When the script was seen to have begun; 0 until then.</summary>
            public double ScriptStartedAt;

            /// <summary>When a second window was opened because the script had not begun; 0 when none was.</summary>
            public double ReopenedAt;

            /// <summary>What Windows said when a window could not be started; empty when it said nothing.</summary>
            public string LaunchNote = string.Empty;
        }

        static SteamUploadWatcher()
        {
            EditorApplication.update += Poll;
        }

        /// <summary>Says how an upload ended: the message and whether the build went up.</summary>
        public static event Action<string, bool> Finished;

        public static bool IsWatching => SessionState.GetString(SessionKey, string.Empty).Length > 0;

        /// <summary>How the last upload in this editor session ended, or how far the current one is; null before any.</summary>
        public static UploadResult LastResult
        {
            get
            {
                string json = SessionState.GetString(ResultKey, string.Empty);
                return json.Length == 0 ? null : JsonUtility.FromJson<UploadResult>(json);
            }
        }

        /// <summary>Starts following an upload whose batch file writes <paramref name="doneFile"/> when SteamCMD exits.</summary>
        /// <param name="title">What the upload is called in messages, such as the first build's folder name.</param>
        /// <param name="buildPaths">The builds that go up; each keeps the upload's logs.</param>
        /// <param name="appIds">The app builds SteamCMD runs, one per app.</param>
        /// <param name="script">The script SteamCMD's window runs; it takes its start mark when it begins.</param>
        /// <param name="launchNote">What <see cref="SteamCmd.OpenInWindow"/> returned.</param>
        internal static void Watch(string title, List<string> buildPaths, List<uint> appIds, SteamCmd.Location steamCmd, string stagingFolder, string doneFile, long logOffset, bool preview, long otherLogOffset = 0,
            List<string> setLive = null, List<uint> lacking = null, string script = null, string launchNote = null)
        {
            var upload = new Upload
            {
                FolderName = title,
                BuildPaths = buildPaths,
                StagingFolder = stagingFolder,
                AppIds = appIds,
                DoneFile = doneFile,
                LogFile = steamCmd.LogPath,
                LogOffset = logOffset,
                OtherLogFile = steamCmd.OtherLogPath,
                OtherLogOffset = otherLogOffset,
                SetLive = setLive ?? new List<string>(),
                Lacking = lacking ?? new List<uint>(),
                SteamCmdPath = steamCmd.SteamCmdPath,
                StartedAt = EditorApplication.timeSinceStartup,
                Preview = preview,
                Script = script ?? string.Empty,
                StartedMark = string.IsNullOrEmpty(script) ? string.Empty : StartedMarkOf(script),
                LaunchNote = launchNote ?? string.Empty
            };
            // A delete still owed to an earlier upload is for the same path: it would take this upload's files.
            pendingDeletes.RemoveAll(pending => SamePath(pending.Folder, stagingFolder));
            SessionState.SetString(SessionKey, JsonUtility.ToJson(upload));
            Record(new UploadResult
            {
                State = UploadState.Uploading,
                Build = buildPaths.Count > 0 ? buildPaths[0] : string.Empty,
                Builds = new List<string>(buildPaths),
                AppId = appIds.Count > 0 ? appIds[0] : 0,
                AppIds = new List<uint>(appIds),
                Preview = preview,
                Message = "SteamCMD is uploading in its own window."
            });
        }

        /// <summary>Stops following the current upload without a popup, when a new upload replaces it.</summary>
        internal static void Forget() => SessionState.EraseString(SessionKey);

        /// <summary>
        /// Whether a SteamCMD from this folder is running. On Windows the processes are listed by name and path. On
        /// macOS the editor cannot read another process's path, so pgrep matches the command lines of steamcmd.sh and
        /// the steamcmd it starts, both run by their full paths. When pgrep cannot answer, SteamCMD is taken as
        /// running, so an upload is never called over while it may still be going.
        /// </summary>
        internal static bool IsSteamCmdRunning(string steamCmdPath)
        {
            if (!SteamCmd.IsMac)
            {
                List<Process> running = RunningSteamCmd(steamCmdPath);
                running.ForEach(process => process.Dispose());
                return running.Count > 0;
            }

            // The watcher asks every second; pgrep is a process of its own, so its answer is kept for a moment.
            double now = EditorApplication.timeSinceStartup;
            if (macRunning.Path == steamCmdPath && now - macRunning.At < MacCheckSeconds)
            {
                return macRunning.Running;
            }

            bool found = MacSteamCmdIds(steamCmdPath) is not { Count: 0 };
            macRunning = (steamCmdPath, now, found);
            return found;
        }

        /// <summary>
        /// The ids of the SteamCMD processes running from this folder on macOS, or null when pgrep could not say.
        /// Characters other than letters, digits and / - _ and space match any character, so no path needs escaping.
        /// </summary>
        private static List<int> MacSteamCmdIds(string steamCmdPath)
        {
            try
            {
                // pgrep exits with 0 when something matched and 1 when nothing did; anything else is an error.
                int code = SteamCmd.RunTool("/usr/bin/pgrep", "-i -f " + SteamCmd.ArgumentQuote(MacPattern(steamCmdPath)), 5000, out string output, out _);
                return code == 0 ? ParseIds(output) : code == 1 ? new List<int>() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// pgrep's pattern for steamcmd.sh, or the steamcmd it starts, anywhere under this SteamCMD's folder.
        /// </summary>
        internal static string MacPattern(string steamCmdPath)
        {
            string folder = (Path.GetDirectoryName(Path.GetFullPath(steamCmdPath)) ?? string.Empty).TrimEnd('/');
            var pattern = new StringBuilder();
            foreach (char c in folder)
            {
                pattern.Append(char.IsLetterOrDigit(c) || c == '/' || c == '-' || c == '_' || c == ' ' ? c : '.');
            }

            return pattern.Append("/(.*/)?steamcmd(.sh)?( |$)").ToString();
        }

        private static List<int> ParseIds(string output)
        {
            var ids = new List<int>();
            foreach (string line in output.Split('\n'))
            {
                if (int.TryParse(line.Trim(), out int id) && id > 0)
                {
                    ids.Add(id);
                }
            }

            return ids;
        }

        /// <summary>Ends the macOS SteamCMD processes from this folder: politely, then for good after 3 seconds.</summary>
        private static int EndMacSteamCmd(string steamCmdPath)
        {
            macRunning = default;
            List<int> ids = MacSteamCmdIds(steamCmdPath);
            if (ids == null || ids.Count == 0)
            {
                return 0;
            }

            foreach (string signal in new[] { "-TERM", "-KILL" })
            {
                try
                {
                    SteamCmd.RunTool("/bin/kill", signal + " " + string.Join(" ", ids), 5000);
                }
                catch (Exception)
                {
                    // Some had already ended.
                }

                for (int wait = 0; wait < 30; wait++)
                {
                    List<int> left = MacSteamCmdIds(steamCmdPath);
                    if (left != null && left.Count == 0)
                    {
                        return ids.Count;
                    }

                    System.Threading.Thread.Sleep(100);
                }
            }

            Debug.LogWarning("[BuildUploader] SteamCMD kept running after it was told to end.");
            return ids.Count;
        }

        /// <summary>SteamCMD processes started from this exact steamcmd.exe; ones that cannot be inspected are left alone. Windows only.</summary>
        internal static List<Process> RunningSteamCmd(string steamCmdPath)
        {
            var found = new List<Process>();
            string wanted = Path.GetFullPath(steamCmdPath);
            foreach (Process process in Process.GetProcessesByName("steamcmd"))
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(process.MainModule.FileName), wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(process);
                        continue;
                    }
                }
                catch (Exception)
                {
                    // Another user's or an elevated process: not ours to judge.
                }

                process.Dispose();
            }

            return found;
        }

        /// <summary>Ends every SteamCMD started from this steamcmd.exe (steamcmd.sh on macOS); returns how many were ended.</summary>
        internal static int EndSteamCmd(string steamCmdPath)
        {
            if (SteamCmd.IsMac)
            {
                return EndMacSteamCmd(steamCmdPath);
            }

            int ended = 0;
            foreach (Process process in RunningSteamCmd(steamCmdPath))
            {
                using (process)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.Kill();
                            process.WaitForExit(3000);
                            ended++;
                        }
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("[BuildUploader] Could not end SteamCMD: " + exception.Message);
                    }
                }
            }

            return ended;
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < nextPoll)
            {
                return;
            }

            nextPoll = EditorApplication.timeSinceStartup + PollSeconds;
            if (pendingDeletes.Count > 0)
            {
                RetryDeletes();
            }

            if (!IsWatching)
            {
                return;
            }
            Upload upload = JsonUtility.FromJson<Upload>(SessionState.GetString(SessionKey, string.Empty));
            if (upload == null)
            {
                Forget();
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            bool changed = false;
            if (!upload.Ended && File.Exists(upload.DoneFile))
            {
                // The batch file ended. After updating itself SteamCMD starts again as a new process and the first
                // one exits, so the upload may still be going on: the log says when it is done, not this.
                upload.Ended = true;
                upload.ExitCode = ReadExitCode(upload.DoneFile) ?? -1;
                upload.ChangedAt = now;
                TryDelete(upload.DoneFile);
                changed = true;
            }

            long length = FileLength(upload.LogFile) + FileLength(upload.OtherLogFile);
            if (length != upload.SeenLength)
            {
                upload.SeenLength = length;
                upload.ChangedAt = now;
                changed = true;
                if (upload.Ended && AllFinished(upload))
                {
                    Complete(upload, upload.ExitCode);
                    return;
                }
            }

            bool running = MaybeRunning(upload.SteamCmdPath);
            if (running != (upload.QuietSince == 0d))
            {
                upload.QuietSince = running ? 0d : now;
                changed = true;
            }

            bool started = upload.ScriptStartedAt > 0d || string.IsNullOrEmpty(upload.StartedMark);
            if (!started && (upload.Ended || ScriptStarted(upload.StartedMark)))
            {
                upload.ScriptStartedAt = now;
                started = true;
                changed = true;
            }

            if (!started)
            {
                // The window has not run the script. Windows hands a new console to its terminal app, which now and
                // then takes long or drops it. A second window is safe: only one of them can take the start mark.
                if (upload.ReopenedAt == 0d)
                {
                    if (now - upload.StartedAt > ReopenSeconds)
                    {
                        if (!File.Exists(upload.Script))
                        {
                            Complete(upload, null, true);
                            return;
                        }

                        upload.ReopenedAt = now;
                        Reopen(upload);
                        changed = true;
                    }
                }
                else if (now - upload.ReopenedAt > NeverStartedSeconds)
                {
                    if (ShutOut(upload.StartedMark))
                    {
                        Complete(upload, null, true);
                        return;
                    }

                    // It began this very moment.
                    upload.ScriptStartedAt = now;
                    changed = true;
                }

                if (changed)
                {
                    SessionState.SetString(SessionKey, JsonUtility.ToJson(upload));
                }

                return;
            }

            // SteamCMD gets its time to appear from when the script began, not from when the window was asked for.
            double since = upload.ScriptStartedAt > 0d ? upload.ScriptStartedAt : upload.StartedAt;
            bool gone = !running && now - upload.QuietSince >= GoneSeconds;
            if (upload.Ended ? gone || now - upload.ChangedAt > StalledSeconds : gone && now - since > StartupGraceSeconds)
            {
                Complete(upload, upload.Ended ? upload.ExitCode : null);
                return;
            }

            if (changed)
            {
                SessionState.SetString(SessionKey, JsonUtility.ToJson(upload));
            }
        }

        /// <summary>Opens a second window on the upload's script, which the first one has not run.</summary>
        private static void Reopen(Upload upload)
        {
            Debug.LogWarning($"[BuildUploader] SteamCMD's window has not run the upload's script after {ReopenSeconds:0} seconds; opening it again.");
            try
            {
                string note = SteamCmd.OpenInWindow(upload.Script, Path.GetDirectoryName(upload.SteamCmdPath) ?? string.Empty, "SteamCMD upload", "auto");
                if (note.Length > 0)
                {
                    upload.LaunchNote = note;
                }
            }
            catch (Exception exception)
            {
                upload.LaunchNote = "The window could not be opened: " + exception.Message;
            }
        }

        /// <summary>
        /// The mark a SteamCMD script takes as its first step, by making a folder of this name. The window that runs
        /// the script reports nothing, so the mark is how the editor knows the script began. Only one taker gets it:
        /// a second window on the same script ends at once, and so does a window that opens after the editor gave up
        /// and took the mark itself.
        /// </summary>
        internal static string StartedMarkOf(string scriptOrDoneFile) => Path.ChangeExtension(scriptOrDoneFile, ".started");

        /// <summary>Whether the script took its mark: SteamCMD was run, or is about to be.</summary>
        internal static bool ScriptStarted(string mark) => !string.IsNullOrEmpty(mark) && Directory.Exists(mark);

        /// <summary>
        /// Takes the mark for the editor, so a window that opens late can no longer run SteamCMD. False when the
        /// script took it first: it is running after all.
        /// </summary>
        internal static bool ShutOut(string mark)
        {
            if (string.IsNullOrEmpty(mark))
            {
                return true;
            }

            if (Directory.Exists(mark))
            {
                return false;
            }

            try
            {
                // CreateNew fails when the script's folder got there first, and the script's mkdir fails on this file.
                using (new FileStream(mark, FileMode.CreateNew))
                {
                }

                return true;
            }
            catch (Exception)
            {
                return !Directory.Exists(mark);
            }
        }

        /// <summary>Removes a start mark, whoever took it.</summary>
        internal static void ClearMark(string mark)
        {
            if (string.IsNullOrEmpty(mark))
            {
                return;
            }

            try
            {
                if (Directory.Exists(mark))
                {
                    Directory.Delete(mark, true);
                }
                else
                {
                    File.Delete(mark);
                }
            }
            catch (Exception)
            {
                // The next run clears it.
            }
        }

        /// <summary>Why SteamCMD never ran, for an upload or a download that ended so.</summary>
        /// <param name="nothingDone">What that means for the person, such as that nothing was sent.</param>
        internal static string NeverStartedReason(bool scriptThere, bool reopened, string launchNote, string nothingDone)
        {
            string what = !scriptThere
                ? "SteamCMD never started: its script was gone before its window could run it."
                : reopened
                    ? "SteamCMD never started: its window did not open, or did not run its script, though it was opened twice."
                    : "SteamCMD never started: its window did not open, or did not run its script.";
            return $"{what}{(string.IsNullOrEmpty(launchNote) ? string.Empty : " " + launchNote)} {nothingDone}";
        }

        private static bool SamePath(string first, string second)
        {
            try
            {
                return string.Equals(Path.GetFullPath(first).TrimEnd('\\', '/'), Path.GetFullPath(second).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Whether SteamCMD's log already names a new build for every app of the upload.</summary>
        private static bool AllFinished(Upload upload)
        {
            if (upload.AppIds.Count == 0)
            {
                return false;
            }

            var finished = new HashSet<uint>();
            foreach (Match success in Success.Matches(ReadNewLog(upload.LogFile, upload.LogOffset, upload.OtherLogFile, upload.OtherLogOffset)))
            {
                if (uint.TryParse(success.Groups["app"].Value, out uint app))
                {
                    finished.Add(app);
                }
            }

            return upload.AppIds.All(finished.Contains);
        }

        /// <summary>
        /// Whether a SteamCMD that may be the upload's is running. A steamcmd process the editor cannot look into
        /// counts, so an upload that is still going is never called over; it is not ended either.
        /// </summary>
        private static bool MaybeRunning(string steamCmdPath)
        {
            if (SteamCmd.IsMac)
            {
                return IsSteamCmdRunning(steamCmdPath);
            }

            string wanted = Path.GetFullPath(steamCmdPath);
            bool found = false;
            foreach (Process process in Process.GetProcessesByName("steamcmd"))
            {
                using (process)
                {
                    try
                    {
                        found |= string.Equals(Path.GetFullPath(process.MainModule.FileName), wanted, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        found = true;
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// Deletes the depot versions downloaded from Steam that were to go once their upload had gone up; one that
        /// was to be kept, or a build made here, is never touched. Returns a sentence for the upload's message.
        /// </summary>
        private static string DeleteDownloads(IEnumerable<string> buildPaths)
        {
            var deleted = new List<string>();
            foreach (string path in buildPaths)
            {
                SteamBuildInfo build = SteamBuildInfo.TryRead(path);
                if (build is not { FromSteam: true } || !build.Manifest.DeleteAfterUpload)
                {
                    continue;
                }

                if (SteamUploadService.TryDelete(build, out string error, ask: false))
                {
                    deleted.Add(build.FolderName);
                }
                else
                {
                    Debug.LogWarning($"[BuildUploader] {build.FolderName} was to be deleted after the upload, but could not be: {error}");
                }
            }

            return deleted.Count == 0 ? string.Empty : $" Deleted the download{(deleted.Count > 1 ? "s" : string.Empty)} from Steam: {string.Join(", ", deleted)}.";
        }

        /// <param name="exitCode">SteamCMD's exit code, or null when its window was closed before it finished.</param>
        /// <param name="neverStarted">The window never ran the script, so SteamCMD never ran.</param>
        private static void Complete(Upload upload, int? exitCode, bool neverStarted = false)
        {
            Forget();
            TryDelete(upload.DoneFile);
            int ended = EndSteamCmd(upload.SteamCmdPath);
            if (ended > 0)
            {
                Debug.Log($"[BuildUploader] Ended {ended} SteamCMD process(es) left running after the upload.");
            }

            string log = ReadNewLog(upload.LogFile, upload.LogOffset, upload.OtherLogFile, upload.OtherLogOffset);
            string steamPipe = SteamPipeLogs(upload.StagingFolder);
            bool scriptThere = !string.IsNullOrEmpty(upload.Script) && File.Exists(upload.Script);
            CleanUp(upload);
            var buildIds = new Dictionary<uint, string>();
            foreach (Match success in Success.Matches(log + "\n" + steamPipe))
            {
                if (uint.TryParse(success.Groups["app"].Value, out uint app))
                {
                    buildIds[app] = success.Groups["build"].Value;
                }
            }

            uint firstApp = upload.AppIds.Count > 0 ? upload.AppIds[0] : 0;
            List<uint> done = upload.AppIds.Where(buildIds.ContainsKey).ToList();
            bool uploaded = upload.AppIds.Count > 0 && done.Count == upload.AppIds.Count;
            var result = new UploadResult
            {
                Builds = upload.BuildPaths,
                Build = upload.BuildPaths.Count > 0 ? upload.BuildPaths[0] : string.Empty,
                AppId = firstApp,
                AppIds = upload.AppIds,
                BuildId = buildIds.TryGetValue(firstApp, out string firstBuild) ? firstBuild : string.Empty,
                BuildIds = upload.AppIds.Select(app => buildIds.TryGetValue(app, out string id) ? id : string.Empty).ToList(),
                Preview = upload.Preview,
                SetLive = upload.AppIds.Select((_, index) => upload.Preview ? string.Empty : BranchOf(upload, index)).ToList(),
                MayBeMerged = !upload.Preview && upload.AppIds.Where((app, index) => upload.Lacking != null && upload.Lacking.Contains(app) && BranchOf(upload, index).Length > 0).Any()
            };

            string message;
            if (uploaded)
            {
                string builds = string.Join(", ", upload.AppIds.Select((app, index) =>
                    $"app {app} as build {buildIds[app]}" + (BranchOf(upload, index).Length > 0 ? $", to go live on {BranchOf(upload, index)}" : string.Empty)));
                message = upload.Preview
                    ? $"{upload.FolderName} checked as a preview for {string.Join(", ", upload.AppIds.Select(app => "app " + app))}; nothing was sent."
                    : $"{upload.FolderName} uploaded to {builds}.";
                if (!upload.Preview)
                {
                    message += MergeNote(upload, buildIds);
                    message += DeleteDownloads(upload.BuildPaths);
                    for (int i = 0; i < upload.AppIds.Count; i++)
                    {
                        // A branch holds another build now: what Steam said before the upload is out of date.
                        if (BranchOf(upload, i).Length > 0)
                        {
                            SteamDepotVersions.Forget(upload.AppIds[i]);
                        }
                    }
                }

                Debug.Log("[BuildUploader] " + message);
                result.State = UploadState.Succeeded;
                result.Message = message;
                Record(result);
                Finished?.Invoke(message, true);
                if (Application.isBatchMode)
                {
                    return;
                }

                EditorApplication.delayCall += () =>
                {
                    if (upload.Preview)
                    {
                        EditorUtility.DisplayDialog("Upload to Steam: preview done", message, "OK");
                    }
                    else if (EditorUtility.DisplayDialog("Upload to Steam: done",
                                 message + (upload.AppIds.Select((_, index) => BranchOf(upload, index)).All(branch => branch.Length > 0)
                                     ? string.Empty
                                     : "\n\nWhere no branch was named, it is on Steam but not live on any branch. Set it live on the app's Builds page in Steamworks."),
                                 BuildsPageButton(upload.AppIds), "OK"))
                    {
                        OpenBuildsPages(upload.AppIds);
                    }
                };
                return;
            }

            List<string> errors = ErrorLines(log);
            if (exitCode == 0 && errors.Count == 0 && done.Count == 0)
            {
                // SteamCMD ended cleanly but its log names no build: most likely it went up, so the person checks.
                message = $"{upload.FolderName}: SteamCMD finished without an error, but its log does not name the new build. " +
                          "It most likely went up: the app's Builds page in Steamworks shows it.";
                Debug.LogWarning("[BuildUploader] " + message);
                result.State = UploadState.Unconfirmed;
                result.Message = message;
                Record(result);
                Finished?.Invoke(message, true);
                if (Application.isBatchMode)
                {
                    return;
                }

                EditorApplication.delayCall += () =>
                {
                    int picked = EditorUtility.DisplayDialogComplex("Upload to Steam: check Steamworks", message, BuildsPageButton(upload.AppIds), "OK", "Show SteamCMD log");
                    if (picked == 0)
                    {
                        OpenBuildsPages(upload.AppIds);
                    }
                    else if (picked == 2 && NewestLog(upload.LogFile, upload.OtherLogFile) is { Length: > 0 } shown)
                    {
                        EditorUtility.RevealInFinder(shown);
                    }
                };
                return;
            }

            string reason = neverStarted
                ? NeverStartedReason(scriptThere, upload.ReopenedAt > 0d, upload.LaunchNote, "Nothing was sent to Steam, so it is safe to upload again.")
                : exitCode == null
                ? "The SteamCMD window was closed before the upload finished."
                : errors.Count > 0
                    ? string.Join("\n", errors)
                    : $"SteamCMD ended with code {exitCode} without reporting a finished build.";
            if (done.Count > 0)
            {
                reason = $"Only {string.Join(", ", done.Select(app => $"app {app} (build {buildIds[app]})"))} went up. {reason}";
            }

            message = $"{upload.FolderName} did not upload. {reason}";
            Debug.LogError("[BuildUploader] " + message);
            result.State = UploadState.Failed;
            result.Message = message;
            result.ExitCode = exitCode ?? -1;
            result.NeverStarted = neverStarted;
            Record(result);
            Finished?.Invoke($"{upload.FolderName} did not upload: {(errors.Count > 0 ? errors[errors.Count - 1] : reason)}", false);
            if (Application.isBatchMode)
            {
                return;
            }

            EditorApplication.delayCall += () =>
            {
                int picked = EditorUtility.DisplayDialogComplex("Upload to Steam: failed", $"{upload.FolderName} did not upload.\n\n{reason}",
                    "Show SteamCMD log", "OK", BuildsPageButton(upload.AppIds));
                if (picked == 0 && NewestLog(upload.LogFile, upload.OtherLogFile) is { Length: > 0 } shown)
                {
                    EditorUtility.RevealInFinder(shown);
                }
                else if (picked == 2)
                {
                    OpenBuildsPages(upload.AppIds);
                }
            };
        }

        /// <summary>The Steamworks Builds page of an app, where its uploads are listed and set live.</summary>
        public static string BuildsPageUrl(uint appId) => SteamworksPages.Builds(appId);

        private static string BuildsPageButton(List<uint> appIds) =>
            appIds.Distinct().Count() > 1 ? "Open the builds pages" : "Open the builds page";

        /// <summary>Opens the Builds page of each app the upload went to.</summary>
        private static void OpenBuildsPages(IEnumerable<uint> appIds)
        {
            foreach (uint app in appIds.Where(app => app > 0).Distinct())
            {
                Application.OpenURL(BuildsPageUrl(app));
            }
        }

        /// <summary>The SteamPipe build logs in the staging folder's output, which name the new build too.</summary>
        private static string SteamPipeLogs(string stagingFolder)
        {
            try
            {
                string output = string.IsNullOrEmpty(stagingFolder) ? string.Empty : Path.Combine(stagingFolder, "output");
                if (output.Length == 0 || !Directory.Exists(output))
                {
                    return string.Empty;
                }

                var text = new StringBuilder();
                foreach (string file in Directory.GetFiles(output, "*.log"))
                {
                    text.AppendLine(ReadFrom(file, 0));
                }

                return text.ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>Keeps the upload's SteamPipe logs with the build and deletes the staging folder for good.</summary>
        private static void CleanUp(Upload upload)
        {
            if (string.IsNullOrEmpty(upload.StagingFolder))
            {
                return;
            }

            foreach (string build in upload.BuildPaths)
            {
                SteamUploadService.KeepLogs(upload.StagingFolder, build);
            }
            if (!SteamUploadService.DeleteStaging(upload.StagingFolder, out _))
            {
                // The console window may still be closing; try again for a while.
                pendingDeletes.Add((upload.StagingFolder, EditorApplication.timeSinceStartup + DeleteRetrySeconds));
            }
        }

        private static void RetryDeletes()
        {
            for (int i = pendingDeletes.Count - 1; i >= 0; i--)
            {
                (string folder, double giveUpAt) = pendingDeletes[i];
                if (SteamUploadService.DeleteStaging(folder, out string error))
                {
                    pendingDeletes.RemoveAt(i);
                }
                else if (EditorApplication.timeSinceStartup > giveUpAt)
                {
                    pendingDeletes.RemoveAt(i);
                    Debug.LogWarning($"[BuildUploader] Could not delete {folder} ({error}); the next upload deletes it.");
                }
            }
        }

        private static void Record(UploadResult result)
        {
            if (string.IsNullOrEmpty(result.Build))
            {
                UploadResult previous = LastResult;
                result.Build = previous?.Build ?? string.Empty;
            }

            result.At = DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            SessionState.SetString(ResultKey, JsonUtility.ToJson(result));
        }

        /// <summary>
        /// What SteamCMD logged since the upload started. SteamCMD starts a new log once its log reaches 1 MB and
        /// keeps the old one as console_log.previous.txt, even in the middle of an upload; then the upload's start
        /// is read from that one and the rest from the new log.
        /// </summary>
        internal static string ReadNewLog(string path, long offset)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            if (FileLength(path) >= offset)
            {
                return ReadFrom(path, offset);
            }

            string previous = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
                Path.GetFileNameWithoutExtension(path) + ".previous" + Path.GetExtension(path));
            return ReadFrom(previous, FileLength(previous) >= offset ? offset : 0) + "\n" + ReadFrom(path, 0);
        }

        /// <summary>The branch the upload's app at <paramref name="index"/> is set live on; empty for none.</summary>
        private static string BranchOf(Upload upload, int index) =>
            upload.SetLive != null && index >= 0 && index < upload.SetLive.Count ? upload.SetLive[index] ?? string.Empty : string.Empty;

        /// <summary>
        /// For an upload that lacked a depot. Set live on a branch: Steam merged it with the build the branch had
        /// when that build holds depots the upload lacks, and SteamCMD names the merged build. Not set live: Steam
        /// does the same when a person sets it live on the Steamworks site.
        /// </summary>
        private static string MergeNote(Upload upload, Dictionary<uint, string> buildIds)
        {
            var note = new StringBuilder();
            for (int i = 0; i < upload.AppIds.Count; i++)
            {
                uint app = upload.AppIds[i];
                if (upload.Lacking == null || !upload.Lacking.Contains(app) || !buildIds.TryGetValue(app, out string build))
                {
                    continue;
                }

                string branch = BranchOf(upload, i);
                if (branch.Length == 0)
                {
                    note.Append($" This upload did not hold every depot of app {app} and is not live on any branch. When you set it live on the Steamworks Builds page, " +
                                "Steam merges it with the build that branch has, which keeps the other depots if that build holds them. Its preview shows that before you confirm.");
                    continue;
                }

                note.Append($" This upload did not hold every depot of app {app}. Where the build \"{branch}\" had before holds the others, Steam merged the two: " +
                            $"build {build} is then the merged one, and the upload itself is listed just under it on the Builds page.");
            }

            return note.ToString();
        }

        /// <summary>
        /// The same, and on macOS from the log in SteamCMD's other folder when its own log has nothing new. That
        /// other log is the Steam app's when the app is installed, so it is never mixed in with SteamCMD's own.
        /// </summary>
        internal static string ReadNewLog(string path, long offset, string otherPath, long otherOffset)
        {
            string log = ReadNewLog(path, offset);
            return log.Trim().Length > 0 || string.IsNullOrEmpty(otherPath) ? log : ReadNewLog(otherPath, otherOffset);
        }

        /// <summary>A log's length now: where to read from once SteamCMD has run.</summary>
        internal static long LogLength(string path) => FileLength(path);

        /// <summary>Of SteamCMD's two possible logs, the one written last; empty when neither exists.</summary>
        internal static string NewestLog(string path, string otherPath)
        {
            bool has = !string.IsNullOrEmpty(path) && File.Exists(path);
            bool hasOther = !string.IsNullOrEmpty(otherPath) && File.Exists(otherPath);
            return has && hasOther ? File.GetLastWriteTimeUtc(otherPath) > File.GetLastWriteTimeUtc(path) ? otherPath : path
                : has ? path
                : hasOther ? otherPath
                : string.Empty;
        }

        private static long FileLength(string path)
        {
            try
            {
                return string.IsNullOrEmpty(path) || !File.Exists(path) ? 0 : new FileInfo(path).Length;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>A file's text from <paramref name="offset"/>, read while SteamCMD may still be writing it.</summary>
        private static string ReadFrom(string path, long offset)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return string.Empty;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(Math.Min(Math.Max(0, offset), stream.Length), SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[BuildUploader] Could not read {Path.GetFileName(path)}: {exception.Message}");
                return string.Empty;
            }
        }

        private static List<string> ErrorLines(string log)
        {
            var errors = new List<string>();
            foreach (string raw in log.Split('\n'))
            {
                string line = Timestamp.Replace(raw.Trim(), string.Empty);
                line = Timestamp.Replace(line, string.Empty).Trim();
                if (line.Length > 0 && (line.Contains("ERROR") || line.Contains("FAILED") || line.IndexOf("failure", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    errors.Add(line);
                }
            }

            return errors.Count > ShownErrors ? errors.GetRange(errors.Count - ShownErrors, ShownErrors) : errors;
        }

        private static int? ReadExitCode(string path)
        {
            try
            {
                return int.TryParse(File.ReadAllText(path).Trim(), out int code) ? code : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception)
            {
                // Left for the next upload to overwrite.
            }
        }
    }

    public enum UploadState
    {
        Uploading,
        Succeeded,
        Failed,

        /// <summary>SteamCMD ended without an error but did not name the new build: the Steamworks Builds page shows whether it went up.</summary>
        Unconfirmed
    }

    /// <summary>An upload's state as the watcher last saw it.</summary>
    [Serializable]
    public sealed class UploadResult
    {
        public UploadState State;

        /// <summary>The first build that went up; <see cref="Builds"/> has all of them.</summary>
        public string Build = string.Empty;

        public List<string> Builds = new();

        /// <summary>The first app's ID and Steam build ID; <see cref="AppIds"/> and <see cref="BuildIds"/> have one per app.</summary>
        public uint AppId;

        public string BuildId = string.Empty;
        public List<uint> AppIds = new();
        public List<string> BuildIds = new();
        public bool Preview;

        /// <summary>The branch each app's build was to go live on, in the order of <see cref="AppIds"/>; empty for none.</summary>
        public List<string> SetLive = new();

        /// <summary>
        /// The upload lacked a depot and was set live on a branch: when that branch's build held the depot, Steam
        /// made a merged build and <see cref="BuildId"/> names that one, not the upload itself.
        /// </summary>
        public bool MayBeMerged;

        /// <summary>The upload failed because SteamCMD never ran: nothing was sent, and the same upload can be started again.</summary>
        public bool NeverStarted;
        public int ExitCode;
        public string Message = string.Empty;
        public string At = string.Empty;
    }
}
