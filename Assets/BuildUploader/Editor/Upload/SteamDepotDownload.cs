using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace BuildUploader
{
    public enum DepotDownloadState
    {
        Downloading,
        Succeeded,
        Failed,
        Cancelled
    }

    /// <summary>How the last download of a depot version ended, or how far the current one is.</summary>
    [Serializable]
    public sealed class DepotDownloadResult
    {
        public DepotDownloadState State;
        public uint AppId;
        public uint DepotId;
        public string ManifestId = string.Empty;

        /// <summary>The build folder the download became; empty until it succeeded.</summary>
        public string Folder = string.Empty;

        public string Message = string.Empty;

        /// <summary>The last line SteamCMD printed while downloading.</summary>
        public string Progress = string.Empty;

        public string At = string.Empty;
    }

    /// <summary>What to download, and the release it is fetched to go up with.</summary>
    public sealed class DepotDownloadRequest
    {
        public uint AppId;
        public uint DepotId;

        /// <summary>The depot version: a manifest ID from <see cref="SteamDepotVersions"/> or the Steamworks Builds page.</summary>
        public string ManifestId = string.Empty;

        public string BuildId = string.Empty;
        public string Branch = string.Empty;
        public string Description = string.Empty;

        /// <summary>The version's size on disk, to check the free space against; 0 skips the check.</summary>
        public long Bytes;

        /// <summary>The version and build type of the build it goes up with: it pairs with that release only.</summary>
        public string PairVersion = string.Empty;

        public string PairBuildType = string.Empty;

        /// <summary>Delete the downloaded folder once an upload it was part of has gone up; false keeps it in the builds folder.</summary>
        public bool DeleteAfterUpload;
    }

    /// <summary>
    /// Downloads one version of a depot from Steam with SteamCMD (<c>download_depot</c>, the saved login, in a
    /// window of its own so a Steam Guard prompt can be answered) and files it in the builds folder as a build that
    /// came from Steam. It then goes up with another platform's build as one Steam build, so a platform that was
    /// not built on this machine keeps its files. Only reads from Steam; nothing there is changed.
    /// </summary>
    [InitializeOnLoad]
    public static class SteamDepotDownload
    {
        private const string SessionKey = "BuildUploader.DepotDownload";
        private const string ResultKey = "BuildUploader.DepotDownloadResult";
        private const double PollSeconds = 1d;
        private const double StartupGraceSeconds = 30d;
        private const double GoneSeconds = 5d;
        private const int ShownErrors = 6;

        /// <summary>Next to a depot's download folder in SteamCMD: the version the tool is downloading into it.</summary>
        private const string MarkerExtension = ".builduploader";

        // SteamCMD's line for a finished download, with the folder it went to: in quotes, or bare up to the file count.
        private static readonly Regex Complete = new(@"Depot download complete\s*:?\s*(?:""(?<path>[^""\r\n]+)""|(?<path>[^""\r\n(]*))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Timestamp = new(@"^\[[^\]]*\]:?\s*", RegexOptions.CultureInvariant);
        private static readonly Regex UnsafeName = new(@"[<>:""/\\|?*\x00-\x1f]", RegexOptions.CultureInvariant);
        private static double nextPoll;

        // SteamCMD prints nothing while a depot downloads, so how far it is comes from the folder it fills.
        private const double MeasureBudgetSeconds = 0.2d;
        private static double nextMeasure;
        private static double measureEvery = 3d;

        [Serializable]
        private sealed class Job
        {
            public uint AppId;
            public uint DepotId;
            public string ManifestId = string.Empty;
            public string BuildId = string.Empty;
            public string Branch = string.Empty;
            public string Description = string.Empty;
            public string PairVersion = string.Empty;
            public string PairBuildType = string.Empty;
            public bool DeleteAfterUpload;
            public string AppName = string.Empty;
            public string ProductName = string.Empty;
            public string Platform = string.Empty;
            public string Target = string.Empty;
            public string OutputRoot = string.Empty;
            public string Script = string.Empty;
            public string DoneFile = string.Empty;
            public string LogFile = string.Empty;
            public long LogOffset;
            public string OtherLogFile = string.Empty;
            public long OtherLogOffset;
            public string SteamCmdPath = string.Empty;
            public string SteamCmdFolder = string.Empty;
            public string DataFolder = string.Empty;
            public double StartedAt;
            public bool Ended;
            public int ExitCode;
            public double QuietSince;

            /// <summary>The script's start mark and what became of it; see the same fields of an upload in SteamUploadWatcher.</summary>
            public string StartedMark = string.Empty;
            public double ScriptStartedAt;
            public double ReopenedAt;
            public string LaunchNote = string.Empty;
            public string Progress = string.Empty;

            /// <summary>The version's size on disk when Steam's list gave it; 0 when unknown.</summary>
            public long Bytes;
        }

        static SteamDepotDownload()
        {
            EditorApplication.update += Poll;
        }

        /// <summary>Says how a download ended: the message and whether the depot version is in the builds folder.</summary>
        public static event Action<string, bool> Finished;

        public static bool IsDownloading => SessionState.GetString(SessionKey, string.Empty).Length > 0;

        /// <summary>How the last download in this editor session ended, or how far the current one is; null before any.</summary>
        public static DepotDownloadResult LastResult
        {
            get
            {
                string json = SessionState.GetString(ResultKey, string.Empty);
                return json.Length == 0 ? null : JsonUtility.FromJson<DepotDownloadResult>(json);
            }
        }

        /// <summary>The download of this depot version already in the builds folder, or null.</summary>
        public static SteamBuildInfo FindDownloaded(SteamBuildConfig config, uint appId, uint depotId, string manifestId, IEnumerable<SteamBuildInfo> all = null) =>
            (all ?? SteamBuildInfo.Scan(config.ResolvedOutputRoot)).FirstOrDefault(build =>
                build is { IsValid: true, FromSteam: true } && build.AppId == appId && build.DepotId == depotId &&
                string.Equals(build.Manifest.SteamManifestId, (manifestId ?? string.Empty).Trim(), StringComparison.Ordinal));

        /// <summary>SteamCMD's arguments for one depot version; the platform makes it fetch a depot made for another system.</summary>
        internal static string Arguments(string username, uint appId, uint depotId, string manifestId, DepotPlatform platform, Func<string, string> quote)
        {
            string os = platform == DepotPlatform.Windows ? "windows" : platform == DepotPlatform.macOS ? "macos" : platform == DepotPlatform.Linux ? "linux" : string.Empty;
            string name = username.Trim();
            return (os.Length > 0 ? $"+@sSteamCmdForcePlatformType {os} " : string.Empty) +
                   $"+login {(name.IndexOf(' ') >= 0 ? quote(name) : name)} " +
                   $"+download_depot {appId.ToString(CultureInfo.InvariantCulture)} {depotId.ToString(CultureInfo.InvariantCulture)} {manifestId} +quit";
        }

        /// <summary>
        /// Starts the download and returns once SteamCMD is open; <see cref="LastResult"/> and <see cref="Finished"/>
        /// say how it went. When this depot version is already in the builds folder, it is only paired with the
        /// release asked for, and nothing is downloaded. False, with why, when it cannot start.
        /// </summary>
        /// <param name="endRunningSteamCmd">End a SteamCMD already running from the same folder instead of refusing.</param>
        public static bool Start(SteamBuildConfig config, DepotDownloadRequest request, out string message, bool endRunningSteamCmd = false)
        {
            if (config == null || request == null)
            {
                message = "No config.";
                return false;
            }

            string manifestId = (request.ManifestId ?? string.Empty).Trim();
            if (!SteamDepotVersions.IsId(manifestId))
            {
                message = "Not a depot version: a manifest ID is digits only, as the Steamworks Builds page shows it for each depot of a build.";
                return false;
            }

            SteamApp app = config.FindApp(request.AppId);
            SteamDepot depot = app?.FindDepot(request.DepotId);
            if (app == null || depot == null)
            {
                message = $"Depot {request.DepotId} of app {request.AppId} is not on the Settings tab. Add it there first: the download is filed under it.";
                return false;
            }

            if (IsDownloading)
            {
                message = "A depot is already being downloaded; wait for it or cancel it.";
                return false;
            }

            SteamBuildInfo have = FindDownloaded(config, request.AppId, request.DepotId, manifestId);
            if (have != null)
            {
                SteamBuildManifest manifest = have.Manifest;
                manifest.PairVersion = request.PairVersion ?? string.Empty;
                manifest.PairBuildType = request.PairBuildType ?? string.Empty;
                manifest.DeleteAfterUpload = request.DeleteAfterUpload;
                SteamBuildInfo.WriteManifest(have.FullPath, manifest);
                Unpair(config.ResolvedOutputRoot, request.AppId, request.DepotId, manifest.PairVersion, manifest.PairBuildType, have.FullPath);
                message = $"{have.FolderName} is this depot version already, so nothing was downloaded. It now goes up with {Release(request)}.";
                Record(new DepotDownloadResult
                {
                    State = DepotDownloadState.Succeeded, AppId = request.AppId, DepotId = request.DepotId, ManifestId = manifestId, Folder = have.FullPath, Message = message
                });
                Finished?.Invoke(message, true);
                return true;
            }

            SteamCmd.Location steamCmd = SteamCmd.Find();
            if (!steamCmd.Success)
            {
                message = steamCmd.Message;
                return false;
            }

            string username = SteamBuildUserSettings.instance.SteamUsername;
            if (!SteamCmd.IsValidUsername(username))
            {
                message = "No Steam account is set: add it on the Settings tab, then log in once.";
                return false;
            }

            if (SteamCmd.IsBusy || SteamUploadWatcher.IsWatching || SteamDepotVersions.IsFetching)
            {
                message = "SteamCMD is busy (an install, upload or a question to Steam); download once it is done.";
                return false;
            }

            if (SteamCmd.IsRunning(steamCmd.SteamCmdPath))
            {
                if (!endRunningSteamCmd)
                {
                    message = "SteamCMD is already running from this folder (an upload or login still going). Wait for it, or end it first.";
                    return false;
                }

                SteamUploadWatcher.EndSteamCmd(steamCmd.SteamCmdPath);
            }

            string outputRoot = config.ResolvedOutputRoot;
            string space = SpaceProblem(request.Bytes, steamCmd.DataFolder, outputRoot);
            if (space.Length > 0)
            {
                message = space;
                return false;
            }

            var job = new Job
            {
                AppId = request.AppId,
                DepotId = request.DepotId,
                ManifestId = manifestId,
                BuildId = (request.BuildId ?? string.Empty).Trim(),
                Branch = (request.Branch ?? string.Empty).Trim(),
                Description = (request.Description ?? string.Empty).Trim(),
                PairVersion = request.PairVersion ?? string.Empty,
                PairBuildType = request.PairBuildType ?? string.Empty,
                DeleteAfterUpload = request.DeleteAfterUpload,
                Bytes = Math.Max(0, request.Bytes),
                AppName = app.Name ?? string.Empty,
                ProductName = PlayerSettings.productName ?? string.Empty,
                Platform = SteamPlatforms.Name(depot.Platform),
                Target = SteamPlatforms.TargetFor(depot.Platform)?.ToString() ?? string.Empty,
                OutputRoot = outputRoot,
                LogFile = steamCmd.LogPath,
                OtherLogFile = steamCmd.OtherLogPath,
                SteamCmdPath = steamCmd.SteamCmdPath,
                SteamCmdFolder = steamCmd.Folder,
                DataFolder = steamCmd.DataFolder,
                StartedAt = EditorApplication.timeSinceStartup
            };

            try
            {
                string folder = Path.Combine(SteamBuildConfig.ProjectFolder, "Library", "BuildUploader");
                Directory.CreateDirectory(folder);
                job.Script = Path.Combine(folder, "steam_download" + SteamCmd.ScriptExtension);
                job.DoneFile = Path.ChangeExtension(job.Script, ".done");
                if (File.Exists(job.DoneFile))
                {
                    File.Delete(job.DoneFile);
                }

                job.StartedMark = SteamUploadWatcher.StartedMarkOf(job.Script);
                SteamUploadWatcher.ClearMark(job.StartedMark);

                string title = $"depot {job.DepotId} of {job.AppName} ({job.Platform})";
                File.WriteAllText(job.Script,
                    SteamCmd.IsMac ? MacScript(title, steamCmd, username, job, depot.Platform) : WindowsScript(title, steamCmd, username, job, depot.Platform),
                    new UTF8Encoding(false));
                PrepareContent(job);
                job.LogOffset = File.Exists(job.LogFile) ? new FileInfo(job.LogFile).Length : 0;
                job.OtherLogOffset = SteamUploadWatcher.LogLength(job.OtherLogFile);
                job.LaunchNote = SteamCmd.OpenInWindow(job.Script, steamCmd.Folder, "SteamCMD download", "auto");
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Download failed: " + exception);
                message = "SteamCMD could not be opened: " + exception.Message;
                return false;
            }

            SessionState.SetString(SessionKey, JsonUtility.ToJson(job));
            message = $"SteamCMD is downloading depot {job.DepotId} ({job.Platform}, {Version(job)}) in its own window{(request.Bytes > 0 ? ", " + ByteSize.FormatDecimal(request.Bytes) + " on disk" : string.Empty)}. " +
                      "A popup says how it went." + ExecutableNote(depot.Platform);
            Record(new DepotDownloadResult
            {
                State = DepotDownloadState.Downloading, AppId = job.AppId, DepotId = job.DepotId, ManifestId = job.ManifestId, Message = message
            });
            return true;
        }

        /// <summary>Ends the download's SteamCMD. What it had fetched stays in SteamCMD's folder, so the same download picks up from there.</summary>
        public static bool Cancel(out string message)
        {
            string json = SessionState.GetString(SessionKey, string.Empty);
            Job job = json.Length == 0 ? null : JsonUtility.FromJson<Job>(json);
            if (job == null)
            {
                message = "No download is running.";
                return false;
            }

            SessionState.EraseString(SessionKey);
            SteamUploadWatcher.EndSteamCmd(job.SteamCmdPath);
            TryDelete(job.DoneFile);
            TryDelete(job.Script);
            SteamUploadWatcher.ClearMark(job.StartedMark);
            message = $"Download of depot {job.DepotId} cancelled. What SteamCMD had fetched stays in its folder; the same download picks up from there.";
            Record(new DepotDownloadResult { State = DepotDownloadState.Cancelled, AppId = job.AppId, DepotId = job.DepotId, ManifestId = job.ManifestId, Message = message });
            Finished?.Invoke(message, false);
            return true;
        }

        /// <summary>
        /// Why there is not enough room for a download of <paramref name="bytes"/>, or empty. SteamCMD fetches into
        /// its own folder; the files are then moved to the builds folder, which needs the room again on another drive.
        /// </summary>
        internal static string SpaceProblem(long bytes, string steamCmdFolder, string outputRoot)
        {
            if (bytes <= 0)
            {
                return string.Empty;
            }

            long needed = bytes + bytes / 20;
            foreach (string folder in new[] { steamCmdFolder, outputRoot }.Where(folder => !string.IsNullOrEmpty(folder)).Distinct())
            {
                long free = FreeBytes(folder);
                if (free >= 0 && free < needed)
                {
                    return $"Not enough room on {Path.GetPathRoot(Path.GetFullPath(folder))}: the depot is {ByteSize.FormatDecimal(bytes)} on disk and {ByteSize.FormatDecimal(free)} is free. " +
                           (SameDrive(steamCmdFolder, outputRoot) ? string.Empty : "SteamCMD fetches into its own folder first; the files are then moved to the builds folder. ") +
                           "Free some space, or build this platform instead.";
                }
            }

            return string.Empty;
        }

        private static long FreeBytes(string folder)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(folder));
                return string.IsNullOrEmpty(root) ? -1 : new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static bool SameDrive(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static string ExecutableNote(DepotPlatform platform) =>
            !SteamCmd.IsMac && platform is DepotPlatform.macOS or DepotPlatform.Linux
                ? $" Windows keeps no executable permission, so a {SteamPlatforms.Name(platform)} depot downloaded here and sent again may not start for players: download and upload {SteamPlatforms.Name(platform)} depots on a Mac or Linux machine, or check this one on a beta branch first."
                : string.Empty;

        private static string Release(DepotDownloadRequest request) =>
            string.IsNullOrEmpty(request.PairVersion) ? "builds with no version" : $"v{request.PairVersion} {request.PairBuildType}".Trim();

        private static string Version(Job job) => job.BuildId.Length > 0 ? "Steam build " + job.BuildId : "version " + job.ManifestId;

        private static string WindowsScript(string title, SteamCmd.Location steamCmd, string username, Job job, DepotPlatform platform)
        {
            string arguments = Arguments(username, job.AppId, job.DepotId, job.ManifestId, platform, SteamCmd.ArgumentQuote).Replace("%", "%%");
            string safeTitle = Regex.Replace(title, @"[%&|<>^""()]", "_");
            // The first step takes the start mark (SteamUploadWatcher.StartedMarkOf); a window that does not get it ends.
            return "@echo off\r\n" +
                   "mkdir \"%~dpn0.started\" 2>nul || exit /b 0\r\n" +
                   $"title SteamCMD download - {safeTitle}\r\n" +
                   $"cd /d \"{steamCmd.Folder.Replace("%", "%%")}\"\r\n" +
                   $"echo Downloading {safeTitle} from Steam. If SteamCMD asks for a password or a Steam Guard code, type it here.\r\n" +
                   "echo.\r\n" +
                   $".\\{SteamCmd.ExeName} {arguments}\r\n" +
                   "set RESULT=%ERRORLEVEL%\r\n" +
                   "> \"%~dpn0.done\" echo %RESULT%\r\n" +
                   "if /i not \"%~1\"==\"auto\" (\r\n" +
                   "    echo.\r\n" +
                   "    echo SteamCMD has finished. Its full log is logs\\console_log.txt in its folder.\r\n" +
                   "    pause\r\n" +
                   ")\r\n" +
                   "exit /b %RESULT%\r\n";
        }

        private static string MacScript(string title, SteamCmd.Location steamCmd, string username, Job job, DepotPlatform platform)
        {
            string safeTitle = Regex.Replace(title, @"[\x00-\x1f\x7f]", "_");
            string arguments = Arguments(username, job.AppId, job.DepotId, job.ManifestId, platform, SteamCmd.ShellQuote);
            string done = SteamCmd.ShellQuote(job.DoneFile);
            string pending = SteamCmd.ShellQuote(job.DoneFile + ".tmp");
            string started = SteamCmd.ShellQuote(job.StartedMark);
            return "#!/bin/bash\n" +
                   $"mkdir {started} 2>/dev/null || exit 0\n" +
                   $"printf '\\033]0;%s\\007' {SteamCmd.ShellQuote("SteamCMD download - " + safeTitle)}\n" +
                   $"cd {SteamCmd.ShellQuote(steamCmd.Folder)} || {{ echo 1 > {pending}; mv -f {pending} {done}; exit 1; }}\n" +
                   $"echo {SteamCmd.ShellQuote($"Downloading {safeTitle} from Steam. If SteamCMD asks for a password or a Steam Guard code, type it here.")}\n" +
                   $"{SteamCmd.ShellQuote(steamCmd.SteamCmdPath)} {arguments}\n" +
                   "RESULT=$?\n" +
                   $"echo \"$RESULT\" > {pending}\n" +
                   $"mv -f {pending} {done}\n" +
                   "echo\n" +
                   "echo 'SteamCMD has finished; Unity shows how the download went. You can close this window.'\n" +
                   "exit $RESULT\n";
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < nextPoll)
            {
                return;
            }

            nextPoll = EditorApplication.timeSinceStartup + PollSeconds;
            string json = SessionState.GetString(SessionKey, string.Empty);
            if (json.Length == 0)
            {
                return;
            }

            Job job = JsonUtility.FromJson<Job>(json);
            if (job == null || job.DepotId == 0)
            {
                SessionState.EraseString(SessionKey);
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            // A domain reload keeps the job but restarts the clock.
            if (job.StartedAt > now)
            {
                job.StartedAt = now;
            }

            bool changed = false;
            if (!job.Ended && File.Exists(job.DoneFile))
            {
                job.Ended = true;
                job.ExitCode = ReadExitCode(job.DoneFile) ?? -1;
                changed = true;
            }

            string log = SteamUploadWatcher.ReadNewLog(job.LogFile, job.LogOffset, job.OtherLogFile, job.OtherLogOffset);
            string progress = Progress(job, LastLine(log), now);
            if (progress != job.Progress)
            {
                job.Progress = progress;
                changed = true;
                DepotDownloadResult current = LastResult;
                if (current is { State: DepotDownloadState.Downloading })
                {
                    current.Progress = progress;
                    Record(current);
                }
            }

            bool running = SteamCmd.IsRunning(job.SteamCmdPath);
            if (running != (job.QuietSince == 0d))
            {
                job.QuietSince = running ? 0d : now;
                changed = true;
            }

            // SteamCMD restarts itself after an update, so the script ending is not the end: it is over when no SteamCMD is left.
            bool started = job.ScriptStartedAt > 0d || string.IsNullOrEmpty(job.StartedMark);
            if (!started && (job.Ended || SteamUploadWatcher.ScriptStarted(job.StartedMark)))
            {
                job.ScriptStartedAt = now;
                started = true;
                changed = true;
            }

            if (!started)
            {
                // The window has not run the script: it gets a second window, as an upload's does (SteamUploadWatcher).
                if (job.ReopenedAt == 0d)
                {
                    if (now - job.StartedAt > SteamUploadWatcher.ReopenSeconds)
                    {
                        if (!File.Exists(job.Script))
                        {
                            NeverStarted(job, false);
                            return;
                        }

                        job.ReopenedAt = now;
                        Reopen(job);
                        changed = true;
                    }
                }
                else if (now - job.ReopenedAt > SteamUploadWatcher.NeverStartedSeconds)
                {
                    if (SteamUploadWatcher.ShutOut(job.StartedMark))
                    {
                        NeverStarted(job, File.Exists(job.Script));
                        return;
                    }

                    job.ScriptStartedAt = now;
                    changed = true;
                }

                if (changed)
                {
                    SessionState.SetString(SessionKey, JsonUtility.ToJson(job));
                }

                return;
            }

            double since = job.ScriptStartedAt > 0d ? job.ScriptStartedAt : job.StartedAt;
            bool gone = !running && job.QuietSince > 0d && now - job.QuietSince >= GoneSeconds;
            if (gone && (job.Ended || now - since > StartupGraceSeconds))
            {
                SessionState.EraseString(SessionKey);
                Finish(job, log);
                return;
            }

            if (changed)
            {
                SessionState.SetString(SessionKey, JsonUtility.ToJson(job));
            }
        }

        /// <summary>Opens a second window on the download's script, which the first one has not run.</summary>
        private static void Reopen(Job job)
        {
            Debug.LogWarning($"[BuildUploader] SteamCMD's window has not run the download's script after {SteamUploadWatcher.ReopenSeconds:0} seconds; opening it again.");
            try
            {
                string note = SteamCmd.OpenInWindow(job.Script, job.SteamCmdFolder, "SteamCMD download", "auto");
                if (note.Length > 0)
                {
                    job.LaunchNote = note;
                }
            }
            catch (Exception exception)
            {
                job.LaunchNote = "The window could not be opened: " + exception.Message;
            }
        }

        /// <summary>Ends a download whose window never ran its script: SteamCMD never ran.</summary>
        private static void NeverStarted(Job job, bool scriptThere)
        {
            SessionState.EraseString(SessionKey);
            TryDelete(job.DoneFile);
            // The script goes before the mark, so a window that opens now finds nothing to run.
            TryDelete(job.Script);
            SteamUploadWatcher.ClearMark(job.StartedMark);
            Fail(job, $"Depot {job.DepotId} ({Version(job)}) was not downloaded. " +
                      SteamUploadWatcher.NeverStartedReason(scriptThere, job.ReopenedAt > 0d, job.LaunchNote, "Nothing was downloaded; start the download again."));
        }

        private static void Finish(Job job, string log)
        {
            TryDelete(job.DoneFile);
            TryDelete(job.Script);
            SteamUploadWatcher.ClearMark(job.StartedMark);
            Match complete = null;
            foreach (Match match in Complete.Matches(log))
            {
                complete = match;
            }

            // Only a download SteamCMD called complete is filed: a half-fetched depot must never go up.
            string content = complete != null ? complete.Groups["path"].Value.Trim() : string.Empty;
            if (complete != null && !Directory.Exists(content) && SteamCmd.IsMac)
            {
                // SteamCMD prints the path with backslashes on macOS too.
                content = content.Replace('\\', '/');
            }

            if (complete != null && !Directory.Exists(content))
            {
                // The path it printed cannot be read back: the files are where SteamCMD always puts them.
                content = ContentFolders(job).FirstOrDefault(folder => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) ?? string.Empty;
            }

            if (content.Length == 0)
            {
                List<string> errors = ErrorLines(log);
                string reason = !job.Ended ? "The SteamCMD window was closed before the download finished."
                    : errors.Count > 0 ? string.Join("\n", errors)
                    : $"SteamCMD ended with code {job.ExitCode} without reporting a finished download.";
                Fail(job, $"Depot {job.DepotId} ({Version(job)}) was not downloaded. {reason}");
                return;
            }

            string destination;
            try
            {
                Directory.CreateDirectory(job.OutputRoot);
                destination = FreeFolder(job.OutputRoot, FolderName(job));
                MoveFolder(content, destination);
                foreach (string folder in ContentFolders(job))
                {
                    TryDelete(folder + MarkerExtension);
                }
                SteamBuildInfo.WriteManifest(destination, new SteamBuildManifest
                {
                    Label = "From Steam",
                    Suffix = "STEAM",
                    ProductName = job.ProductName,
                    AppName = job.AppName,
                    AppId = job.AppId,
                    DepotId = job.DepotId,
                    Platform = job.Platform,
                    Target = job.Target,
                    BuiltAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                    Source = SteamBuildInfo.SteamSource,
                    SteamManifestId = job.ManifestId,
                    SteamBuildId = job.BuildId,
                    SteamBranch = job.Branch,
                    SteamDescription = job.Description,
                    PairVersion = job.PairVersion,
                    PairBuildType = job.PairBuildType,
                    DeleteAfterUpload = job.DeleteAfterUpload
                });
                Unpair(job.OutputRoot, job.AppId, job.DepotId, job.PairVersion, job.PairBuildType, destination);
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Download could not be filed: " + exception);
                Fail(job, $"Depot {job.DepotId} was downloaded to {content}, but could not be moved to the builds folder: {exception.Message}");
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            string release = string.IsNullOrEmpty(job.PairVersion) ? string.Empty : $" It goes up with the {$"v{job.PairVersion} {job.PairBuildType}".Trim()} builds of {job.AppName}.";
            string message = $"Depot {job.DepotId} ({job.Platform}, {Version(job)}) downloaded to {Path.GetFileName(destination)}.{release}" +
                             (job.DeleteAfterUpload ? " It is deleted once that upload has gone up." : string.Empty);
            Debug.Log("[BuildUploader] " + message);
            Record(new DepotDownloadResult
            {
                State = DepotDownloadState.Succeeded, AppId = job.AppId, DepotId = job.DepotId, ManifestId = job.ManifestId, Folder = destination, Message = message
            });
            Finished?.Invoke(message, true);
            if (!Application.isBatchMode)
            {
                EditorApplication.delayCall += () => EditorUtility.DisplayDialog("Download from Steam: done", message, "OK");
            }
        }

        private static void Fail(Job job, string message)
        {
            Debug.LogError("[BuildUploader] " + message);
            Record(new DepotDownloadResult
            {
                State = DepotDownloadState.Failed, AppId = job.AppId, DepotId = job.DepotId, ManifestId = job.ManifestId, Message = message
            });
            Finished?.Invoke(message, false);
            if (Application.isBatchMode)
            {
                return;
            }

            EditorApplication.delayCall += () =>
            {
                if (EditorUtility.DisplayDialog("Download from Steam: failed", message, "Show SteamCMD log", "OK") &&
                    SteamUploadWatcher.NewestLog(job.LogFile, job.OtherLogFile) is { Length: > 0 } shown)
                {
                    EditorUtility.RevealInFinder(shown);
                }
            };
        }

        /// <summary>
        /// One version of a depot goes up with a release: other downloads of the same depot that were fetched for
        /// the same release stop pairing with it. Their folders stay, to be picked again or deleted.
        /// </summary>
        private static void Unpair(string outputRoot, uint appId, uint depotId, string pairVersion, string pairBuildType, string keepPath)
        {
            foreach (SteamBuildInfo other in SteamBuildInfo.Scan(outputRoot))
            {
                if (other is not { IsValid: true, FromSteam: true } || other.AppId != appId || other.DepotId != depotId ||
                    string.Equals(Path.GetFullPath(other.FullPath).TrimEnd('\\', '/'), Path.GetFullPath(keepPath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(other.Manifest.PairVersion ?? string.Empty, pairVersion ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(other.Manifest.PairBuildType ?? string.Empty, pairBuildType ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                SteamBuildManifest manifest = other.Manifest;
                manifest.PairVersion = string.Empty;
                manifest.PairBuildType = string.Empty;
                SteamBuildInfo.WriteManifest(other.FullPath, manifest);
            }
        }

        /// <summary>
        /// SteamCMD downloads a depot into one folder per depot and leaves files it finds there. What an earlier
        /// download of another version left behind must not end up in this one: the tool's own leftover is deleted,
        /// and files it did not put there are set aside under another name. A leftover of the same version stays,
        /// so a download that was cancelled picks up where it stopped.
        /// </summary>
        private static void PrepareContent(Job job)
        {
            bool first = true;
            foreach (string folder in ContentFolders(job))
            {
                string marker = folder + MarkerExtension;
                bool holdsFiles = Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
                string was = File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
                if (holdsFiles && was != job.ManifestId)
                {
                    if (was != null)
                    {
                        Directory.Delete(folder, true);
                    }
                    else
                    {
                        string parent = Path.GetDirectoryName(folder) ?? string.Empty;
                        Directory.Move(folder, FreeFolder(parent, Path.GetFileName(folder) + " set aside " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)));
                    }
                }

                if (first || Directory.Exists(Path.GetDirectoryName(folder)))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(folder) ?? string.Empty);
                    File.WriteAllText(marker, job.ManifestId);
                }

                first = false;
            }
        }

        /// <summary>Where SteamCMD puts a depot it downloads: steamapps/content in its own folder, or in its data folder on macOS.</summary>
        private static IEnumerable<string> ContentFolders(Job job)
        {
            string tail = Path.Combine("steamapps", "content", "app_" + job.AppId.ToString(CultureInfo.InvariantCulture), "depot_" + job.DepotId.ToString(CultureInfo.InvariantCulture));
            return new[] { job.SteamCmdFolder, job.DataFolder }.Where(folder => !string.IsNullOrEmpty(folder)).Distinct().Select(folder => Path.Combine(folder, tail));
        }

        private static string FolderName(Job job)
        {
            string product = job.ProductName.Length > 0 ? job.ProductName : job.AppName;
            string name = $"{product} {job.Platform} from Steam {(job.BuildId.Length > 0 ? "build " + job.BuildId : "version " + job.ManifestId)}";
            return UnsafeName.Replace(name, "_").Trim().TrimEnd('.');
        }

        private static string FreeFolder(string root, string name)
        {
            string folder = Path.Combine(root, name);
            for (int i = 2; Directory.Exists(folder) || File.Exists(folder); i++)
            {
                folder = Path.Combine(root, $"{name} ({i})");
            }

            return folder;
        }

        /// <summary>Moves a folder; across drives, where a move is not possible, copies it and deletes the original.</summary>
        private static void MoveFolder(string from, string to)
        {
            if (SameDrive(from, to))
            {
                Directory.Move(from, to);
                return;
            }

            string[] files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
            Directory.CreateDirectory(to);
            for (int i = 0; i < files.Length; i++)
            {
                if (i % 50 == 0)
                {
                    EditorUtility.DisplayProgressBar("Download from Steam", "Moving the files to the builds folder", (float)i / Math.Max(1, files.Length));
                }

                string target = Path.Combine(to, files[i].Substring(from.Length).TrimStart('\\', '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? to);
                File.Copy(files[i], target, true);
            }

            foreach (string directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(to, directory.Substring(from.Length).TrimStart('\\', '/')));
            }

            Directory.Delete(from, true);
        }

        /// <summary>SteamCMD's last line, and how much of the depot is on disk so far.</summary>
        private static string Progress(Job job, string lastLine, double now)
        {
            const string Separator = "  ·  ";
            int cut = job.Progress.LastIndexOf(Separator, StringComparison.Ordinal);
            string sizeSoFar = cut >= 0 ? job.Progress.Substring(cut + Separator.Length) : string.Empty;
            if (now >= nextMeasure || now < nextMeasure - 120d)
            {
                long bytes = Measure(job, out bool whole);
                // A folder too big to count in a blink is counted less often.
                measureEvery = whole ? 3d : Math.Min(60d, measureEvery * 2d);
                nextMeasure = now + measureEvery;
                if (whole)
                {
                    sizeSoFar = bytes <= 0 ? string.Empty
                        : job.Bytes > 0 ? $"{ByteSize.FormatDecimal(bytes)} of {ByteSize.FormatDecimal(job.Bytes)} on disk ({Math.Min(100, bytes * 100 / job.Bytes)}%)"
                        : $"{ByteSize.FormatDecimal(bytes)} on disk so far";
                }
            }

            return sizeSoFar.Length > 0 ? (lastLine.Length > 0 ? lastLine + Separator : string.Empty) + sizeSoFar : lastLine;
        }

        /// <summary>The size of what SteamCMD has fetched so far; <paramref name="whole"/> is false when counting took too long and was cut short.</summary>
        private static long Measure(Job job, out bool whole)
        {
            whole = true;
            long bytes = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                foreach (string folder in ContentFolders(job).Where(Directory.Exists))
                {
                    foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                    {
                        bytes += file.Length;
                        if (watch.Elapsed.TotalSeconds > MeasureBudgetSeconds)
                        {
                            whole = false;
                            return bytes;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // SteamCMD is writing there: a file that vanished mid-count only makes this reading unsure.
                whole = false;
            }

            return bytes;
        }

        private static void Record(DepotDownloadResult result)
        {
            result.At = DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
            SessionState.SetString(ResultKey, JsonUtility.ToJson(result));
        }

        private static string LastLine(string log)
        {
            string[] lines = (log ?? string.Empty).Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = Timestamp.Replace(lines[i].Trim(), string.Empty).Trim();
                if (line.Length > 1)
                {
                    return line.Length > 160 ? line.Substring(0, 160) : line;
                }
            }

            return string.Empty;
        }

        private static List<string> ErrorLines(string log)
        {
            var errors = new List<string>();
            foreach (string raw in (log ?? string.Empty).Split('\n'))
            {
                string line = Timestamp.Replace(raw.Trim(), string.Empty).Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("Invalid Password", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("No subscription", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("not available", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0)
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
                return int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) ? code : (int?)null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // A leftover script or exit-code file is harmless.
            }
        }
    }
}
