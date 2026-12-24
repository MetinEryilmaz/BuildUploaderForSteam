using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace BuildUploader
{
    /// <summary>
    /// Uploading a build with SteamCMD. The upload is staged in a <c>SteamUploaderTemp</c> folder made next to
    /// the build's folder: the build's files go into its content folder (linked rather than copied, so it is
    /// instant and takes no space, except the folders that never ship), the app and depot scripts into its
    /// scripts folder, and SteamCMD is opened on them in its own window, using the login it keeps. When SteamCMD
    /// is done, its logs are kept with the build and the temp folder is deleted. A preview shows all of that
    /// before anything is touched.
    /// </summary>
    public static class SteamUploadService
    {
        /// <summary>The staging folder made next to a build's folder for its upload, and deleted after it.</summary>
        public const string StagingFolderName = "SteamUploaderTemp";

        public sealed class ContentNode
        {
            public string Name = string.Empty;
            public string RelativePath = string.Empty;
            public bool IsDirectory;
            public long Bytes;
            public int FileCount;
            public List<ContentNode> Children = new();
        }

        public sealed class LeftOut
        {
            public string RelativePath = string.Empty;
            public string Reason = string.Empty;
            public long Bytes;
            public int FileCount;
            public bool Copied;
        }

        /// <summary>One build going to one depot: its files, what stays behind, and its depot script.</summary>
        public sealed class DepotUpload
        {
            public SteamBuildInfo Build;
            public uint DepotId;

            /// <summary>Windows, macOS or Linux.</summary>
            public string Platform = string.Empty;

            /// <summary>Where the build's files are staged: the staging folder's content/&lt;depot&gt;.</summary>
            public string ContentFolder = string.Empty;

            public string DepotVdfPath = string.Empty;
            public string DepotVdf = string.Empty;
            public ContentNode Root;
            public List<LeftOut> LeftOut = new();

            /// <summary>Parts of the build folder the scan could not read.</summary>
            public List<string> Warnings = new();

            /// <summary>steam_appid.txt is in the build and the depot script does not leave it out.</summary>
            public bool ShipsSteamAppId;

            public long UploadBytes;
            public int UploadFileCount;
            public int UploadDirectoryCount;
            public long LeftOutBytes;
            public int LeftOutFileCount;
        }

        /// <summary>One app build: the depots of one app that go up together and become one Steam build.</summary>
        public sealed class AppUpload
        {
            public uint AppId;

            /// <summary>The app in the config; null when no app there has this ID.</summary>
            public SteamApp App;

            public string Description = string.Empty;
            public string AppVdfPath = string.Empty;
            public string AppVdf = string.Empty;
            public List<DepotUpload> Depots = new();

            /// <summary>The beta branch this app build is set live on when it has gone up; empty sets nothing live.</summary>
            public string SetLive = string.Empty;

            /// <summary>The branch was named for this upload alone, in place of the app's own in the config.</summary>
            public bool SetLiveForThisUpload;

            /// <summary>The app's depots no build in this upload goes to, such as "macOS (depot 481)".</summary>
            public List<string> Missing = new();

            /// <summary>The same depots as <see cref="Missing"/>, with what leaving each out means.</summary>
            public List<MissingDepot> MissingDepots = new();
        }

        /// <summary>
        /// What becomes of a depot the upload lacks. A build that is set live on a branch is merged by Steam with the
        /// build that branch had: depots the new build lacks are taken over from it as they are. That holds for a
        /// branch set live by the upload and for one set live by hand on the Steamworks site, whose Build Change
        /// Preview page says so. This is what Steam has been seen to do; Valve's documentation does not describe it.
        /// </summary>
        public enum MissingOutcome
        {
            /// <summary>
            /// The upload sets no branch live, so it is not merged yet. Steam merges it when a person sets it live
            /// on the Steamworks site: the depot is kept if that branch's build holds it.
            /// </summary>
            NoBranch,

            /// <summary>The branch's build holds the depot: Steam keeps it in a merged build.</summary>
            Kept,

            /// <summary>The branch's build has no such depot either: its players on that branch get no files.</summary>
            Lost,

            /// <summary>A branch is set live, and the tool cannot see what its build holds.</summary>
            Unknown
        }

        /// <summary>A depot of the app that no build in the upload goes to: the Steam build will not hold it.</summary>
        public sealed class MissingDepot
        {
            public uint AppId;
            public uint DepotId;
            public DepotPlatform Platform;

            /// <summary>Windows, macOS, Linux or Any platform.</summary>
            public string PlatformName = string.Empty;

            /// <summary>The branch the upload is set live on; empty when on none.</summary>
            public string Branch = string.Empty;

            /// <summary>Whether Steam keeps the depot from the branch's build.</summary>
            public MissingOutcome Outcome;

            /// <summary>Steam keeps this depot as the branch has it: nothing is lost by leaving it out.</summary>
            public bool Kept => Outcome == MissingOutcome.Kept;

            /// <summary>
            /// The upload itself sets a branch live whose build lacks the depot, or may lack it: that platform's
            /// players can be left without files the moment the upload has gone up.
            /// </summary>
            public bool AtRisk => Outcome is MissingOutcome.Lost or MissingOutcome.Unknown;

            /// <summary>What the Steam build will hold and who gets no files; for a kept depot, what Steam does.</summary>
            public string Warning = string.Empty;

            /// <summary>What can be done about it.</summary>
            public string Advice = string.Empty;

            /// <summary>The warning and the advice: what the preview's notes hold for this depot.</summary>
            public string Note => Warning + " " + Advice;
        }

        /// <summary>Everything an upload will do: the app builds, their depots and files, and anything in the way.</summary>
        public sealed class Preview
        {
            /// <summary>The build picked; the others go up with it.</summary>
            public SteamBuildInfo Build;

            public List<AppUpload> Apps = new();
            public SteamCmd.Location SteamCmdLocation;
            public string SteamUsername = string.Empty;

            /// <summary>The description asked for; each app's own is on <see cref="AppUpload.Description"/>.</summary>
            public string Description = string.Empty;

            public bool PreviewOnly;

            /// <summary>The temp folder the upload is staged in: made when it starts, deleted when SteamCMD is done.</summary>
            public string StagingFolder = string.Empty;

            public string SteamCmdArguments = string.Empty;

            /// <summary>Things worth a look before uploading that do not stop it, such as a development build.</summary>
            public List<string> Notes = new();

            /// <summary>Things worth knowing that need nothing done, such as a depot version downloaded from Steam going up unchanged.</summary>
            public List<string> Infos = new();

            /// <summary>Why these builds cannot go up together, such as two for one depot; empty when they can.</summary>
            public string Conflict = string.Empty;

            public IEnumerable<DepotUpload> Depots => Apps.SelectMany(app => app.Depots);
            public IEnumerable<SteamBuildInfo> Builds => Depots.Select(depot => depot.Build);

            /// <summary>Why the branch named for this upload cannot be used; empty when it can.</summary>
            public string BranchProblem = string.Empty;

            /// <summary>The depots of the apps in this upload that nothing goes to. See <see cref="MissingDepot.Outcome"/> for what becomes of each.</summary>
            public IEnumerable<MissingDepot> MissingDepots => Apps.SelectMany(app => app.MissingDepots);

            /// <summary>The missing depots whose players may get no files once this upload has gone up: see <see cref="MissingDepot.AtRisk"/>.</summary>
            public IEnumerable<MissingDepot> AtRiskDepots => MissingDepots.Where(missing => missing.AtRisk);

            /// <summary>The picked build's app in the config, or null.</summary>
            public SteamApp App => Apps.Count > 0 ? Apps[0].App : null;

            public long UploadBytes => Depots.Sum(depot => depot.UploadBytes);
            public int UploadFileCount => Depots.Sum(depot => depot.UploadFileCount);
            public long LeftOutBytes => Depots.Sum(depot => depot.LeftOutBytes);
            public int LeftOutFileCount => Depots.Sum(depot => depot.LeftOutFileCount);
            public List<string> Warnings => Depots.SelectMany(depot => depot.Warnings).ToList();
            public bool ShipsSteamAppId => Depots.Any(depot => depot.ShipsSteamAppId);
            public bool Scanned => Apps.Count > 0 && Depots.All(depot => depot.Root != null);
            public bool HasUsername => SteamCmd.IsValidUsername(SteamUsername);

            public bool CanUpload => Blocker.Length == 0;

            /// <summary>Why <see cref="CanUpload"/> is false, or empty.</summary>
            public string Blocker
            {
                get
                {
                    if (Build == null)
                    {
                        return "No build picked.";
                    }

                    SteamBuildInfo invalid = Builds.Prepend(Build).FirstOrDefault(build => !build.IsValid);
                    return invalid != null ? invalid.ValidationMessage
                        : Conflict.Length > 0 ? Conflict
                        : BranchProblem.Length > 0 ? BranchProblem
                        : !SteamCmdLocation.Success ? SteamCmdLocation.Message
                        : !HasUsername ? "No Steam account is set on the Settings tab."
                        : !Scanned ? "A build folder could not be scanned."
                        : string.Empty;
                }
            }
        }

        /// <summary>Where a build's upload is staged: a temp folder next to the build's folder.</summary>
        public static string StagingFolderFor(SteamBuildInfo build) =>
            Path.Combine(Path.GetDirectoryName(build.FullPath.TrimEnd('\\', '/')) ?? string.Empty, StagingFolderName);

        /// <summary>
        /// The builds that go up with these: for every other depot of each one's app, the newest build of the same
        /// version and build type, so one Steam build holds every platform. When two of the given builds go to the
        /// same depot, the later one in the list wins, as the last build of a batch did before.
        /// </summary>
        /// <param name="all">The builds to look in; null scans the config's output folder.</param>
        public static List<SteamBuildInfo> WithCompanions(IEnumerable<SteamBuildInfo> builds, SteamBuildConfig config, IEnumerable<SteamBuildInfo> all = null)
        {
            var result = new List<SteamBuildInfo>();
            foreach (SteamBuildInfo build in builds.Where(build => build is { IsValid: true }).Reverse())
            {
                if (!result.Any(other => other.AppId == build.AppId && other.DepotId == build.DepotId))
                {
                    result.Add(build);
                }
            }

            result.Reverse();
            // A build made here wins over a depot version downloaded from Steam for the same depot.
            List<SteamBuildInfo> pool = (all ?? SteamBuildInfo.Scan(config.ResolvedOutputRoot))
                .Where(build => build is { IsValid: true })
                .OrderBy(build => build.FromSteam)
                .ThenByDescending(build => build.CreatedAt)
                .ToList();
            foreach (SteamBuildInfo build in result.ToList())
            {
                foreach (SteamBuildInfo other in pool)
                {
                    if (other.AppId == build.AppId && SameRelease(build, other) && !result.Any(taken => taken.AppId == other.AppId && taken.DepotId == other.DepotId))
                    {
                        result.Add(other);
                    }
                }
            }

            return result;
        }

        /// <summary>The builds that go up with this one, without it: see <see cref="WithCompanions"/>.</summary>
        public static List<SteamBuildInfo> Companions(SteamBuildInfo build, SteamBuildConfig config, IEnumerable<SteamBuildInfo> all = null) =>
            build is { IsValid: true }
                ? WithCompanions(new[] { build }, config, all).Where(other => !SamePath(other, build)).ToList()
                : new List<SteamBuildInfo>();

        /// <summary>
        /// Two builds of one release: the same version and build type (or, for builds made before build types, both
        /// development or not). A depot version downloaded from Steam belongs to the release it was fetched to go
        /// up with, whatever version its files are.
        /// </summary>
        public static bool SameRelease(SteamBuildInfo a, SteamBuildInfo b)
        {
            if (a.FromSteam || b.FromSteam)
            {
                // A download that is not, or no longer, fetched for a release goes up with nothing.
                if (Unpaired(a) || Unpaired(b))
                {
                    return false;
                }

                (string version, string type) = a.FromSteam ? (a.Manifest.PairVersion ?? string.Empty, a.Manifest.PairBuildType ?? string.Empty) : (a.Version, a.BuildType);
                (string otherVersion, string otherType) = b.FromSteam ? (b.Manifest.PairVersion ?? string.Empty, b.Manifest.PairBuildType ?? string.Empty) : (b.Version, b.BuildType);
                return string.Equals(version, otherVersion, StringComparison.Ordinal) && string.Equals(type, otherType, StringComparison.OrdinalIgnoreCase);
            }

            if (!string.Equals(a.Version, b.Version, StringComparison.Ordinal))
            {
                return false;
            }

            return a.BuildType.Length > 0 || b.BuildType.Length > 0
                ? string.Equals(a.BuildType, b.BuildType, StringComparison.OrdinalIgnoreCase)
                : a.Manifest.Development == b.Manifest.Development;
        }

        private static bool Unpaired(SteamBuildInfo build) =>
            build.FromSteam && string.IsNullOrEmpty(build.Manifest.PairVersion) && string.IsNullOrEmpty(build.Manifest.PairBuildType);

        /// <summary>Everything an upload of these builds would do, without doing any of it. The first build is the one picked.</summary>
        /// <param name="setLive">
        /// For this upload only: the branch each app's build is set live on, by App ID, in place of the app's own
        /// in the config. Empty sets nothing live. An app not in it keeps the config's.
        /// </param>
        public static Preview CreatePreview(SteamBuildInfo build, SteamBuildConfig config, string description = null, IReadOnlyDictionary<uint, string> setLive = null) =>
            CreatePreview(build == null ? new List<SteamBuildInfo>() : new List<SteamBuildInfo> { build }, config, description, setLive);

        /// <inheritdoc cref="CreatePreview(SteamBuildInfo, SteamBuildConfig, string, IReadOnlyDictionary{uint, string})"/>
        public static Preview CreatePreview(IReadOnlyList<SteamBuildInfo> builds, SteamBuildConfig config, string description = null, IReadOnlyDictionary<uint, string> setLive = null)
        {
            Preview preview = Plan(builds, config, description, setLive);
            if (preview.Build == null)
            {
                return preview;
            }

            var rules = new SteamUploadRules(config);
            try
            {
                foreach (DepotUpload depot in preview.Depots)
                {
                    if (!Directory.Exists(depot.Build.FullPath))
                    {
                        depot.Warnings.Add("The build folder is gone: " + depot.Build.FullPath);
                        continue;
                    }

                    SteamUploadRules depotRules = RulesFor(depot.Build, rules);
                    depot.ShipsSteamAppId = File.Exists(Path.Combine(depot.Build.FullPath, "steam_appid.txt")) && !depotRules.IsExcludedFile("steam_appid.txt", out _);
                    Scan(depot.Build.FullPath, depot, depotRules);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (preview.ShipsSteamAppId)
            {
                preview.Notes.Add("steam_appid.txt goes up with this build. Valve asks for it to stay out of the depot: " +
                                  "while it is there, SteamAPI.RestartAppIfNecessary never relaunches the game through Steam.");
            }

            return preview;
        }

        /// <summary>The depots of the builds' apps that no build in the upload goes to, without scanning or touching any file.</summary>
        public static List<MissingDepot> MissingDepots(IReadOnlyList<SteamBuildInfo> builds, SteamBuildConfig config, IReadOnlyDictionary<uint, string> setLive = null) =>
            Plan(builds, config, null, setLive).MissingDepots.ToList();

        /// <summary>The app builds, depots, scripts and notes of an upload, without scanning or touching any file.</summary>
        private static Preview Plan(IReadOnlyList<SteamBuildInfo> builds, SteamBuildConfig config, string description, IReadOnlyDictionary<uint, string> setLive = null)
        {
            var preview = new Preview
            {
                Build = builds.Count > 0 ? builds[0] : null,
                SteamCmdLocation = SteamCmd.Find(),
                SteamUsername = SteamBuildUserSettings.instance.SteamUsername,
                PreviewOnly = config.PreviewUploads,
                Description = description?.Trim() ?? string.Empty
            };

            if (preview.Build == null)
            {
                return preview;
            }

            preview.StagingFolder = StagingFolderFor(preview.Build);
            string scripts = Path.Combine(preview.StagingFolder, "scripts");
            var rules = new SteamUploadRules(config);
            foreach (IGrouping<uint, SteamBuildInfo> group in builds.Where(build => build != null).GroupBy(build => build.AppId))
            {
                SteamBuildInfo first = group.First();
                var app = new AppUpload
                {
                    AppId = group.Key,
                    App = config.FindApp(group.Key, first.DepotId),
                    AppVdfPath = Path.Combine(scripts, $"app_build_{group.Key}.vdf")
                };
                if (setLive != null && setLive.TryGetValue(group.Key, out string named))
                {
                    app.SetLive = (named ?? string.Empty).Trim();
                    app.SetLiveForThisUpload = true;
                    string problem = SteamBuildConfig.BranchProblem(app.SetLive);
                    if (problem.Length > 0 && preview.BranchProblem.Length == 0)
                    {
                        preview.BranchProblem = problem;
                    }
                }
                else
                {
                    app.SetLive = app.App?.SetLiveBranch?.Trim() ?? string.Empty;
                }

                foreach (SteamBuildInfo build in group)
                {
                    DepotUpload clash = app.Depots.Find(depot => depot.DepotId == build.DepotId);
                    if (clash != null && preview.Conflict.Length == 0)
                    {
                        preview.Conflict = $"{clash.Build.FolderName} and {build.FolderName} both go to depot {build.DepotId}; upload one of them.";
                    }

                    app.Depots.Add(new DepotUpload
                    {
                        Build = build,
                        DepotId = build.DepotId,
                        Platform = build.Platform,
                        ContentFolder = Path.Combine(preview.StagingFolder, "content", build.DepotId.ToString(CultureInfo.InvariantCulture)),
                        DepotVdfPath = Path.Combine(scripts, $"depot_build_{build.DepotId}.vdf"),
                        DepotVdf = build.IsValid ? DepotVdf(build.DepotId, RulesFor(build, rules)) : string.Empty
                    });

                    if (build.FromSteam)
                    {
                        preview.Infos.Add($"{build.FolderName} is depot {build.DepotId} as {build.SteamOrigin} has it, downloaded from Steam. It goes up again unchanged so this Steam build holds every platform; " +
                                          "Steam already has its files, so it adds next to nothing to the upload." +
                                          (build.Manifest.DeleteAfterUpload ? " Its folder is deleted once the upload has gone up." : string.Empty));
                    }

                    if (build.Manifest.Development)
                    {
                        preview.Notes.Add($"{build.FolderName} is a development build: it shows Unity's development watermark and runs slower.");
                    }

                    DepotPlatform? platform = SteamPlatforms.FromTargetName(build.Manifest.Target);
                    if (!SteamCmd.IsMac && platform is DepotPlatform.macOS or DepotPlatform.Linux)
                    {
                        preview.Notes.Add($"{build.FolderName} is a {build.Platform} build uploaded from Windows, which has no executable permission to keep: " +
                                          $"{build.Platform} players may not be able to start it. Valve's advice is to upload {build.Platform} depots with SteamCMD on a Mac or Linux machine; " +
                                          "check this one on a beta branch before setting it live.");
                    }
                }

                app.Description = preview.Description.Length > 0 ? preview.Description
                    : app.Depots.Count == 1 ? first.FolderName
                    : $"{first.Manifest.ProductName} v{first.Version} {first.BuildType}".Trim();
                app.AppVdf = first.IsValid ? AppVdf(app, config.PreviewUploads) : string.Empty;

                if (app.App != null)
                {
                    preview.Notes.AddRange(SteamBuildConfig.AppProblems(app.App));
                    foreach (SteamDepot depot in app.App.Depots.Where(depot => depot != null))
                    {
                        uint id = app.App.ResolveDepotId(depot);
                        if (id != 0 && app.Depots.All(each => each.DepotId != id))
                        {
                            string name = SteamPlatforms.Name(depot.Platform);
                            string holds = string.Join(" and ", app.Depots.Select(each => Fallback(each.Platform, "depot " + each.DepotId)).Distinct());
                            string release = $"{first.VersionDisplay} {first.BuildType}".Trim();
                            MissingDepot missing = Missing(app, id, depot.Platform, name, holds, release);
                            app.Missing.Add($"{name} · depot {id}");
                            app.MissingDepots.Add(missing);
                            (missing.Kept ? preview.Infos : preview.Notes).Add(missing.Note);
                        }
                    }
                }

                preview.Apps.Add(app);
            }

            preview.SteamCmdArguments = SteamCmdArguments(preview.Apps.Select(app => app.AppVdfPath), preview.SteamUsername);
            return preview;
        }

        /// <summary>
        /// A depot the upload lacks, and what becomes of it: lost from the Steam build, or kept by Steam from the
        /// build of the branch the upload is set live on (see <see cref="MissingOutcome"/>).
        /// </summary>
        private static MissingDepot Missing(AppUpload app, uint id, DepotPlatform platform, string name, string holds, string release)
        {
            const string FromSteam = "(\"Get it from Steam…\" on the Upload tab; Api.ListSteamBuilds, then Api.DownloadDepot)";
            string branch = SteamBuildConfig.BranchProblem(app.SetLive).Length > 0 ? string.Empty : app.SetLive;
            var missing = new MissingDepot { AppId = app.AppId, DepotId = id, Platform = platform, PlatformName = name, Branch = branch };
            if (branch.Length == 0)
            {
                missing.Outcome = MissingOutcome.NoBranch;
                missing.Warning = $"This upload will only contain {holds}: no {name} build of {release} goes up with it, so depot {id} is not in it. It sets nothing live. " +
                                  $"When you set it live on a branch on the Steamworks Builds page, Steam merges it with the build that branch has: {name} players keep their files if that build holds depot {id}, and get no files if it does not. " +
                                  "Steamworks shows a Build Change Preview before you confirm, which says when it will merge.";
                missing.Advice = $"Nothing to do when the branch you will set it live on has a build with {name} in it. A new branch has no build to merge from. " +
                                 "To have it set live with the upload, name a beta branch (\"Set live on\" on the Upload tab; Api.Upload(branch: \"name\")). " +
                                 $"To be sure whatever the branch holds, send depot {id} again with this build {FromSteam}, or build {name} first.";
                return missing;
            }

            BranchDepot held = SteamDepotVersions.Holds(app.AppId, branch, id, out string why);
            string asked = SteamDepotVersions.Get(app.AppId).FetchedAtDisplay;
            asked = asked.Length > 0 ? $" (Steam was asked at {asked})" : string.Empty;
            switch (held)
            {
                case BranchDepot.Held:
                    missing.Outcome = MissingOutcome.Kept;
                    missing.Warning = $"No {name} build of {release} goes up, so this upload has no depot {id}. It is set live on \"{branch}\", whose build holds depot {id} now{asked}. " +
                                      $"Steam then makes a second, merged build from this upload ({holds}) and the {name} depot \"{branch}\" has now. The merged build goes live, so {name} players on \"{branch}\" keep the files they have.";
                    missing.Advice = "Nothing to do. This is what Steam has been seen to do; Valve's documentation does not describe it. The build ID reported after the upload is the merged build's.";
                    break;
                case BranchDepot.NotHeld:
                    missing.Outcome = MissingOutcome.Lost;
                    missing.Warning = $"This Steam build will only contain {holds}: no {name} build of {release} goes up with it. It is set live on \"{branch}\", whose build holds no depot {id} either{asked}, " +
                                      $"so Steam has nothing to keep: {name} players on \"{branch}\" get no files.";
                    missing.Advice = $"Build {name} first, or send a version of depot {id} that Steam has on another branch again with this build {FromSteam}.";
                    break;
                default:
                    missing.Outcome = MissingOutcome.Unknown;
                    missing.Warning = $"No {name} build of {release} goes up, so this upload has no depot {id}. It is set live on \"{branch}\". If the build \"{branch}\" has now holds depot {id}, Steam keeps it in a merged build and {name} players lose nothing. " +
                                      $"If it does not, they get no files. The tool cannot tell which: {why}.";
                    missing.Advice = $"Look at the build \"{branch}\" has on the Steamworks Builds page: when it lists depot {id}, upload. To be sure without looking, send depot {id} again with this build {FromSteam}." +
                                     (SteamDepotVersions.Get(app.AppId).State is SteamDepotListing.ListingState.None or SteamDepotListing.ListingState.Failed
                                         ? " Asking Steam may settle it (\"Ask Steam\" on the Upload tab; Api.ListSteamBuilds(refresh: true))."
                                         : string.Empty);
                    break;
            }

            return missing;
        }

        /// <summary>
        /// Stages the builds in a temp folder next to the first, writes the app and depot scripts there and opens
        /// SteamCMD in its own window to upload them: one app build per app, holding each of its depots. Returns once
        /// SteamCMD is open; <see cref="SteamUploadWatcher"/> follows the upload, says how it ended and deletes the
        /// temp folder.
        /// </summary>
        /// <param name="description">The builds' description on Steamworks; empty uses the folder name.</param>
        /// <param name="askBeforeEndingSteamCmd">Ask before ending a SteamCMD that is already running; false ends it.</param>
        /// <param name="setLive">For this upload only: the branch each app's build is set live on, by App ID; see <see cref="CreatePreview(SteamBuildInfo, SteamBuildConfig, string, IReadOnlyDictionary{uint, string})"/>.</param>
        public static bool TryUpload(SteamBuildInfo build, SteamBuildConfig config, string description, out string message, bool askBeforeEndingSteamCmd = true,
            IReadOnlyDictionary<uint, string> setLive = null) =>
            TryUpload(build == null ? new List<SteamBuildInfo>() : new List<SteamBuildInfo> { build }, config, description, out message, askBeforeEndingSteamCmd, setLive);

        /// <inheritdoc cref="TryUpload(SteamBuildInfo, SteamBuildConfig, string, out string, bool, IReadOnlyDictionary{uint, string})"/>
        public static bool TryUpload(IReadOnlyList<SteamBuildInfo> builds, SteamBuildConfig config, string description, out string message, bool askBeforeEndingSteamCmd = true,
            IReadOnlyDictionary<uint, string> setLive = null)
        {
            Preview plan = Plan(builds, config, description, setLive);
            if (plan.Build == null)
            {
                message = "No build picked.";
                return false;
            }

            if (plan.BranchProblem.Length > 0)
            {
                message = plan.BranchProblem;
                return false;
            }

            SteamBuildInfo invalid = plan.Builds.FirstOrDefault(build => !build.IsValid);
            if (invalid != null)
            {
                message = invalid.ValidationMessage;
                return false;
            }

            if (plan.Conflict.Length > 0)
            {
                message = plan.Conflict;
                return false;
            }

            SteamCmd.Location steamCmd = plan.SteamCmdLocation;
            if (!steamCmd.Success)
            {
                message = steamCmd.Message;
                return false;
            }

            if (SteamCmd.IsBusy)
            {
                message = "SteamCMD is being installed or updated; upload once that is done.";
                return false;
            }

            string username = plan.SteamUsername;
            if (!SteamCmd.IsValidUsername(username))
            {
                message = "No Steam account is set: add it on the Settings tab, then log in once.";
                return false;
            }

            // A SteamCMD still running holds its lock, and a new upload would fail on it.
            if (SteamCmd.IsRunning(steamCmd.SteamCmdPath))
            {
                if (askBeforeEndingSteamCmd && !EditorUtility.DisplayDialog("Upload to Steam",
                        "SteamCMD is already running, most likely an earlier upload or login that is still going or got stuck.\n\nEnd it and upload?",
                        "End it and upload", "Cancel"))
                {
                    message = "Upload not started: SteamCMD is already running.";
                    return false;
                }

                SteamUploadWatcher.Forget();
                SteamUploadWatcher.EndSteamCmd(steamCmd.SteamCmdPath);
            }

            // A question to Steam still in flight would start its own SteamCMD beside the upload's.
            SteamDepotVersions.Interrupt("An upload started before Steam answered. Ask again when the upload is done.");

            var rules = new SteamUploadRules(config);
            string staging = plan.StagingFolder;
            string title = Title(plan);
            try
            {
                EditorUtility.DisplayProgressBar("Upload to Steam", "Clearing " + staging, 0.1f);
                if (Directory.Exists(staging) && !DeleteStaging(staging, out string error))
                {
                    message = $"Upload not started: the last upload's {StagingFolderName} folder could not be deleted ({error}). Close anything using it and try again.";
                    return false;
                }

                Directory.CreateDirectory(Path.Combine(staging, "scripts"));
                Directory.CreateDirectory(Path.Combine(staging, "output"));
                int copied = 0;
                List<DepotUpload> depots = plan.Depots.ToList();
                for (int i = 0; i < depots.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("Upload to Steam", $"Staging {depots[i].Build.FolderName}", 0.2f + 0.6f * i / depots.Count);
                    StageDirectory(depots[i].Build.FullPath, depots[i].ContentFolder, RulesFor(depots[i].Build, rules), ref copied);
                    File.WriteAllText(depots[i].DepotVdfPath, depots[i].DepotVdf, Encoding.UTF8);
                }

                if (copied > 0)
                {
                    Debug.Log($"[BuildUploader] {copied} file(s) were copied rather than linked; the staging folder is on a drive without hard links.");
                }

                EditorUtility.DisplayProgressBar("Upload to Steam", "Writing the app scripts", 0.85f);
                foreach (AppUpload app in plan.Apps)
                {
                    File.WriteAllText(app.AppVdfPath, app.AppVdf, Encoding.UTF8);
                }

                // Run with "auto", the script closes when SteamCMD is done and leaves the exit code for the watcher.
                string script = Path.Combine(staging, "upload" + SteamCmd.ScriptExtension);
                string done = Path.ChangeExtension(script, ".done");
                List<string> appScripts = plan.Apps.Select(app => app.AppVdfPath).ToList();
                File.WriteAllText(script,
                    SteamCmd.IsMac ? MacUploadScript(title, steamCmd, appScripts, username, done) : UploadBatch(title, steamCmd, appScripts, username),
                    new UTF8Encoding(false));

                string log = steamCmd.LogPath;
                long logOffset = File.Exists(log) ? new FileInfo(log).Length : 0;
                long otherLogOffset = SteamUploadWatcher.LogLength(steamCmd.OtherLogPath);
                Debug.Log($"[BuildUploader] Opening SteamCMD on {string.Join(", ", appScripts)}");
                string launchNote = SteamCmd.OpenInWindow(script, steamCmd.Folder, "SteamCMD upload", "auto");
                SteamUploadWatcher.Watch(title, plan.Builds.Select(build => build.FullPath).ToList(), plan.Apps.Select(app => app.AppId).ToList(),
                    steamCmd, staging, done, logOffset, config.PreviewUploads, otherLogOffset,
                    plan.Apps.Select(app => app.SetLive).ToList(),
                    plan.Apps.Where(app => app.MissingDepots.Count > 0).Select(app => app.AppId).ToList(), script, launchNote);
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Upload failed: " + exception);
                DeleteStaging(staging, out _);
                message = "Upload failed: " + exception.Message;
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            int count = plan.Depots.Count();
            List<string> live = plan.Apps.Select(app => app.SetLive).Where(branch => branch.Length > 0).Distinct().ToList();
            message = $"{title} staged{(count > 1 ? $" ({count} depots)" : string.Empty)}; SteamCMD is uploading it in its own window{(config.PreviewUploads ? " as a preview" : string.Empty)}" +
                      $"{(live.Count > 0 && !config.PreviewUploads ? ", to go live on " + string.Join(", ", live) : string.Empty)}. A popup says how it went.";
            return true;
        }

        /// <summary>What an upload is called in messages: the first build's folder, and how many more go with it.</summary>
        private static string Title(Preview plan)
        {
            int others = plan.Builds.Count() - 1;
            return others > 0 ? $"{plan.Build.FolderName} + {others} more" : plan.Build.FolderName;
        }

        private static string Fallback(string text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

        /// <summary>
        /// What of a build ships. A depot version downloaded from Steam goes up as Steam has it: the project's skipped
        /// folders and left-out files are for builds made here, so only the tool's own folder is left out of it.
        /// </summary>
        private static SteamUploadRules RulesFor(SteamBuildInfo build, SteamUploadRules rules) =>
            build is { FromSteam: true } ? new SteamUploadRules(null) : rules;

        private static bool SamePath(SteamBuildInfo a, SteamBuildInfo b) =>
            string.Equals(Path.GetFullPath(a.FullPath).TrimEnd('\\', '/'), Path.GetFullPath(b.FullPath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Deletes a build folder, or with <paramref name="keepReport"/> everything in it but its size report, which
        /// then shows under Kept reports to compare other builds with. Asks first unless told not to; the person's
        /// answer then decides whether the report is kept. False when they said no or it failed.
        /// </summary>
        /// <param name="rules">What a report written now leaves out, for a build that has none yet; null leaves out only the tool's own folder.</param>
        public static bool TryDelete(SteamBuildInfo build, out string message, bool ask = true, bool keepReport = false, SteamUploadRules rules = null)
        {
            message = string.Empty;
            if (ask)
            {
                if (build.IsReportOnly)
                {
                    if (!EditorUtility.DisplayDialog("Delete kept report", $"Delete the kept report of \"{build.FolderName}\"?\nThis cannot be undone.", "Delete", "Cancel"))
                    {
                        return false;
                    }
                }
                else
                {
                    string report = BuildSizeReport.HasReport(build.FullPath)
                        ? ByteSize.Format(new FileInfo(BuildSizeReport.ReportPath(build.FullPath)).Length)
                        : "a list of its files, written now";
                    int answer = EditorUtility.DisplayDialogComplex("Delete build",
                        $"Delete the build \"{build.FolderName}\"? This cannot be undone.\n\n" +
                        $"Keep report deletes everything but the size report ({report}). It stays under Kept reports on the Builds tab, " +
                        "to compare later builds with.",
                        "Delete, keep report", "Cancel", "Delete all");
                    if (answer == 1)
                    {
                        return false;
                    }

                    keepReport = answer == 0;
                }
            }

            if (keepReport && !build.IsReportOnly)
            {
                return KeepOnlyReport(build, rules, out message);
            }

            try
            {
                Directory.Delete(build.FullPath, true);
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Delete failed: " + exception);
                message = "Delete failed: " + exception.Message;
                return false;
            }

            message = build.IsReportOnly ? $"Deleted the kept report of {build.FolderName}" : $"Deleted {build.FolderName}";
            return true;
        }

        /// <summary>
        /// Deletes the build's files and keeps its meta folder: the size report, the manifest and the upload logs.
        /// Unity's own build report copy goes too: it is several MB, and the size report holds what it is read for.
        /// </summary>
        private static bool KeepOnlyReport(SteamBuildInfo build, SteamUploadRules rules, out string message)
        {
            try
            {
                if (!BuildSizeReport.HasReport(build.FullPath))
                {
                    BuildSizeReport.Write(build.FullPath, null, rules ?? new SteamUploadRules(null));
                }

                foreach (string entry in Directory.GetFileSystemEntries(build.FullPath))
                {
                    if (SteamBuildInfo.IsMetaFolderName(Path.GetFileName(entry)))
                    {
                        continue;
                    }

                    if (Directory.Exists(entry))
                    {
                        Directory.Delete(entry, true);
                    }
                    else
                    {
                        File.Delete(entry);
                    }
                }

                string metaFolder = SteamBuildInfo.MetaFolder(build.FullPath);
                File.Delete(Path.Combine(metaFolder, BuildSizeReport.UnityReportFileName));
                SteamBuildManifest manifest = build.Manifest;
                manifest.ReportKeptAt = DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                SteamBuildInfo.WriteManifest(build.FullPath, manifest);
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Delete failed: " + exception);
                message = "Delete failed: " + exception.Message + ". Delete it again to finish.";
                return false;
            }

            message = $"Deleted {build.FolderName}; its report is kept under Kept reports.";
            return true;
        }

        /// <summary>
        /// Deletes an upload's staging folder for good (not to the recycle bin). Only ever a folder named
        /// <see cref="StagingFolderName"/>. Linked files are only unlinked: the build keeps its own.
        /// </summary>
        internal static bool DeleteStaging(string folder, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrEmpty(folder) || !string.Equals(Path.GetFileName(folder.TrimEnd('\\', '/')), StagingFolderName, StringComparison.OrdinalIgnoreCase))
            {
                error = "not a staging folder: " + folder;
                return false;
            }

            if (!Directory.Exists(folder))
            {
                return true;
            }

            try
            {
                Directory.Delete(folder, true);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                // A read-only file; clear the flag and try once more.
                try
                {
                    foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }

                    Directory.Delete(folder, true);
                    return true;
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                    return false;
                }
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        /// <summary>Copies an upload's SteamPipe logs into the build's own folder, so they outlive the staging folder.</summary>
        internal static void KeepLogs(string stagingFolder, string buildFolder)
        {
            try
            {
                string output = Path.Combine(stagingFolder, "output");
                if (!Directory.Exists(output) || !Directory.Exists(buildFolder))
                {
                    return;
                }

                string logs = Path.Combine(SteamBuildInfo.MetaFolder(buildFolder), "upload logs");
                Directory.CreateDirectory(logs);
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss");
                foreach (string log in Directory.GetFiles(output, "*.log"))
                {
                    File.Copy(log, Path.Combine(logs, $"{stamp} {Path.GetFileName(log)}"), true);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[BuildUploader] Could not keep the upload logs: " + exception.Message);
            }
        }

        /// <summary>
        /// ContentRoot and BuildOutput are relative to the script's own folder, the staging folder's scripts. They
        /// use the separator of the system SteamCMD runs on.
        /// </summary>
        private static string AppVdf(AppUpload app, bool preview)
        {
            string setLive = Escape(app.SetLive);
            string content = SteamCmd.IsMac ? "../content/" : @"..\content\";
            string output = SteamCmd.IsMac ? "../output/" : @"..\output\";
            var depots = new StringBuilder();
            foreach (DepotUpload depot in app.Depots)
            {
                depots.Append($"\n        \"{depot.DepotId}\" \"depot_build_{depot.DepotId}.vdf\"");
            }

            return $@"""AppBuild""
{{
    ""AppID"" ""{app.AppId}""
    ""Desc"" ""{Escape(app.Description)}""
    ""Preview"" ""{(preview ? 1 : 0)}""
    ""Local"" """"
    ""SetLive"" ""{setLive}""
    ""ContentRoot"" ""{content}""
    ""BuildOutput"" ""{output}""
    ""Depots""
    {{{depots}
    }}
}}";
        }

        /// <summary>
        /// Each depot's files are staged in content/&lt;depot&gt;. Its ContentRoot points there the same way whether
        /// SteamCMD reads it from the depot script's folder or from the app script's ContentRoot.
        /// </summary>
        private static string DepotVdf(uint depotId, SteamUploadRules rules)
        {
            var exclusions = new StringBuilder();
            foreach (string pattern in rules.Exclusions)
            {
                exclusions.Append($"\n    \"FileExclusion\" \"{Escape(pattern)}\"");
            }

            string root = SteamCmd.IsMac ? $"../content/{depotId}/" : $@"..\content\{depotId}\";
            return $@"""DepotBuildConfig""
{{
    ""DepotID"" ""{depotId}""
    ""ContentRoot"" ""{root}""
    ""FileMapping""
    {{
        ""LocalPath"" ""*""
        ""DepotPath"" "".""
        ""recursive"" ""1""
    }}{exclusions}
}}";
        }

        internal static string SteamCmdArguments(IEnumerable<string> appScriptPaths, string username)
        {
            var arguments = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(username))
            {
                string name = username.Trim();
                arguments.Append("+login ").Append(name.IndexOf(' ') >= 0 ? Quote(name) : name).Append(' ');
            }

            foreach (string script in appScriptPaths)
            {
                arguments.Append("+run_app_build ").Append(Quote(script)).Append(' ');
            }

            arguments.Append("+quit");
            return arguments.ToString();
        }

        /// <summary>
        /// Runs SteamCMD from its own folder and writes its exit code beside the batch file for
        /// <see cref="SteamUploadWatcher"/>. Run by hand (without "auto") it waits for a key at the end.
        /// </summary>
        private static string UploadBatch(string title, SteamCmd.Location steamCmd, IEnumerable<string> appScripts, string username)
        {
            string arguments = SteamCmdArguments(appScripts, username).Replace("%", "%%");
            string safeTitle = Regex.Replace(title, @"[%&|<>^""]", "_");
            // The first step takes the start mark (SteamUploadWatcher.StartedMarkOf); a window that does not get it ends.
            return "@echo off\r\n" +
                   "mkdir \"%~dpn0.started\" 2>nul || exit /b 0\r\n" +
                   $"title SteamCMD upload - {safeTitle}\r\n" +
                   $"cd /d \"{steamCmd.Folder.Replace("%", "%%")}\"\r\n" +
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

        /// <summary>
        /// The macOS upload script, opened by Terminal. steamcmd.sh is run by its full path so the watcher can tell
        /// it is running; the exit code is written to a temp file and moved into place, so the watcher never reads
        /// a half-written one.
        /// </summary>
        private static string MacUploadScript(string title, SteamCmd.Location steamCmd, IEnumerable<string> appScripts, string username, string doneFile)
        {
            string safeTitle = Regex.Replace(title, @"[\x00-\x1f\x7f]", "_");
            string login = string.IsNullOrWhiteSpace(username) ? string.Empty : "+login " + SteamCmd.ShellQuote(username.Trim()) + " ";
            string builds = string.Concat(appScripts.Select(script => "+run_app_build " + SteamCmd.ShellQuote(script) + " "));
            string done = SteamCmd.ShellQuote(doneFile);
            string pending = SteamCmd.ShellQuote(doneFile + ".tmp");
            string started = SteamCmd.ShellQuote(SteamUploadWatcher.StartedMarkOf(doneFile));
            return "#!/bin/bash\n" +
                   $"mkdir {started} 2>/dev/null || exit 0\n" +
                   $"printf '\\033]0;%s\\007' {SteamCmd.ShellQuote("SteamCMD upload - " + safeTitle)}\n" +
                   $"cd {SteamCmd.ShellQuote(steamCmd.Folder)} || {{ echo 1 > {pending}; mv -f {pending} {done}; exit 1; }}\n" +
                   $"{SteamCmd.ShellQuote(steamCmd.SteamCmdPath)} {login}{builds}+quit\n" +
                   "RESULT=$?\n" +
                   $"echo \"$RESULT\" > {pending}\n" +
                   $"mv -f {pending} {done}\n" +
                   "echo\n" +
                   "echo 'SteamCMD has finished; Unity shows how the upload went. You can close this window.'\n" +
                   "exit $RESULT\n";
        }

        private static void Scan(string buildFolder, DepotUpload depot, SteamUploadRules rules)
        {
            var root = new ContentNode
            {
                Name = depot.ContentFolder.Length > 0 ? depot.ContentFolder : "content",
                IsDirectory = true
            };

            var excludedFiles = new Dictionary<string, LeftOut>(StringComparer.OrdinalIgnoreCase);
            int visited = 0;
            AddChildren(buildFolder, string.Empty, root, depot, rules, excludedFiles, ref visited);
            SortNodes(root);
            depot.LeftOut.AddRange(excludedFiles.Values);
            depot.LeftOut.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));

            depot.Root = root;
            depot.UploadBytes = root.Bytes;
            depot.UploadFileCount = root.FileCount;
            depot.UploadDirectoryCount = CountDirectories(root);
            foreach (LeftOut entry in depot.LeftOut)
            {
                depot.LeftOutBytes += entry.Bytes;
                depot.LeftOutFileCount += entry.FileCount;
            }
        }

        private static void AddChildren(string directory, string relative, ContentNode parent, DepotUpload preview, SteamUploadRules rules,
            Dictionary<string, LeftOut> excludedFiles, ref int visited)
        {
            string[] files;
            string[] directories;
            try
            {
                files = Directory.GetFiles(directory);
                directories = Directory.GetDirectories(directory);
            }
            catch (Exception exception)
            {
                preview.Warnings.Add($"{relative}: {exception.Message}");
                return;
            }

            foreach (string file in files)
            {
                Progress(ref visited, file);
                string name = Path.GetFileName(file);
                string childRelative = Combine(relative, name);
                long size;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch (Exception exception)
                {
                    preview.Warnings.Add($"{childRelative}: {exception.Message}");
                    continue;
                }

                if (rules.IsExcludedFile(childRelative, out string pattern))
                {
                    if (!excludedFiles.TryGetValue(pattern, out LeftOut entry))
                    {
                        excludedFiles[pattern] = entry = new LeftOut { RelativePath = pattern, Reason = "depot FileExclusion", Copied = true };
                    }

                    entry.Bytes += size;
                    entry.FileCount++;
                    continue;
                }

                parent.Children.Add(new ContentNode { Name = name, RelativePath = childRelative, Bytes = size, FileCount = 1 });
                parent.Bytes += size;
                parent.FileCount++;
            }

            foreach (string subdirectory in directories)
            {
                string name = Path.GetFileName(subdirectory);
                string childRelative = Combine(relative, name);
                if (rules.TrySkipFolder(name, out string marker))
                {
                    (long bytes, int count) = Measure(subdirectory, preview, ref visited);
                    preview.LeftOut.Add(new LeftOut { RelativePath = childRelative, Reason = $"folder name contains \"{marker}\"", Bytes = bytes, FileCount = count });
                    continue;
                }

                var child = new ContentNode { Name = name, RelativePath = childRelative, IsDirectory = true };
                AddChildren(subdirectory, childRelative, child, preview, rules, excludedFiles, ref visited);
                parent.Children.Add(child);
                parent.Bytes += child.Bytes;
                parent.FileCount += child.FileCount;
            }
        }

        private static (long Bytes, int Files) Measure(string root, DepotUpload preview, ref int visited)
        {
            long bytes = 0;
            int count = 0;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                try
                {
                    foreach (string file in Directory.GetFiles(current))
                    {
                        Progress(ref visited, file);
                        bytes += new FileInfo(file).Length;
                        count++;
                    }

                    foreach (string directory in Directory.GetDirectories(current))
                    {
                        pending.Push(directory);
                    }
                }
                catch (Exception exception)
                {
                    preview.Warnings.Add($"{current}: {exception.Message}");
                }
            }

            return (bytes, count);
        }

        private static void Progress(ref int visited, string path)
        {
            if (++visited % 200 == 0)
            {
                EditorUtility.DisplayProgressBar("Upload to Steam", "Scanning " + path, visited % 1000 / 1000f);
            }
        }

        private static void SortNodes(ContentNode node)
        {
            node.Children.Sort((a, b) => a.IsDirectory != b.IsDirectory
                ? a.IsDirectory ? -1 : 1
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (ContentNode child in node.Children)
            {
                if (child.IsDirectory)
                {
                    SortNodes(child);
                }
            }
        }

        private static int CountDirectories(ContentNode node)
        {
            int count = 0;
            foreach (ContentNode child in node.Children)
            {
                if (child.IsDirectory)
                {
                    count += 1 + CountDirectories(child);
                }
            }

            return count;
        }

        /// <summary>
        /// Puts a build's files into the staging folder, leaving out folders that never ship. Each file is a hard
        /// link to the build's own: instant, no extra disk space, and deleting the link leaves the build alone.
        /// Where a link cannot be made (another drive, a file system without links) the file is copied.
        /// </summary>
        private static void StageDirectory(string source, string destination, SteamUploadRules rules, ref int copied)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                string target = Path.Combine(destination, Path.GetFileName(file));
                if (!TryHardLink(file, target))
                {
                    File.Copy(file, target, true);
                    copied++;
                }
            }

            foreach (string subdirectory in Directory.GetDirectories(source))
            {
                string name = Path.GetFileName(subdirectory);
                if (!rules.TrySkipFolder(name, out _))
                {
                    StageDirectory(subdirectory, Path.Combine(destination, name), rules, ref copied);
                }
            }
        }

        /// <summary>Links <paramref name="target"/> to <paramref name="existing"/>; false when the system cannot, and the file is copied instead.</summary>
        private static bool TryHardLink(string existing, string target)
        {
            if (!hardLinksWork)
            {
                return false;
            }

            try
            {
                return SteamCmd.IsMac ? UnixLink(existing, target) == 0 : CreateHardLink(target, existing, IntPtr.Zero);
            }
            catch (Exception exception) when (exception is DllNotFoundException || exception is EntryPointNotFoundException)
            {
                // No link call on this system: copy everything, and stop asking.
                hardLinksWork = false;
                return false;
            }
        }

        private static bool hardLinksWork = true;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

        /// <summary>POSIX link(2), on macOS: 0 when the link was made.</summary>
        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int UnixLink(string existingPath, string newPath);

        private static string Combine(string relative, string name) => relative.Length == 0 ? name : relative + "/" + name;

        private static string Escape(string value) => (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string Quote(string value) => "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
    }
}
