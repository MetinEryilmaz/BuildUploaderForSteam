using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;
#if NET_STANDARD || NET_STANDARD_2_0 || NET_STANDARD_2_1
using System.IO.Compression;
#endif

namespace BuildUploader
{
    /// <summary>
    /// The SteamCMD uploads run on. The tool keeps its own in <c>SteamCMD~</c> inside its package folder: Unity
    /// skips folders ending in ~, so SteamCMD's files are never imported into the project or built into a game,
    /// and a .gitignore there keeps them, and the login SteamCMD saves, out of version control. It is downloaded
    /// from Valve on request; SteamCMD updates itself every time it runs, so nothing here updates it.
    /// It is logged in once in its own window, where the password and Steam Guard code are typed; nothing here
    /// ever sees a password. On Windows that window is a console running a batch file; on macOS it is a Terminal
    /// window running a .command script.
    /// </summary>
    public static class SteamCmd
    {
        /// <summary>Valve's own download of SteamCMD for Windows.</summary>
        public const string WindowsDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

        /// <summary>Valve's own download of SteamCMD for macOS.</summary>
        public const string MacDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_osx.tar.gz";

        /// <summary>The tool's SteamCMD folder, inside the package folder. Unity does not import folders ending in ~.</summary>
        public const string BuiltInFolderName = "SteamCMD~";

        public const string UnsupportedHostMessage =
            "Uploading runs SteamCMD in a console window the tool opens, which it does on Windows and macOS. Building works on every platform.";

        /// <summary>The editor runs on macOS: SteamCMD is steamcmd.sh, run in Terminal.</summary>
        public static bool IsMac => Application.platform == RuntimePlatform.OSXEditor;

        /// <summary>Valve's SteamCMD download for this editor's platform.</summary>
        public static string DownloadUrl => IsMac ? MacDownloadUrl : WindowsDownloadUrl;

        /// <summary>What starts SteamCMD: steamcmd.exe on Windows, steamcmd.sh on macOS.</summary>
        public static string ExeName => IsMac ? "steamcmd.sh" : "steamcmd.exe";

        /// <summary>The Steamworks SDK's tools/ContentBuilder folder that holds this platform's SteamCMD.</summary>
        public static string SdkBuilderFolderName => IsMac ? "builder_osx" : "builder";

        /// <summary>Scripts SteamCMD runs from: batch files on Windows, .command files (opened by Terminal) on macOS.</summary>
        internal static string ScriptExtension => IsMac ? ".command" : ".bat";

        private static string ArchiveName => IsMac ? "steamcmd_osx.tar.gz" : "steamcmd.zip";

        private static readonly Regex UsernamePattern = new(@"^[A-Za-z0-9_.@\-]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex VersionPattern = new(@"""version""\s+""(\d+)""", RegexOptions.CultureInvariant);

        private static string builtInFolder;
        private static string installFolder;

        /// <summary>The machine-wide switch (EditorPrefs) for one SteamCMD shared by every project. Off unless the user turns it on.</summary>
        private const string SharedKey = "SteamBuildUploader.ShareSteamCmd";
        private static readonly Dictionary<string, (DateTime Written, string User, LoginState State)> LoginCache = new();

        // A download in progress.
        private static UnityWebRequest request;
        private static UnityWebRequestAsyncOperation operation;
        private static string archivePath;
        private static int progressId = -1;

        public enum LoginState
        {
            Unknown,
            Saved,
            NotSaved
        }

        /// <summary>Where SteamCMD is and whether uploads can use it.</summary>
        public sealed class Location
        {
            public bool Success;
            public string Message = string.Empty;

            /// <summary>The folder holding steamcmd.exe (steamcmd.sh on macOS).</summary>
            public string Folder = string.Empty;

            public string SteamCmdPath = string.Empty;

            /// <summary>The tool's own SteamCMD (in its package folder, or the shared one) rather than one the user pointed at.</summary>
            public bool BuiltIn;

            /// <summary>The SteamCMD every project on this machine shares, with one login.</summary>
            public bool Shared;

            public bool Installed => SteamCmdPath.Length > 0 && File.Exists(SteamCmdPath);

            /// <summary>
            /// Where SteamCMD keeps its login (config/config.vdf). On Windows that is its own folder. On macOS it is
            /// ~/Library/Application Support/Steam, which it shares with the Steam app, unless SteamCMD made a config
            /// folder of its own.
            /// </summary>
            public string DataFolder => Folder.Length == 0 || !IsMac || Directory.Exists(Path.Combine(Folder, "config")) ? Folder : MacDataFolder;

            /// <summary>
            /// Every folder SteamCMD may keep its login and log in: its own, and on macOS also
            /// ~/Library/Application Support/Steam. On a Mac it logs beside steamcmd.sh and keeps its login in the
            /// other, so the login is looked for in both.
            /// </summary>
            internal IEnumerable<string> DataFolders
            {
                get
                {
                    if (Folder.Length == 0)
                    {
                        yield break;
                    }

                    yield return Folder;
                    if (IsMac && !string.Equals(Path.GetFullPath(Folder).TrimEnd('/'), Path.GetFullPath(MacDataFolder).TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    {
                        yield return MacDataFolder;
                    }
                }
            }

            /// <summary>
            /// SteamCMD's own log of everything it printed; uploads and downloads are read back from it. It is beside
            /// steamcmd, on macOS too: the console_log.txt in ~/Library/Application Support/Steam is the Steam app's.
            /// </summary>
            public string LogPath => Folder.Length == 0 ? string.Empty : Path.Combine(Folder, "logs", "console_log.txt");

            /// <summary>On macOS, the log in SteamCMD's other folder, read only when <see cref="LogPath"/> stays empty; empty elsewhere.</summary>
            public string OtherLogPath
            {
                get
                {
                    string log = LogPath;
                    return DataFolders.Select(folder => Path.Combine(folder, "logs", "console_log.txt"))
                        .FirstOrDefault(other => !string.Equals(other, log, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                }
            }
        }

        /// <summary>Where SteamCMD on macOS keeps its login and logs.</summary>
        private static string MacDataFolder
        {
            get
            {
                string home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrEmpty(home))
                {
                    home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                }

                return Path.Combine(home ?? string.Empty, "Library", "Application Support", "Steam");
            }
        }

        /// <summary>
        /// For messages that say no login is saved. On macOS SteamCMD shares its settings file with the Steam app,
        /// and a login SteamCMD saved has been seen gone after the Steam app was opened. Empty on other systems.
        /// </summary>
        public static string LoginClearedHint => IsMac
            ? " If the Steam app was opened since the last upload, it may have cleared SteamCMD's saved login: on a Mac the two share one settings file."
            : string.Empty;

        /// <summary>Says how an install ended: whether SteamCMD is ready, and a line for the user.</summary>
        public static event Action<bool, string> SetupFinished;

        public static bool IsSupportedHost => Application.platform == RuntimePlatform.WindowsEditor || IsMac;

        /// <summary>SteamCMD is being downloaded.</summary>
        public static bool IsBusy => request != null;

        /// <summary>What the install is doing, for a progress line.</summary>
        public static string BusyText => request != null ? "Downloading SteamCMD from Valve" : string.Empty;

        /// <summary>0 to 1, or -1 when nothing is downloading.</summary>
        public static float BusyProgress => request != null ? request.downloadProgress : -1f;

        /// <summary>
        /// The tool's own SteamCMD folder: <c>SteamCMD~</c> in the package folder, or, when the package sits
        /// where it cannot be written to (installed from a registry or git), <c>UserSettings/SteamBuildUploader/SteamCMD</c>.
        /// </summary>
        public static string BuiltInFolder => builtInFolder ??= FindBuiltInFolder();

        /// <summary>
        /// The SteamCMD folder every project on this machine shares when sharing is on: in the user's local app
        /// data on Windows, in ~/Library/Application Support on macOS. Outside every project, so no project carries it.
        /// </summary>
        public static string SharedFolder
        {
            get
            {
                string root = IsMac
                    ? Path.GetDirectoryName(MacDataFolder) ?? string.Empty
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(root, "BuildUploader", "SteamCMD");
            }
        }

        /// <summary>Every project on this machine uses the shared SteamCMD, unless it picks its own. Off by default.</summary>
        public static bool Shared => EditorPrefs.GetBool(SharedKey, false);

        /// <summary>The SteamCMD folder the tool looks after: the shared one when sharing is on, otherwise its own in the package.</summary>
        public static string ToolFolder => Shared ? SharedFolder : BuiltInFolder;

        /// <summary>
        /// Turns sharing on or off for every project on this machine. Turning it on moves this project's SteamCMD,
        /// with its saved login, to <see cref="SharedFolder"/> when nothing is there yet, so nobody logs in again.
        /// Turning it off leaves the shared SteamCMD where it is: each project goes back to its own.
        /// </summary>
        public static bool SetShared(bool share, out string message)
        {
            if (IsBusy)
            {
                message = "SteamCMD is being downloaded: wait until it is done.";
                return false;
            }

            string shared = Path.Combine(SharedFolder, ExeName);
            if (!share)
            {
                EditorPrefs.SetBool(SharedKey, false);
                LoginCache.Clear();
                message = File.Exists(Path.Combine(BuiltInFolder, ExeName))
                    ? "Each project uses its own SteamCMD again."
                    : "Each project uses its own SteamCMD again. This one has none yet: install SteamCMD, then log in once.";
                return true;
            }

            string own = Path.Combine(BuiltInFolder, ExeName);
            bool moved = false;
            if (!File.Exists(shared) && File.Exists(own))
            {
                if (IsRunning(own))
                {
                    message = "SteamCMD is running: wait until it is done, then share it.";
                    return false;
                }

                try
                {
                    MoveFolder(BuiltInFolder, SharedFolder);
                    moved = true;
                }
                catch (Exception exception)
                {
                    message = $"SteamCMD could not be moved to {SharedFolder}: {exception.Message}";
                    return false;
                }
            }

            EditorPrefs.SetBool(SharedKey, true);
            LoginCache.Clear();
            message = moved ? $"Moved this project's SteamCMD, with its login, to {SharedFolder}. Every project on this machine uses it now."
                : File.Exists(shared) ? $"Using the shared SteamCMD in {SharedFolder}, with its login, for every project on this machine."
                : $"Every project on this machine will use the SteamCMD in {SharedFolder}. Install SteamCMD to put it there, then log in once.";
            return true;
        }

        /// <summary>Moves a folder: a rename on the same drive, otherwise a copy and a delete.</summary>
        private static void MoveFolder(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to) ?? to);
            if (Directory.Exists(to) && Directory.GetFileSystemEntries(to).Length == 0)
            {
                Directory.Delete(to);
            }

            if (!Directory.Exists(to))
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (IOException)
                {
                    // Another drive: copy instead.
                }
            }

            CopyFolder(from, to);
            Directory.Delete(from, true);
        }

        private static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
            }

            foreach (string folder in Directory.GetDirectories(from))
            {
                CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
            }
        }

        public static bool IsValidUsername(string username) => !string.IsNullOrEmpty(username) && UsernamePattern.IsMatch(username.Trim());

        /// <summary>The SteamCMD in use: the user's own if they set one, otherwise the tool's.</summary>
        public static Location Find()
        {
            var location = new Location();
            string custom = SteamBuildUserSettings.instance.SteamCmdFolder;
            if (custom.Length > 0)
            {
                string folder = SteamBuildConfig.ResolveProjectPath(custom);
                // The Steamworks SDK's ContentBuilder keeps each platform's SteamCMD in a builder folder of its own.
                if (!File.Exists(Path.Combine(folder, ExeName)) && File.Exists(Path.Combine(folder, SdkBuilderFolderName, ExeName)))
                {
                    folder = Path.Combine(folder, SdkBuilderFolderName);
                }

                location.Folder = folder;
            }
            else
            {
                location.Shared = Shared;
                location.Folder = location.Shared ? SharedFolder : BuiltInFolder;
                location.BuiltIn = true;
            }

            location.SteamCmdPath = Path.Combine(location.Folder, ExeName);
            if (!IsSupportedHost)
            {
                location.Message = UnsupportedHostMessage;
            }
            else if (!location.Installed)
            {
                location.Message = location.BuiltIn
                    ? "SteamCMD is not installed yet. Press \"Install SteamCMD\" on the Settings tab to download it from Valve."
                    : ExeName + " is not in " + location.Folder;
            }
            else
            {
                location.Success = true;
            }

            return location;
        }

        /// <summary>SteamCMD's version and the time Valve built it, read from its package manifest; null when unknown.</summary>
        public static (string Version, DateTime? Built) VersionOf(Location location)
        {
            try
            {
                // The download leaves a manifest per platform and only the one in use is updated: take the newest.
                // On macOS the manifests may sit in SteamCMD's data folder rather than beside steamcmd.sh.
                long newest = -1;
                foreach (string folder in new[] { location.Folder, location.DataFolder })
                {
                    string packages = Path.Combine(folder, "package");
                    if (folder.Length == 0 || !Directory.Exists(packages))
                    {
                        continue;
                    }

                    foreach (string manifest in Directory.GetFiles(packages, "steam_cmd_*.manifest"))
                    {
                        Match match = VersionPattern.Match(File.ReadAllText(manifest));
                        if (match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long version) && version > newest)
                        {
                            newest = version;
                        }
                    }
                }

                if (newest >= 0)
                {
                    // Valve's SteamCMD versions are the Unix time of the build.
                    DateTime? built = newest > 1_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(newest).LocalDateTime : null;
                    return (newest.ToString(CultureInfo.InvariantCulture), built);
                }
            }
            catch (Exception)
            {
                // Unknown is fine.
            }

            return (null, null);
        }

        /// <summary>One line describing the installed SteamCMD: where it is and which version.</summary>
        public static string Describe(Location location)
        {
            if (!location.Installed)
            {
                return location.Message;
            }

            (string version, DateTime? built) = VersionOf(location);
            string where = location.BuiltIn ? "the tool's own" : "yours";
            return version == null
                ? $"Installed ({where}); it updates itself the first time it runs."
                : $"Version {version}, from {built?.ToString("yyyy-MM-dd") ?? "an unknown date"} ({where}).";
        }

        /// <summary>
        /// Downloads SteamCMD from Valve into the tool's own folder. It brings itself up to date the first time it
        /// runs (the login). Runs in the background; <see cref="SetupFinished"/> says how it went.
        /// </summary>
        public static bool Install(out string message)
        {
            if (!IsSupportedHost)
            {
                message = UnsupportedHostMessage;
                return false;
            }

            if (IsBusy)
            {
                message = "SteamCMD is already being downloaded.";
                return false;
            }

            string folder = installFolder = ToolFolder;
            try
            {
                Directory.CreateDirectory(folder);
                if (!Shared)
                {
                    WriteGitIgnore(folder);
                }
            }
            catch (Exception exception)
            {
                message = "SteamCMD could not be installed in " + folder + ": " + exception.Message;
                return false;
            }

            archivePath = Path.Combine(Path.GetTempPath(), "steamcmd_" + Guid.NewGuid().ToString("N") + (IsMac ? ".tar.gz" : ".zip"));
            request = new UnityWebRequest(DownloadUrl, UnityWebRequest.kHttpVerbGET, new DownloadHandlerFile(archivePath) { removeFileOnAbort = true }, null);
            operation = request.SendWebRequest();
            StartProgress("Install SteamCMD", $"Downloading {ArchiveName} from Valve");
            EditorApplication.update += PollDownload;
            AssemblyReloadEvents.beforeAssemblyReload += AbortDownload;
            message = "Downloading SteamCMD from Valve into " + folder;
            return true;
        }

        /// <summary>
        /// Uses a SteamCMD the user already has instead of the tool's: a folder holding steamcmd.exe (steamcmd.sh on
        /// macOS), or the Steamworks SDK's tools/ContentBuilder. Empty goes back to the tool's own.
        /// </summary>
        public static bool UseOwn(string folder, out string message)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                SteamBuildUserSettings.instance.SteamCmdFolder = string.Empty;
                message = "Using the tool's own SteamCMD.";
                return true;
            }

            string full = SteamBuildConfig.ResolveProjectPath(folder);
            if (!File.Exists(Path.Combine(full, ExeName)) && !File.Exists(Path.Combine(full, SdkBuilderFolderName, ExeName)))
            {
                message = $"No {ExeName} in {full} or its {SdkBuilderFolderName} folder.";
                return false;
            }

            SteamBuildUserSettings.instance.SteamCmdFolder = SteamBuildConfig.ToProjectRelative(full);
            message = "Using the SteamCMD in " + full;
            return true;
        }

        /// <summary>
        /// Opens SteamCMD in its own window to log <paramref name="username"/> in, where the password and Steam
        /// Guard code are typed. SteamCMD keeps the login, so uploads after it do not ask again.
        /// </summary>
        public static bool OpenLogin(Location location, string username, out string message)
        {
            if (!location.Success)
            {
                message = location.Message;
                return false;
            }

            if (!IsValidUsername(username))
            {
                message = "Set the Steam account name first: letters, digits, _ . @ or -.";
                return false;
            }

            if (IsBusy || IsRunning(location.SteamCmdPath))
            {
                message = "SteamCMD is already running from this folder; wait for it to finish.";
                return false;
            }

            try
            {
                string script = Path.Combine(location.Folder, "steam_login" + ScriptExtension);
                string user = username.Trim();
                File.WriteAllText(script, IsMac ? MacLoginScript(location, user) : WindowsLoginScript(user), new UTF8Encoding(false));
                OpenInWindow(script, location.Folder, "SteamCMD login", null);
            }
            catch (Exception exception)
            {
                message = "SteamCMD could not be opened: " + exception.Message;
                return false;
            }

            LoginCache.Clear();
            message = $"SteamCMD opened to log {username.Trim()} in{(IsMac ? " in Terminal" : string.Empty)}. Type the password and Steam Guard code there.";
            return true;
        }

        private static string WindowsLoginScript(string user) =>
            "@echo off\r\n" +
            $"title SteamCMD login - {user}\r\n" +
            "cd /d \"%~dp0\"\r\n" +
            "echo Log in once here. SteamCMD keeps the login, so uploads from Unity do not ask again.\r\n" +
            "echo.\r\n" +
            // ".\" runs the one in this folder even where NoDefaultCurrentDirectoryInExePath is set, which
            // stops cmd from looking in the current folder for a bare name.
            $".\\{ExeName} +login {user} +quit\r\n" +
            "echo.\r\n" +
            "echo SteamCMD has finished. You can close this window.\r\n" +
            "pause\r\n";

        /// <summary>
        /// steamcmd.sh is started by its full path, so <see cref="SteamUploadWatcher"/> can tell it is running from
        /// this folder. Terminal may close the window when the script ends, so it waits for a key first.
        /// </summary>
        private static string MacLoginScript(Location location, string user) =>
            "#!/bin/bash\n" +
            $"printf '\\033]0;%s\\007' {ShellQuote("SteamCMD login - " + user)}\n" +
            $"cd {ShellQuote(location.Folder)} || exit 1\n" +
            "echo 'Log in once here. SteamCMD keeps the login, so uploads from Unity do not ask again.'\n" +
            "echo\n" +
            $"{ShellQuote(location.SteamCmdPath)} +login {ShellQuote(user)} +quit\n" +
            "echo\n" +
            "echo 'SteamCMD has finished.'\n" +
            "read -n 1 -s -r -p 'Press any key to close this window.'\n" +
            "echo\n";

        /// <summary>A value for a bash script, in single quotes: nothing in it is expanded.</summary>
        internal static string ShellQuote(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";

        /// <summary>
        /// Whether this SteamCMD keeps a login for <paramref name="username"/>, read from its config/config.vdf:
        /// a token under ConnectCache and the account under Accounts. Values are never read out.
        /// </summary>
        public static LoginState SavedLogin(Location location, string username)
        {
            if (location == null || !location.Installed)
            {
                return LoginState.Unknown;
            }

            string user = (username ?? string.Empty).Trim();
            bool unknown = false;
            foreach (string folder in location.DataFolders)
            {
                LoginState state = SavedLoginIn(Path.Combine(folder, "config", "config.vdf"), user);
                if (state == LoginState.Saved)
                {
                    return LoginState.Saved;
                }

                unknown |= state == LoginState.Unknown;
            }

            return unknown ? LoginState.Unknown : LoginState.NotSaved;
        }

        private static LoginState SavedLoginIn(string path, string user)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return LoginState.NotSaved;
                }

                DateTime written = File.GetLastWriteTimeUtc(path);
                if (LoginCache.TryGetValue(path, out (DateTime Written, string User, LoginState State) cached) && cached.Written == written && cached.User == user)
                {
                    return cached.State;
                }

                LoginState state = HasLogin(File.ReadAllText(path), user) ? LoginState.Saved : LoginState.NotSaved;
                LoginCache[path] = (written, user, state);
                return state;
            }
            catch (Exception)
            {
                return LoginState.Unknown;
            }
        }

        /// <summary>
        /// Whether a config.vdf holds a login token and the account. On macOS the file is shared with the Steam app,
        /// which writes sections of its own: every section with the name counts, and names match in any case, as
        /// they do for Steam.
        /// </summary>
        internal static bool HasLogin(string vdf, string user)
        {
            bool hasToken = Blocks(vdf, "ConnectCache").Any(block => block.IndexOf('"') >= 0);
            bool hasAccount = string.IsNullOrEmpty(user) ||
                              Blocks(vdf, "Accounts").Any(block => block.IndexOf("\"" + user + "\"", StringComparison.OrdinalIgnoreCase) >= 0);
            return hasToken && hasAccount;
        }

        /// <summary>
        /// Runs a script in a console window of its own. A process started straight from the editor gets a
        /// console no one can see, so SteamCMD's prompts would be hidden. On Windows <c>start</c> always opens a
        /// console for the batch file; on macOS Terminal opens the .command file in a new window, which passes it
        /// no arguments.
        /// </summary>
        /// <returns>
        /// Empty, or what Windows said when it could not start the window. A window that opens and then does not
        /// run the script says nothing here: the script's start mark tells (see SteamUploadWatcher.StartedMarkOf).
        /// </returns>
        internal static string OpenInWindow(string scriptPath, string workingDirectory, string title, string argument)
        {
            if (IsMac)
            {
                // Terminal only runs a .command file that is executable.
                RunTool("/bin/chmod", "755 " + ArgumentQuote(scriptPath));
                RunTool("/usr/bin/open", "-a Terminal " + ArgumentQuote(scriptPath));
                return string.Empty;
            }

            string tail = string.IsNullOrEmpty(argument) ? string.Empty : " " + argument;
            using (Process launcher = Process.Start(new ProcessStartInfo
                   {
                       FileName = "cmd.exe",
                       Arguments = $"/c start \"{title}\" cmd /c \"\"{scriptPath}\"{tail}\"",
                       WorkingDirectory = workingDirectory,
                       UseShellExecute = false,
                       CreateNoWindow = true
                   }))
            {
                // "start" returns once the window's process exists, a few hundredths of a second. Its exit code is
                // the only word there is on a window that could not be made.
                if (launcher != null && launcher.WaitForExit(LauncherWaitMs) && launcher.ExitCode != 0)
                {
                    string problem = $"Windows could not open the console window (cmd.exe ended with code {launcher.ExitCode}).";
                    Debug.LogWarning("[BuildUploader] " + problem);
                    return problem;
                }
            }

            return string.Empty;
        }

        /// <summary>How long to wait for the short-lived cmd.exe that opens a console window.</summary>
        private const int LauncherWaitMs = 3000;

        internal static bool IsRunning(string steamCmdPath) => SteamUploadWatcher.IsSteamCmdRunning(steamCmdPath);

        /// <summary>One argument for <see cref="ProcessStartInfo.Arguments"/>, quoted so spaces stay in it.</summary>
        internal static string ArgumentQuote(string value) => "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";

        /// <summary>Runs a command-line tool, waits for it, and throws when it fails. Returns what it printed.</summary>
        internal static string RunTool(string file, string arguments, int timeoutMs = 60000)
        {
            int code = RunTool(file, arguments, timeoutMs, out string output, out string error);
            if (code != 0)
            {
                throw new IOException($"{Path.GetFileName(file)} exited with code {code}{(error.Length > 0 ? ": " + error : string.Empty)}");
            }

            return output;
        }

        /// <summary>
        /// Runs a command-line tool and waits for it; returns its exit code. Throws only when it cannot be started
        /// or does not finish in time.
        /// </summary>
        internal static int RunTool(string file, string arguments, int timeoutMs, out string output, out string errorText)
        {
            using (Process process = Process.Start(new ProcessStartInfo
                   {
                       FileName = file,
                       Arguments = arguments,
                       UseShellExecute = false,
                       CreateNoWindow = true,
                       RedirectStandardOutput = true,
                       RedirectStandardError = true
                   }))
            {
                if (process == null)
                {
                    throw new IOException(Path.GetFileName(file) + " could not be started.");
                }

                // Read both streams to the end so a chatty tool never blocks on a full pipe.
                var error = new StringBuilder();
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data != null)
                    {
                        error.AppendLine(e.Data);
                    }
                };
                process.BeginErrorReadLine();
                output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(timeoutMs))
                {
                    throw new IOException(Path.GetFileName(file) + " did not finish in time.");
                }

                // The timed wait can return before the error stream is drained; this one waits for it.
                process.WaitForExit();
                errorText = error.ToString().Trim();
                return process.ExitCode;
            }
        }

        private static string FindBuiltInFolder()
        {
            string fallback = Path.Combine(SteamBuildConfig.ProjectFolder, "UserSettings", "SteamBuildUploader", "SteamCMD");
            string asmdef = PackageFiles.AssemblyDefinition;
            if (!string.IsNullOrEmpty(asmdef))
            {
                // The package folder holds the Editor folder holding the assembly definition.
                string packageFolder = Path.GetDirectoryName(Path.GetDirectoryName(asmdef));
                if (asmdef.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asmdef);
                    bool writable = package != null && (package.source == UnityEditor.PackageManager.PackageSource.Embedded ||
                                                         package.source == UnityEditor.PackageManager.PackageSource.Local);
                    if (!writable)
                    {
                        return fallback;
                    }

                    string inside = asmdef.Substring(("Packages/" + package.name).Length).TrimStart('/');
                    packageFolder = Path.GetDirectoryName(Path.GetDirectoryName(Path.Combine(package.resolvedPath, inside)));
                }

                return Path.Combine(Path.GetFullPath(packageFolder ?? string.Empty), BuiltInFolderName);
            }

            return fallback;
        }

        private static void WriteGitIgnore(string folder)
        {
            string path = Path.Combine(folder, ".gitignore");
            if (!File.Exists(path))
            {
                File.WriteAllText(path,
                    "# SteamCMD and the Steam login it keeps (config/config.vdf). Never commit or share this folder.\n*\n",
                    new UTF8Encoding(false));
            }
        }

        private static void PollDownload()
        {
            if (request == null)
            {
                EditorApplication.update -= PollDownload;
                return;
            }

            ReportProgress(request.downloadProgress, $"Downloading {ArchiveName} from Valve");
            if (!operation.isDone)
            {
                return;
            }

            EditorApplication.update -= PollDownload;
            AssemblyReloadEvents.beforeAssemblyReload -= AbortDownload;
            bool downloaded = request.result == UnityWebRequest.Result.Success;
            string error = request.error;
            request.Dispose();
            request = null;
            operation = null;

            if (!downloaded)
            {
                TryDelete(archivePath);
                Finish(false, "SteamCMD did not download: " + (string.IsNullOrEmpty(error) ? "cancelled." : error));
                return;
            }

            string folder = installFolder ?? ToolFolder;
            try
            {
                Extract(archivePath, folder);
            }
            catch (Exception exception)
            {
                TryDelete(archivePath);
                Finish(false, "SteamCMD downloaded but could not be unpacked: " + exception.Message);
                return;
            }

            TryDelete(archivePath);
            SteamBuildUserSettings.instance.SteamCmdFolder = string.Empty;
            Finish(true, "SteamCMD installed. Next: log in once; that first run also brings SteamCMD up to date (about 150 MB).");
        }

        private static void AbortDownload()
        {
            request?.Abort();
            PollDownload();
        }

        private static void StartProgress(string title, string description)
        {
            progressId = Progress.Start(title, description);
            Progress.RegisterCancelCallback(progressId, () =>
            {
                request?.Abort();
                return true;
            });
        }

        private static void ReportProgress(float value, string description)
        {
            if (progressId < 0 || !Progress.Exists(progressId))
            {
                return;
            }

            if (value > 0f)
            {
                Progress.Report(progressId, value, description);
            }
            else
            {
                Progress.SetDescription(progressId, description);
            }
        }

        private static void Finish(bool ready, string message)
        {
            if (progressId >= 0 && Progress.Exists(progressId))
            {
                Progress.Finish(progressId, ready ? Progress.Status.Succeeded : Progress.Status.Failed);
            }

            progressId = -1;
            LoginCache.Clear();
            if (ready)
            {
                Debug.Log("[BuildUploader] " + message);
            }
            else
            {
                Debug.LogWarning("[BuildUploader] " + message);
            }

            SetupFinished?.Invoke(ready, message);
        }

        /// <summary>The text between the braces that follow <c>"name"</c> in a VDF file, or empty.</summary>
        /// <summary>The text inside every <c>"name" { ... }</c> section of a VDF file, wherever it sits.</summary>
        private static IEnumerable<string> Blocks(string vdf, string name)
        {
            string key = "\"" + name + "\"";
            for (int at = vdf.IndexOf(key, StringComparison.OrdinalIgnoreCase); at >= 0; at = vdf.IndexOf(key, at + key.Length, StringComparison.OrdinalIgnoreCase))
            {
                // A section's brace comes right after its name; anything else there makes this a plain value.
                int open = at + key.Length;
                while (open < vdf.Length && char.IsWhiteSpace(vdf[open]))
                {
                    open++;
                }

                if (open >= vdf.Length || vdf[open] != '{')
                {
                    continue;
                }

                int depth = 0;
                for (int i = open; i < vdf.Length; i++)
                {
                    if (vdf[i] == '{')
                    {
                        depth++;
                    }
                    else if (vdf[i] == '}' && --depth == 0)
                    {
                        yield return vdf.Substring(open + 1, i - open - 1);
                        break;
                    }
                }
            }
        }

        private static void Extract(string zip, string destination)
        {
            Directory.CreateDirectory(destination);
            if (IsMac)
            {
                // macOS's tar refuses entries that would land outside the destination, and keeps the files' modes.
                RunTool("/usr/bin/tar", $"-xzf {ArgumentQuote(zip)} -C {ArgumentQuote(destination)}");
                string script = Path.Combine(destination, ExeName);
                if (!File.Exists(script))
                {
                    throw new IOException(ExeName + " was not in the download.");
                }

                // Valve's steps run chmod +x on steamcmd; do it in case the archive lost the flags.
                string binary = Path.Combine(destination, "steamcmd");
                RunTool("/bin/chmod", "+x " + ArgumentQuote(script) + (File.Exists(binary) ? " " + ArgumentQuote(binary) : string.Empty));
                return;
            }

#if NET_STANDARD || NET_STANDARD_2_0 || NET_STANDARD_2_1
            string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            using (FileStream stream = File.OpenRead(zip))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("The archive holds a path outside its folder: " + entry.FullName);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target))
                    {
                        input.CopyTo(output);
                    }
                }
            }
#else
            // The .NET Framework profile has no zip reader without extra references; Windows 10 and later ship tar, which reads zip.
            RunTool("tar.exe", $"-xf {ArgumentQuote(zip)} -C {ArgumentQuote(destination)}");
#endif
            if (!File.Exists(Path.Combine(destination, ExeName)))
            {
                throw new IOException(ExeName + " was not in the download.");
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
                // A temp file; the system clears it.
            }
        }
    }
}
