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
using Debug = UnityEngine.Debug;

namespace BuildUploader
{
    /// <summary>One version of a depot that Steam holds: a manifest, and the Steam build and branches it belongs to when known.</summary>
    [Serializable]
    public sealed class SteamDepotVersion
    {
        public uint AppId;
        public uint DepotId;

        /// <summary>The depot version's manifest ID: what SteamCMD downloads.</summary>
        public string ManifestId = string.Empty;

        /// <summary>The Steam build (BuildID) holding it; empty when only the manifest is known.</summary>
        public string BuildId = string.Empty;

        /// <summary>The branches this version is live on, such as "public" (the default branch); empty when on none or unknown.</summary>
        public List<string> Branches = new();

        /// <summary>The Steam build's description on Steamworks, when known.</summary>
        public string Description = string.Empty;

        /// <summary>When the Steam build was made or the branch last changed, as a round-trip date; empty when unknown.</summary>
        public string At = string.Empty;

        /// <summary>The files' size on disk; 0 when unknown.</summary>
        public long Bytes;

        /// <summary>The compressed download size; 0 when unknown.</summary>
        public long DownloadBytes;

        public string BranchesText => Branches.Count == 0 ? string.Empty : string.Join(", ", Branches.Select(branch => branch == "public" ? "default (public)" : branch));

        public string AtDisplay =>
            DateTime.TryParse(At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime at)
                ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : string.Empty;
    }

    /// <summary>What is known about an app's depot versions on Steam, and how far asking Steam for them is.</summary>
    [Serializable]
    public sealed class SteamDepotListing
    {
        public enum ListingState
        {
            /// <summary>Steam has not been asked in this editor session.</summary>
            None,
            Fetching,
            Ready,
            Failed
        }

        public uint AppId;
        public ListingState State;
        public string Message = string.Empty;

        /// <summary>When Steam answered, as a round-trip date.</summary>
        public string FetchedAt = string.Empty;

        /// <summary>Where the versions come from: "branches" (each branch's current build, from SteamCMD), with "history" added when a build history source answered too.</summary>
        public string Source = string.Empty;

        public List<SteamDepotVersion> Versions = new();

        /// <summary>
        /// The branches Steam's answer names, such as "public" (the default branch). SteamCMD is told only of the
        /// branches the account may see without a password, so a password-protected branch is not among them.
        /// </summary>
        public List<string> Branches = new();

        public IEnumerable<SteamDepotVersion> Of(uint depotId) => Versions.Where(version => version.DepotId == depotId);

        /// <summary>When Steam answered, as a time of day for messages; empty when it has not.</summary>
        public string FetchedAtDisplay =>
            DateTime.TryParse(FetchedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime at)
                ? at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : string.Empty;
    }

    /// <summary>Whether the build a branch has now holds a depot, as far as Steam's last answer says.</summary>
    public enum BranchDepot
    {
        /// <summary>Steam's answer does not say: it was not asked, did not answer, or does not name the branch.</summary>
        Unknown,

        /// <summary>The branch's build holds the depot.</summary>
        Held,

        /// <summary>Steam's answer names the branch and its build has no such depot.</summary>
        NotHeld
    }

    /// <summary>
    /// An extra source of an app's past Steam builds, beyond the build each branch has now. The tool works without
    /// one; a source registers itself in <see cref="SteamDepotVersions.History"/>.
    /// </summary>
    public interface ISteamBuildHistory
    {
        /// <summary>What it is, for messages: such as "Steamworks Web API".</summary>
        string Name { get; }

        /// <summary>Whether it can be asked now; when not, <paramref name="why"/> says what is missing.</summary>
        bool IsReady(out string why);

        /// <summary>One line on how it is set up on this machine, such as where its key is kept. Never the key.</summary>
        string Describe();

        /// <summary>Its card for the Settings tab, where it is set up; <paramref name="report"/> shows a line and whether it is good news.</summary>
        UnityEngine.UIElements.VisualElement SettingsCard(Action<string, bool> report);

        /// <summary>
        /// Asks for the app's last <paramref name="count"/> Steam builds and calls back once, on the main thread,
        /// with the depot versions in them (newest first) or an error.
        /// </summary>
        void Fetch(uint appId, int count, Action<List<SteamDepotVersion>, string> done);
    }

    /// <summary>
    /// Asks Steam which versions of an app's depots it holds, so a platform with no build on this machine can be
    /// downloaded and sent again with another platform's build. SteamCMD answers with the build each branch has now
    /// (<c>app_info_print</c>, with the saved login, in the background with no window); a
    /// <see cref="ISteamBuildHistory"/> adds the app's past builds when one is set up. Nothing is ever changed on Steam.
    /// </summary>
    [InitializeOnLoad]
    public static class SteamDepotVersions
    {
        private const string CacheKey = "BuildUploader.DepotVersions.";
        private const string FetchKey = "BuildUploader.DepotVersions.Fetch";
        private const double PollSeconds = 0.5d;
        private const double TimeoutSeconds = 180d;
        private const double StartupGraceSeconds = 15d;
        private const double GoneSeconds = 3d;
        private const int HistoryCount = 10;

        private static readonly Regex Timestamp = new(@"^\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\]:? ?", RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex ManifestPattern = new(@"^\d{1,20}$", RegexOptions.CultureInvariant);
        private static double nextPoll;

        /// <summary>Apps whose history is being asked for right now. A script reload empties it, and drops the answer with it.</summary>
        private static readonly HashSet<uint> AskingHistory = new();

        /// <summary>Past Steam builds, when a source for them is set up; null without one.</summary>
        public static ISteamBuildHistory History { get; set; }

        /// <summary>An app's listing changed: asked, answered or failed.</summary>
        public static event Action<uint> Changed;

        [Serializable]
        private sealed class Fetch
        {
            public uint AppId;
            public string LogFile = string.Empty;
            public long LogOffset;
            public string OtherLogFile = string.Empty;
            public long OtherLogOffset;
            public string SteamCmdPath = string.Empty;
            public string SteamCmdFolder = string.Empty;
            public string Username = string.Empty;
            public string StartedAt = string.Empty;
            public int Attempt;
            public string QuietSince = string.Empty;
        }

        static SteamDepotVersions()
        {
            EditorApplication.update += Poll;
        }

        public static bool IsFetching => SessionState.GetString(FetchKey, string.Empty).Length > 0;

        /// <summary>A manifest ID or BuildID as Steam writes them: digits only.</summary>
        public static bool IsId(string text) => !string.IsNullOrWhiteSpace(text) && ManifestPattern.IsMatch(text.Trim());

        /// <summary>What is known about the app's depot versions; state None before Steam was asked.</summary>
        public static SteamDepotListing Get(uint appId)
        {
            string json = SessionState.GetString(CacheKey + appId, string.Empty);
            SteamDepotListing listing = json.Length == 0 ? null : JsonUtility.FromJson<SteamDepotListing>(json);
            if (listing is { State: SteamDepotListing.ListingState.Fetching } && !IsFetching && !AskingHistory.Contains(appId))
            {
                // Scripts were reloaded while Steam was being asked: what was known before still holds.
                listing.State = listing.FetchedAt.Length > 0 ? SteamDepotListing.ListingState.Ready : SteamDepotListing.ListingState.None;
                listing.Message = listing.FetchedAt.Length > 0 ? "The build each branch holds now." : string.Empty;
            }

            return listing ?? new SteamDepotListing { AppId = appId };
        }

        /// <summary>
        /// Whether the build <paramref name="branch"/> has now holds the depot, from Steam's last answer in this
        /// editor session. <paramref name="why"/> says why it is unknown, as the end of a sentence.
        /// </summary>
        public static BranchDepot Holds(uint appId, string branch, uint depotId, out string why)
        {
            why = string.Empty;
            string name = (branch ?? string.Empty).Trim();
            SteamDepotListing listing = Get(appId);
            switch (listing.State)
            {
                case SteamDepotListing.ListingState.None:
                    why = "Steam has not been asked since the editor started or the last upload";
                    return BranchDepot.Unknown;
                case SteamDepotListing.ListingState.Fetching:
                    why = "Steam is being asked right now";
                    return BranchDepot.Unknown;
                case SteamDepotListing.ListingState.Failed:
                    why = "asking Steam failed (" + listing.Message.TrimEnd('.') + ")";
                    return BranchDepot.Unknown;
            }

            // Exact names only: Steam may tell "Beta" from "beta", so a name that differs in case is not taken for the same branch.
            bool Same(string other) => string.Equals(other, name, StringComparison.Ordinal);
            if (name.Length > 0 && listing.Of(depotId).Any(version => version.Branches.Any(Same)))
            {
                return BranchDepot.Held;
            }

            if (name.Length > 0 && listing.Branches.Any(Same))
            {
                return BranchDepot.NotHeld;
            }

            string near = listing.Branches.FirstOrDefault(other => string.Equals(other, name, StringComparison.OrdinalIgnoreCase));
            why = near != null
                ? $"Steam's answer names the branch \"{near}\", not \"{name}\""
                : $"Steam's answer does not name a branch \"{name}\" (a password-protected branch is not in it)";
            return BranchDepot.Unknown;
        }

        /// <summary>
        /// Drops what Steam said about the app. An upload changes which build its branches hold, so the answer from
        /// before it no longer says what a branch has.
        /// </summary>
        public static void Forget(uint appId)
        {
            if (SessionState.GetString(CacheKey + appId, string.Empty).Length == 0 || AskingHistory.Contains(appId))
            {
                return;
            }

            SessionState.EraseString(CacheKey + appId);
            Changed?.Invoke(appId);
        }

        /// <summary>
        /// Starts asking Steam for the app's depot versions and returns at once; <see cref="Get"/> and
        /// <see cref="Changed"/> say when it is there. False, with why, when it cannot start.
        /// </summary>
        public static bool Refresh(uint appId, out string message)
        {
            if (appId == 0)
            {
                message = "The app has no App ID.";
                return false;
            }

            if (IsFetching)
            {
                message = "Steam is already being asked; wait for it.";
                return false;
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

            if (SteamCmd.SavedLogin(steamCmd, username) == SteamCmd.LoginState.NotSaved)
            {
                message = $"SteamCMD keeps no login for \"{username.Trim()}\": log in once on the Settings tab first.{SteamCmd.LoginClearedHint}";
                return false;
            }

            if (SteamCmd.IsBusy || SteamUploadWatcher.IsWatching || SteamDepotDownload.IsDownloading || SteamCmd.IsRunning(steamCmd.SteamCmdPath))
            {
                message = "SteamCMD is running (an upload, download or login): ask again when it is done.";
                return false;
            }

            var fetch = new Fetch
            {
                AppId = appId,
                LogFile = steamCmd.LogPath,
                OtherLogFile = steamCmd.OtherLogPath,
                SteamCmdPath = steamCmd.SteamCmdPath,
                SteamCmdFolder = steamCmd.Folder,
                Username = username.Trim(),
                Attempt = 1
            };

            if (!Run(fetch, out message))
            {
                return false;
            }

            SteamDepotListing listing = Get(appId);
            listing.State = SteamDepotListing.ListingState.Fetching;
            listing.Message = "Asking Steam which builds its branches hold.";
            Store(listing);
            message = listing.Message;
            return true;
        }

        /// <summary>SteamCMD's arguments for printing an app's info with the saved login.</summary>
        internal static string Arguments(string username, uint appId) =>
            $"+login {(username.IndexOf(' ') >= 0 ? SteamCmd.ArgumentQuote(username) : username)} +app_info_update 1 +app_info_print {appId.ToString(CultureInfo.InvariantCulture)} +quit";

        private static bool Run(Fetch fetch, out string message)
        {
            message = string.Empty;
            try
            {
                fetch.LogOffset = File.Exists(fetch.LogFile) ? new FileInfo(fetch.LogFile).Length : 0;
                fetch.OtherLogOffset = SteamUploadWatcher.LogLength(fetch.OtherLogFile);
                fetch.StartedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                fetch.QuietSince = string.Empty;
                string arguments = Arguments(fetch.Username, fetch.AppId);
                var start = new ProcessStartInfo
                {
                    FileName = SteamCmd.IsMac ? "/bin/bash" : fetch.SteamCmdPath,
                    Arguments = SteamCmd.IsMac ? SteamCmd.ArgumentQuote(fetch.SteamCmdPath) + " " + arguments : arguments,
                    WorkingDirectory = fetch.SteamCmdFolder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    // No one can type into a hidden SteamCMD: with its input closed, a password prompt ends instead of waiting.
                    RedirectStandardInput = true
                };
                using (Process process = Process.Start(start))
                {
                    process?.StandardInput.Close();
                }

                SessionState.SetString(FetchKey, JsonUtility.ToJson(fetch));
                return true;
            }
            catch (Exception exception)
            {
                message = "SteamCMD could not be started: " + exception.Message;
                return false;
            }
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < nextPoll)
            {
                return;
            }

            nextPoll = EditorApplication.timeSinceStartup + PollSeconds;
            string json = SessionState.GetString(FetchKey, string.Empty);
            if (json.Length == 0)
            {
                return;
            }

            Fetch fetch = JsonUtility.FromJson<Fetch>(json);
            if (fetch == null || fetch.AppId == 0)
            {
                SessionState.EraseString(FetchKey);
                return;
            }

            string log = SteamUploadWatcher.ReadNewLog(fetch.LogFile, fetch.LogOffset, fetch.OtherLogFile, fetch.OtherLogOffset);
            List<SteamDepotVersion> versions = ParseAppInfo(log, fetch.AppId, out bool complete, out List<string> branches);
            if (complete)
            {
                SessionState.EraseString(FetchKey);
                Finish(fetch.AppId, versions, branches);
                return;
            }

            DateTime now = DateTime.UtcNow;
            double elapsed = Seconds(fetch.StartedAt, now);
            bool running = SteamCmd.IsRunning(fetch.SteamCmdPath);
            if (running)
            {
                if (fetch.QuietSince.Length > 0)
                {
                    fetch.QuietSince = string.Empty;
                    SessionState.SetString(FetchKey, JsonUtility.ToJson(fetch));
                }

                if (elapsed > TimeoutSeconds)
                {
                    SessionState.EraseString(FetchKey);
                    SteamUploadWatcher.EndSteamCmd(fetch.SteamCmdPath);
                    Fail(fetch.AppId, "SteamCMD did not answer in time. If it was waiting for a password or a Steam Guard code, log in once on the Settings tab, then ask again.");
                }

                return;
            }

            if (fetch.QuietSince.Length == 0)
            {
                fetch.QuietSince = now.ToString("o", CultureInfo.InvariantCulture);
                SessionState.SetString(FetchKey, JsonUtility.ToJson(fetch));
                return;
            }

            if (Seconds(fetch.QuietSince, now) < GoneSeconds || elapsed < StartupGraceSeconds && log.Trim().Length == 0)
            {
                return;
            }

            // SteamCMD is gone without printing the app. The first run after an update often has no app info yet.
            if (fetch.Attempt < 2 && !LoginFailed(log))
            {
                fetch.Attempt++;
                if (Run(fetch, out _))
                {
                    return;
                }
            }

            SessionState.EraseString(FetchKey);
            Fail(fetch.AppId, LoginFailed(log)
                ? "SteamCMD could not log in with the saved login. Log in once on the Settings tab, then ask again."
                : $"SteamCMD printed no info for app {fetch.AppId}. The account may not have access to it; its log is logs/console_log.txt in SteamCMD's folder.");
        }

        private static bool LoginFailed(string log) =>
            log.IndexOf("FAILED (", StringComparison.OrdinalIgnoreCase) >= 0 ||
            log.IndexOf("Invalid Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
            log.IndexOf("password:", StringComparison.OrdinalIgnoreCase) >= 0 ||
            log.IndexOf("Steam Guard", StringComparison.OrdinalIgnoreCase) >= 0 ||
            log.IndexOf("Two-factor", StringComparison.OrdinalIgnoreCase) >= 0;

        private static double Seconds(string since, DateTime now) =>
            DateTime.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime at) ? (now - at.ToUniversalTime()).TotalSeconds : double.MaxValue;

        private static void Finish(uint appId, List<SteamDepotVersion> versions, List<string> branches)
        {
            var listing = new SteamDepotListing
            {
                AppId = appId,
                State = SteamDepotListing.ListingState.Ready,
                FetchedAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                Source = "branches",
                Versions = versions,
                Branches = branches ?? new List<string>(),
                Message = versions.Count == 0
                    ? "Steam lists no depot versions on any branch of this app yet."
                    : "The build each branch holds now."
            };

            ISteamBuildHistory history = History;
            if (history == null || !history.IsReady(out _))
            {
                Store(listing);
                return;
            }

            listing.State = SteamDepotListing.ListingState.Fetching;
            listing.Message = $"Asking the {history.Name} for the last {HistoryCount} builds.";
            AskingHistory.Add(appId);
            Store(listing);
            try
            {
                history.Fetch(appId, HistoryCount, (past, error) =>
                {
                    AskingHistory.Remove(appId);
                    SteamDepotListing current = Get(appId);
                    current.State = SteamDepotListing.ListingState.Ready;
                    if (!string.IsNullOrEmpty(error))
                    {
                        current.Message = $"The build each branch holds now. The {history.Name} did not answer: {error}";
                    }
                    else if (past == null || past.Count == 0)
                    {
                        current.Message = $"The build each branch holds now. The {history.Name} answered, but listed no builds with depots.";
                    }
                    else
                    {
                        current.Versions = Merge(current.Versions, past);
                        current.Source = "branches, history";
                        current.Message = $"The last {HistoryCount} builds, and the build each branch holds now.";
                    }

                    Store(current);
                });
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[BuildUploader] " + history.Name + ": " + exception.Message);
                AskingHistory.Remove(appId);
                listing.State = SteamDepotListing.ListingState.Ready;
                listing.Message = $"The build each branch holds now. The {history.Name} failed: {exception.Message}";
                Store(listing);
            }
        }

        /// <summary>The past builds, newest first, each marked with the branches it is live on; branch versions the history does not hold come last.</summary>
        internal static List<SteamDepotVersion> Merge(List<SteamDepotVersion> branches, List<SteamDepotVersion> past)
        {
            var merged = new List<SteamDepotVersion>(past);
            foreach (SteamDepotVersion live in branches)
            {
                SteamDepotVersion same = merged.Find(version => version.DepotId == live.DepotId && version.ManifestId == live.ManifestId);
                if (same == null)
                {
                    merged.Add(live);
                    continue;
                }

                foreach (string branch in live.Branches.Where(branch => !same.Branches.Contains(branch)))
                {
                    same.Branches.Add(branch);
                }

                same.Bytes = same.Bytes > 0 ? same.Bytes : live.Bytes;
                same.DownloadBytes = same.DownloadBytes > 0 ? same.DownloadBytes : live.DownloadBytes;
                same.BuildId = same.BuildId.Length > 0 ? same.BuildId : live.BuildId;
            }

            return merged;
        }

        /// <summary>
        /// Gives up a question to Steam that is still in flight, when an upload takes SteamCMD. Left alone it would
        /// start its own SteamCMD beside the upload's, and end every SteamCMD when its own time ran out.
        /// </summary>
        internal static void Interrupt(string why)
        {
            string json = SessionState.GetString(FetchKey, string.Empty);
            if (json.Length == 0)
            {
                return;
            }

            SessionState.EraseString(FetchKey);
            Fetch fetch = JsonUtility.FromJson<Fetch>(json);
            if (fetch != null && fetch.AppId != 0)
            {
                Fail(fetch.AppId, why);
            }
        }

        private static void Fail(uint appId, string message)
        {
            SteamDepotListing listing = Get(appId);
            listing.State = SteamDepotListing.ListingState.Failed;
            listing.Message = message;
            Store(listing);
        }

        private static void Store(SteamDepotListing listing)
        {
            SessionState.SetString(CacheKey + listing.AppId, JsonUtility.ToJson(listing));
            Changed?.Invoke(listing.AppId);
        }

        /// <summary>
        /// The depot versions in what SteamCMD printed for <c>app_info_print</c>: for every depot, the version each
        /// branch holds, with the branch's build. <paramref name="complete"/> is false while the app's block is not
        /// all there yet.
        /// </summary>
        internal static List<SteamDepotVersion> ParseAppInfo(string log, uint appId, out bool complete) =>
            ParseAppInfo(log, appId, out complete, out _);

        /// <summary>The same, and the branches the app's info names: those under "branches", and any a depot lists a version for.</summary>
        internal static List<SteamDepotVersion> ParseAppInfo(string log, uint appId, out bool complete, out List<string> branchNames)
        {
            complete = false;
            branchNames = new List<string>();
            var versions = new List<SteamDepotVersion>();
            string text = Timestamp.Replace(log ?? string.Empty, string.Empty);
            // The app's block starts at a line holding only its quoted ID; the last one printed is the freshest.
            MatchCollection starts = Regex.Matches(text, @"^\s*""" + appId.ToString(CultureInfo.InvariantCulture) + @"""\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            SteamVdf.Node app = null;
            for (int i = starts.Count - 1; i >= 0 && app == null; i--)
            {
                app = SteamVdf.Parse(text, starts[i].Index);
            }

            if (app == null)
            {
                return versions;
            }

            complete = true;
            SteamVdf.Node depots = app.Child("depots");
            SteamVdf.Node branches = depots?.Child("branches");
            if (depots == null)
            {
                return versions;
            }

            if (branches != null)
            {
                branchNames.AddRange(branches.Children.Where(branch => branch.Children.Count > 0).Select(branch => branch.Key));
            }

            foreach (SteamVdf.Node depot in depots.Children)
            {
                if (!uint.TryParse(depot.Key, NumberStyles.None, CultureInfo.InvariantCulture, out uint depotId))
                {
                    continue;
                }

                SteamVdf.Node manifests = depot.Child("manifests");
                if (manifests == null)
                {
                    continue;
                }

                foreach (SteamVdf.Node manifest in manifests.Children)
                {
                    // Newer SteamCMD prints a block per branch (gid, size, download); older ones the manifest ID alone.
                    string gid = manifest.Children.Count > 0 ? manifest.Value("gid") : manifest.Text;
                    if (!IsId(gid))
                    {
                        continue;
                    }

                    SteamVdf.Node branch = branches?.Child(manifest.Key);
                    SteamDepotVersion version = versions.Find(each => each.DepotId == depotId && each.ManifestId == gid);
                    if (version == null)
                    {
                        version = new SteamDepotVersion { AppId = appId, DepotId = depotId, ManifestId = gid };
                        versions.Add(version);
                    }

                    version.Branches.Add(manifest.Key);
                    if (!branchNames.Contains(manifest.Key))
                    {
                        branchNames.Add(manifest.Key);
                    }

                    version.Bytes = Math.Max(version.Bytes, Number(manifest.Value("size")));
                    version.DownloadBytes = Math.Max(version.DownloadBytes, Number(manifest.Value("download")));
                    if (branch != null)
                    {
                        // The default branch's build names the version when several branches share it.
                        if (version.BuildId.Length == 0 || manifest.Key == "public")
                        {
                            version.BuildId = branch.Value("buildid");
                            version.Description = branch.Value("description");
                            long updated = Number(branch.Value("timeupdated"));
                            version.At = updated > 0 ? DateTimeOffset.FromUnixTimeSeconds(updated).UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : string.Empty;
                        }
                    }
                }
            }

            // The default branch first, then the newest.
            return versions
                .OrderByDescending(version => version.Branches.Contains("public"))
                .ThenByDescending(version => version.At, StringComparer.Ordinal)
                .ToList();
        }

        private static long Number(string text) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : 0;
    }

    /// <summary>A reader for the text form of Valve's KeyValues ("VDF"), as SteamCMD prints app info: quoted keys with a quoted value or a block.</summary>
    internal static class SteamVdf
    {
        internal sealed class Node
        {
            public string Key = string.Empty;

            /// <summary>The value of a key with no block; empty for a block.</summary>
            public string Text = string.Empty;

            public List<Node> Children = new();

            public Node Child(string key) => Children.Find(child => string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase));

            /// <summary>A child's value, or empty.</summary>
            public string Value(string key) => Child(key)?.Text ?? string.Empty;
        }

        /// <summary>The key at <paramref name="start"/> with its whole block, or null when the text ends before the block closes.</summary>
        public static Node Parse(string text, int start)
        {
            int position = start;
            string key = ReadString(text, ref position);
            if (key == null)
            {
                return null;
            }

            var node = new Node { Key = key };
            return ReadValue(text, ref position, node) ? node : null;
        }

        private static bool ReadValue(string text, ref int position, Node node)
        {
            SkipSpace(text, ref position);
            if (position >= text.Length)
            {
                return false;
            }

            if (text[position] == '"')
            {
                string value = ReadString(text, ref position);
                if (value == null)
                {
                    return false;
                }

                node.Text = value;
                return true;
            }

            if (text[position] != '{')
            {
                return false;
            }

            position++;
            while (true)
            {
                SkipSpace(text, ref position);
                if (position >= text.Length)
                {
                    return false;
                }

                if (text[position] == '}')
                {
                    position++;
                    return true;
                }

                string key = ReadString(text, ref position);
                if (key == null)
                {
                    return false;
                }

                var child = new Node { Key = key };
                if (!ReadValue(text, ref position, child))
                {
                    return false;
                }

                node.Children.Add(child);
            }
        }

        private static void SkipSpace(string text, ref int position)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
            {
                position++;
            }
        }

        private static string ReadString(string text, ref int position)
        {
            SkipSpace(text, ref position);
            if (position >= text.Length || text[position] != '"')
            {
                return null;
            }

            var value = new StringBuilder();
            for (int i = position + 1; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    char next = text[++i];
                    value.Append(next == 'n' ? '\n' : next == 't' ? '\t' : next);
                }
                else if (c == '"')
                {
                    position = i + 1;
                    return value.ToString();
                }
                else
                {
                    value.Append(c);
                }
            }

            return null;
        }
    }
}
