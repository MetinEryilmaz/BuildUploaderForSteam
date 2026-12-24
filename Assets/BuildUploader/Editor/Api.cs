using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BuildUploader
{
    /// <summary>
    /// The whole tool for build scripts, CI jobs and AI agents driving the editor (through an MCP server's
    /// "run C#" tool, <c>unity command script eval</c>, or <c>-executeMethod</c>). Every call returns JSON, never
    /// opens a dialog, and returns at once: building and uploading carry on in the editor, and
    /// <see cref="Status"/> / <see cref="UploadStatus"/> tell how far they are. Start with <see cref="Help"/>.
    /// </summary>
    public static class Api
    {
        public const string ProductName = "Build Uploader for Steam";
        public const string Version = "1.6.1";

        /// <summary>Shown in the window, the setup and the docs: the tool is not Valve's, and Steam's names are Valve's trademarks.</summary>
        public const string Disclaimer =
            "Build Uploader for Steam is an independent tool. It is not made, endorsed or sponsored by Valve Corporation, nor affiliated with it. Steam, Steamworks and SteamCMD are trademarks and/or registered trademarks of Valve Corporation in the U.S. and/or other countries.";

        /// <summary>A guide to this API and the usual workflow, written for an agent's instructions.</summary>
        public static string Help() => HelpText;

        /// <summary>
        /// Everything an agent needs before acting: the config, its profiles and their problems, whether SteamCMD,
        /// the account and a saved login are ready, the running or last batch, the last upload, and next steps.
        /// </summary>
        /// <param name="config">Config asset path or name; empty uses the one the window uses.</param>
        public static string Status(string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            var status = new StatusJson
            {
                tool = ProductName,
                toolVersion = Version,
                unityVersion = Application.unityVersion,
                configs = ConfigPaths(),
                batch = Batch(),
                upload = Uploads(),
                download = Downloads(),
                steam = Setup(loaded),
                steamBuildHistory = SteamDepotVersions.History?.Describe() ?? "This copy of the tool has no build history source: the build each branch holds now is listed.",
                skills = SkillInstaller.List().Select(skill => new SkillJson
                {
                    name = skill.Name, description = skill.Description, installed = skill.Installed, upToDate = skill.UpToDate
                }).ToArray()
            };

            if (loaded == null)
            {
                status.nextSteps = new[]
                {
                    "Make a config: Api.CreateConfig(appName, appId, depotId, outputFolder, steamAccount) with the person's answers, " +
                    "or Api.OpenSetup() for the person to answer the setup's questions."
                };
                return ToJson(status);
            }

            status.config = AssetDatabase.GetAssetPath(loaded);
            status.version = loaded.VersionOrPlayerSettings;
            status.productName = PlayerSettings.productName;
            status.outputFolder = loaded.ResolvedOutputRoot;
            status.uploadAfterBatch = loaded.UploadAfterBatch;
            status.previewUploads = loaded.PreviewUploads;
            status.apps = loaded.Apps.Where(app => app != null).Select(app => new AppJson
            {
                name = app.Name,
                appId = app.AppId,
                setLiveBranch = app.SetLiveBranch,
                depots = app.Depots.Where(depot => depot != null)
                    .Select(depot => new AppDepotJson { platform = SteamPlatforms.Name(depot.Platform), depotId = app.ResolveDepotId(depot) }).ToArray(),
                problems = SteamBuildConfig.AppProblems(app).ToArray()
            }).ToArray();
            status.buildTypes = BuildTypesInfo(loaded);
            status.profiles = loaded.Profiles.Where(profile => profile != null).Select(profile => Profile(loaded, profile)).ToArray();
            status.actionProblems = loaded.ActionProblems().ToArray();
            List<SteamBuildInfo> builds = SortedBuilds(loaded);
            status.builds = builds.Count;
            status.latestBuild = builds.Count > 0 ? builds[0].FullPath : string.Empty;
            status.nextSteps = NextSteps(loaded, status.steam, builds).ToArray();
            return ToJson(status);
        }

        /// <summary>Every config asset in the project, by path.</summary>
        public static string ListConfigs() => ToJson(new ListJson { items = ConfigPaths() });

        /// <summary>
        /// The finished builds in the config's output folder, newest first, and the kept reports: deleted builds
        /// whose size report was kept, which can be compared with but not uploaded.
        /// </summary>
        public static string ListBuilds(string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            List<SteamBuildInfo> kept = SteamBuildInfo.Scan(loaded.ResolvedOutputRoot, true);
            SteamBuildInfo.Sort(kept, SteamBuildInfo.SortMode.Newest);
            return ToJson(new BuildsJson
            {
                builds = SortedBuilds(loaded).Select(BuildEntry).ToArray(),
                keptReports = kept.Select(BuildEntry).ToArray()
            });
        }

        /// <summary>
        /// One build's size, as the Reports tab shows it: what it uploads, its files by group (game content, code,
        /// engine, plugins…), its source assets by type (textures, models, audio…) when the batch saved them, and
        /// its largest files and source assets.
        /// </summary>
        /// <param name="build">"latest", a folder name, a profile label or a path; kept reports by folder name or path.</param>
        /// <param name="top">How many of the largest files and assets to list; 0 lists them all.</param>
        public static string BuildReport(string build = "latest", int top = 10, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            SteamBuildInfo found = FindBuild(loaded, build, out string error, true);
            if (found == null)
            {
                return Fail(error);
            }

            BuildSizeReportData report = BuildSizeReport.ReadOrWrite(found.FullPath, new SteamUploadRules(loaded));
            List<SizeCategory> types = BuildSizeCategories.ByAssetType(report.Packed);
            long assetBytes = types.Sum(type => type.Bytes);
            return ToJson(new ReportJson
            {
                build = found.FolderName,
                version = found.Manifest.Version,
                reportOnly = found.IsReportOnly,
                uploadBytes = report.UploadBytes,
                uploadText = ByteSize.Format(report.UploadBytes),
                files = report.Files.Count,
                excludedBytes = report.ExcludedBytes,
                excludedFiles = report.Excluded.Count,
                playerDataBytes = BuildSizeCompare.Total(report.Packs),
                sourceAssetsSaved = report.HasPackedAssets,
                sourceAssets = report.Packed.Count,
                groups = BuildSizeCategories.ByFileGroup(report.Files).Select(group => Category(group, report.UploadBytes)).ToArray(),
                assetTypes = types.Select(type => Category(type, assetBytes)).ToArray(),
                largestFiles = Entries(report.Files, top),
                largestAssets = Entries(report.Packed, top)
            });
        }

        private static CategoryJson Category(SizeCategory category, long whole) => new()
        {
            name = category.Name,
            bytes = category.Bytes,
            count = category.Count,
            share = whole > 0 ? Math.Round(100d * category.Bytes / whole, 1) : 0
        };

        private static EntryJson[] Entries(List<BuildSizeReportEntry> entries, int top) =>
            (top > 0 ? entries.Take(top) : entries).Select(entry => new EntryJson { path = entry.Path, bytes = entry.Bytes }).ToArray();

        private static CategoryPairJson[] Pairs(List<SizeCategory> current, List<SizeCategory> other, string[] order) =>
            BuildSizeCategories.Pair(current, other, order)
                .Select(pair => new CategoryPairJson { name = pair.Name, bytes = pair.Bytes, comparedBytes = pair.OtherBytes, change = pair.Bytes - pair.OtherBytes })
                .ToArray();

        /// <summary>
        /// Deletes a build for good. With <paramref name="keepReport"/> (the default) only its size report stays,
        /// listed under keptReports by <see cref="ListBuilds"/> and still comparable; false deletes the whole folder.
        /// A kept report is deleted by its folder name too. Ask the person first: this cannot be undone.
        /// </summary>
        /// <param name="build">The build's folder name or path. "latest" and profile labels are refused: name one build.</param>
        public static string DeleteBuild(string build, bool keepReport = true, string config = null)
        {
            if (SteamBuildRunner.IsRunning)
            {
                return Fail("A batch is building: wait until it ends.");
            }

            if (SteamUploadWatcher.IsWatching)
            {
                return Fail("An upload is running: wait until Api.UploadStatus() says it ended.");
            }

            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            string wanted = build?.Trim() ?? string.Empty;
            if (wanted.Length == 0 || string.Equals(wanted, "latest", StringComparison.OrdinalIgnoreCase))
            {
                return Fail("Name the build to delete by its folder name or path; \"latest\" is not taken here.");
            }

            SteamBuildInfo found = FindBuild(loaded, wanted, out string error, true);
            if (found == null)
            {
                return Fail(error);
            }

            if (!string.Equals(found.FolderName, wanted, StringComparison.OrdinalIgnoreCase) && !Directory.Exists(wanted))
            {
                return Fail($"\"{wanted}\" names a profile, not one build: give a folder name, such as {found.FolderName}.");
            }

            bool done = SteamUploadService.TryDelete(found, out string message, false, keepReport, new SteamUploadRules(loaded));
            return done ? Ok(message) : Fail(message);
        }

        /// <summary>
        /// What changed between two builds: upload size, file counts, and the build files, player data and source
        /// assets that grew, shrank, came or went, biggest change first. A plus means <paramref name="build"/> is bigger.
        /// </summary>
        /// <param name="build">"latest", a folder name, a profile label or a path; kept reports count by folder name or path.</param>
        /// <param name="compareWith">The build or kept report to compare with, named the same ways; empty is the build before it (same app and profile).</param>
        /// <param name="top">How many changes each list holds; 0 lists them all.</param>
        public static string CompareBuilds(string build = "latest", string compareWith = null, int top = 20, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            SteamBuildInfo picked = FindBuild(loaded, build, out string error, true);
            if (picked == null)
            {
                return Fail(error);
            }

            SteamBuildInfo other;
            bool chosen = !string.IsNullOrWhiteSpace(compareWith);
            if (chosen)
            {
                other = FindBuild(loaded, compareWith, out error, true);
                if (other == null)
                {
                    return Fail(error);
                }
            }
            else
            {
                string previous = SteamBuildInfo.FindPrevious(picked.FullPath);
                other = previous.Length > 0 ? SteamBuildInfo.TryRead(previous) : null;
                if (other == null)
                {
                    return Fail($"There is no build before {picked.FolderName}: name one to compare with.");
                }
            }

            if (string.Equals(Path.GetFullPath(picked.FullPath), Path.GetFullPath(other.FullPath), StringComparison.OrdinalIgnoreCase))
            {
                return Fail($"Both name {picked.FolderName}: name two different builds.");
            }

            var rules = new SteamUploadRules(loaded);
            BuildSizeReportData report = BuildSizeReport.ReadOrWrite(picked.FullPath, rules);
            BuildSizeReportData otherReport = BuildSizeReport.ReadOrWrite(other.FullPath, rules);
            bool sourceAssets = report.HasPackedAssets && otherReport.HasPackedAssets;
            long change = report.UploadBytes - otherReport.UploadBytes;
            return ToJson(new CompareJson
            {
                build = picked.FolderName,
                comparedWith = other.FolderName,
                comparedWithBuildBefore = !chosen,
                uploadBytes = report.UploadBytes,
                comparedUploadBytes = otherReport.UploadBytes,
                uploadChange = change,
                uploadChangeText = ByteSize.FormatSigned(change),
                files = report.Files.Count,
                comparedFiles = otherReport.Files.Count,
                excludedBytes = report.ExcludedBytes,
                comparedExcludedBytes = otherReport.ExcludedBytes,
                groups = Pairs(BuildSizeCategories.ByFileGroup(report.Files), BuildSizeCategories.ByFileGroup(otherReport.Files), BuildSizeCategories.FileGroups),
                assetTypes = sourceAssets
                    ? Pairs(BuildSizeCategories.ByAssetType(report.Packed), BuildSizeCategories.ByAssetType(otherReport.Packed), BuildSizeCategories.AssetTypes)
                    : Array.Empty<CategoryPairJson>(),
                buildFiles = ChangeList(report.Files, otherReport.Files, top),
                playerData = ChangeList(report.Packs, otherReport.Packs, top),
                sourceAssetsCompared = sourceAssets,
                sourceAssets = sourceAssets ? ChangeList(report.Packed, otherReport.Packed, top) : new ChangeListJson(),
                note = sourceAssets ? string.Empty : "Source assets are compared only when both builds were made by the batch, which saves their list."
            });
        }

        private static ChangeListJson ChangeList(List<BuildSizeReportEntry> current, List<BuildSizeReportEntry> other, int top)
        {
            List<BuildSizeChange> changes = BuildSizeCompare.Changes(current, other);
            long net = BuildSizeCompare.Net(changes);
            return new ChangeListJson
            {
                changed = changes.Count,
                grown = changes.Count(change => change.Kind == SizeChangeKind.Grown),
                shrunk = changes.Count(change => change.Kind == SizeChangeKind.Shrunk),
                added = changes.Count(change => change.Kind == SizeChangeKind.Added),
                removed = changes.Count(change => change.Kind == SizeChangeKind.Removed),
                net = net,
                netText = ByteSize.FormatSigned(net),
                items = (top > 0 ? changes.Take(top) : changes).Select(change => new ChangeJson
                {
                    path = change.Path,
                    kind = change.Kind.ToString(),
                    before = change.Before,
                    after = change.After,
                    change = change.Delta
                }).ToArray()
            };
        }

        /// <summary>
        /// Starts a batch. Returns as soon as it has started; poll <see cref="Status"/> until batch.running is false,
        /// then read batch.last. Scripts are reloaded during a batch when a profile overrides source code; the
        /// batch carries on by itself.
        /// </summary>
        /// <param name="profiles">Profile labels, comma-separated; empty builds the profiles that are on.</param>
        /// <param name="force">Build even when the profiles have problems.</param>
        /// <param name="saveOpenScenes">Save modified open scenes first; false refuses to build while any are modified.</param>
        public static string Build(string profiles = null, string config = null, bool force = false, bool saveOpenScenes = true)
        {
            if (SteamBuildRunner.IsRunning)
            {
                return Fail("A batch is already building. Poll Api.Status() or call Api.Cancel().");
            }

            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            List<SteamBuildProfile> queued;
            if (string.IsNullOrWhiteSpace(profiles))
            {
                queued = loaded.Profiles.Where(profile => profile is { Enabled: true }).ToList();
            }
            else
            {
                queued = new List<SteamBuildProfile>();
                foreach (string label in profiles.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0))
                {
                    SteamBuildProfile profile = loaded.FindProfile(label);
                    if (profile == null)
                    {
                        return Fail($"No profile labelled \"{label}\". Profiles: {string.Join(", ", loaded.Profiles.Select(each => each.Label))}.");
                    }

                    queued.Add(profile);
                }
            }

            if (queued.Count == 0)
            {
                return Fail("No profile is on. Pass profile labels, such as Api.Build(\"Release\").");
            }

            List<string> problems = Problems(loaded, queued);
            if (problems.Count > 0 && !force)
            {
                return Fail("The profiles have problems; fix them, or pass force: true to build anyway.", problems);
            }

            if (!SaveScenes(saveOpenScenes, out string sceneError))
            {
                return Fail(sceneError);
            }

            AssetDatabase.SaveAssets();
            List<string> warnings = Warnings(loaded, queued);
            string note = warnings.Count > 0 ? " Warning: " + string.Join(" ", warnings) : string.Empty;
            bool started = SteamBuildRunner.Start(loaded, queued);
            return started
                ? Ok($"Building {queued.Count} profile(s): {string.Join(", ", queued.Select(profile => profile.Label))}. Poll Api.Status() until batch.running is false.{note}", problems)
                : Fail(SteamBuildRunner.Step);
        }

        /// <summary>Cancels the running batch and puts the project back.</summary>
        public static string Cancel()
        {
            if (!SteamBuildRunner.IsRunning)
            {
                return Ok("No batch is building.");
            }

            SteamBuildRunner.Cancel();
            return Ok("Batch cancelled; overrides and the Build Profile were put back.");
        }

        /// <summary>What an upload of a build would do, without doing it: files, size, scripts, and anything blocking it.</summary>
        /// <param name="build">"latest", a profile label (its newest build), a folder name or a full path.</param>
        /// <param name="together">Send the app's other platforms' builds of the same version and build type with it, as one Steam build.</param>
        /// <param name="branch">For this look only: the beta branch the upload would be set live on, in place of the app's own. Empty sets nothing live; null keeps the app's.</param>
        public static string PreviewUpload(string build = "latest", string config = null, string description = null, bool together = true, string branch = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            SteamBuildInfo info = FindBuild(loaded, build, out string error);
            if (info == null)
            {
                return Fail(error);
            }

            List<SteamBuildInfo> builds = together ? SteamUploadService.WithCompanions(new[] { info }, loaded) : new List<SteamBuildInfo> { info };
            if (builds.Count == 0)
            {
                builds.Add(info);
            }

            SteamUploadService.Preview preview = SteamUploadService.CreatePreview(builds, loaded, description, SetLiveFor(info, branch));
            return ToJson(new PreviewJson
            {
                ok = true,
                canUpload = preview.CanUpload,
                blocker = preview.Blocker,
                build = info.FullPath,
                appId = info.AppId,
                depotId = info.DepotId,
                setLive = preview.Apps.Count > 0 ? preview.Apps[0].SetLive : string.Empty,
                description = preview.Apps.Count > 0 ? preview.Apps[0].Description : preview.Description,
                previewOnly = preview.PreviewOnly,
                account = preview.SteamUsername,
                login = SteamCmd.SavedLogin(preview.SteamCmdLocation, preview.SteamUsername).ToString(),
                uploadBytes = preview.UploadBytes,
                uploadSize = ByteSize.Format(preview.UploadBytes),
                uploadFiles = preview.UploadFileCount,
                leftOutBytes = preview.LeftOutBytes,
                depots = preview.Depots.Select(depot => new DepotJson
                {
                    build = depot.Build.FullPath,
                    appId = depot.Build.AppId,
                    depotId = depot.DepotId,
                    platform = depot.Platform,
                    buildType = depot.Build.BuildType,
                    version = depot.Build.Version,
                    uploadBytes = depot.UploadBytes,
                    uploadFiles = depot.UploadFileCount,
                    leftOut = depot.LeftOut.Select(entry => $"{entry.RelativePath} ({entry.Reason}, {entry.FileCount} files)").ToArray(),
                    depotVdf = depot.DepotVdf
                }).ToArray(),
                missingDepots = preview.Apps.SelectMany(app => app.Missing).ToArray(),
                missing = preview.MissingDepots.Select(Missing).ToArray(),
                notes = preview.Notes.Concat(preview.Infos).Distinct().ToArray(),
                warnings = preview.Warnings.ToArray(),
                appVdf = string.Join("\n\n", preview.Apps.Select(app => app.AppVdf))
            });
        }

        /// <summary>
        /// Uploads a build: stages it and opens SteamCMD in its own window. Returns once SteamCMD is open; poll
        /// <see cref="UploadStatus"/> until state is no longer Uploading.
        /// </summary>
        /// <param name="build">"latest", a profile label (its newest build), a folder name or a full path.</param>
        /// <param name="description">Shown on the Steamworks builds page; empty uses the folder name.</param>
        /// <param name="previewOnly">True checks the upload without sending it; null keeps the config's setting.</param>
        /// <param name="endRunningSteamCmd">End a SteamCMD already running from the same folder instead of refusing.</param>
        /// <param name="allowPasswordPrompt">Upload even when SteamCMD keeps no login, so its window will wait for a person to type the password.</param>
        /// <param name="together">Send the app's other platforms' builds of the same version and build type with it, as one Steam build.</param>
        /// <param name="requireAllDepots">
        /// Refuse unless every depot of the app ends up in the Steam build that goes live: sent with this upload, or
        /// known to be kept by Steam from the build of the branch it is set live on. A depot the tool cannot tell
        /// about refuses too, and so does a missing depot when the upload names no branch.
        /// </param>
        /// <param name="branch">
        /// For this upload only: the beta branch it is set live on, in place of the app's own in the config, which
        /// is not changed. Empty sets nothing live; null keeps the app's. Never "default" or "public". Steam merges
        /// an upload that is set live on a branch with the build that branch had: depots the upload lacks are kept.
        /// </param>
        public static string Upload(string build = "latest", string config = null, string description = null, bool? previewOnly = null,
            bool endRunningSteamCmd = false, bool allowPasswordPrompt = false, bool together = true, bool requireAllDepots = false, string branch = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            if (SteamBuildRunner.IsRunning)
            {
                return Fail("A batch is building; upload once it is done.");
            }

            if (SteamDepotDownload.IsDownloading)
            {
                return Fail("A depot is being downloaded from Steam; upload once Api.DownloadStatus() says it is done.");
            }

            SteamBuildInfo info = FindBuild(loaded, build, out string error);
            if (info == null)
            {
                return Fail(error);
            }

            SteamCmd.Location steamCmd = SteamCmd.Find();
            if (!steamCmd.Success)
            {
                return Fail(steamCmd.Message);
            }

            if (SteamCmd.IsBusy)
            {
                return Fail("SteamCMD is still downloading; poll Api.Status() until steam.busy is false.");
            }

            string account = SteamBuildUserSettings.instance.SteamUsername;
            if (!allowPasswordPrompt && SteamCmd.SavedLogin(steamCmd, account) == SteamCmd.LoginState.NotSaved)
            {
                return Fail($"SteamCMD keeps no login for \"{account}\", so its window would wait for a password.{SteamCmd.LoginClearedHint} A person has to log in once: " +
                            "Api.OpenLogin() opens SteamCMD for that. Or pass allowPasswordPrompt: true.");
            }

            if (SteamCmd.IsRunning(steamCmd.SteamCmdPath) && !endRunningSteamCmd)
            {
                return Fail("SteamCMD is already running from this folder (an upload or login still going). Wait, or pass endRunningSteamCmd: true.");
            }

            bool keep = loaded.PreviewUploads;
            if (previewOnly.HasValue)
            {
                loaded.PreviewUploads = previewOnly.Value;
            }

            try
            {
                List<SteamBuildInfo> builds = together ? SteamUploadService.WithCompanions(new[] { info }, loaded) : new List<SteamBuildInfo> { info };
                if (builds.Count == 0)
                {
                    builds.Add(info);
                }

                Dictionary<uint, string> setLive = SetLiveFor(info, branch);
                string branchProblem = SteamBuildConfig.BranchProblem(branch);
                if (branchProblem.Length > 0)
                {
                    return Fail(branchProblem);
                }

                List<SteamUploadService.MissingDepot> lacking = SteamUploadService.MissingDepots(builds, loaded, setLive);
                List<string> missing = lacking.Where(each => !each.Kept).Select(each => each.Note).ToList();
                List<SteamUploadService.MissingDepot> kept = lacking.Where(each => each.Kept).ToList();
                bool unknown = lacking.Any(each => each.Outcome == SteamUploadService.MissingOutcome.Unknown);
                bool lost = lacking.Any(each => each.Outcome == SteamUploadService.MissingOutcome.Lost);
                if (requireAllDepots && missing.Count > 0)
                {
                    return Fail(lost ? "Not uploaded: the Steam build would lack a platform, and so does the build of the branch it would go live on (requireAllDepots). See problems."
                        : unknown ? "Not uploaded: the tool cannot tell whether the branch's build holds the depots this upload lacks (requireAllDepots). See problems."
                        : "Not uploaded: the upload lacks a platform and names no branch whose build could supply it (requireAllDepots). See problems.", missing);
                }

                bool started = SteamUploadService.TryUpload(builds, loaded, description, out string message, askBeforeEndingSteamCmd: false, setLive: setLive);
                if (!started)
                {
                    return Fail(message);
                }

                string keeps = kept.Count == 0 || loaded.PreviewUploads ? string.Empty
                    : $" Steam keeps {string.Join(" and ", kept.Select(each => $"the {each.PlatformName} depot {each.DepotId}"))} as {kept[0].Branch} has now, in a merged build: UploadStatus names that build.";
                string warning = missing.Count == 0 ? string.Empty
                    : lost ? " WARNING: this Steam build lacks a platform, and so does the build of the branch it goes live on; see problems."
                    : unknown ? " WARNING: this upload lacks a platform, and the tool cannot tell whether the branch's build holds it; see problems."
                    : " NOTE: this upload lacks a platform and sets nothing live. Steam merges it with a branch's build when a person sets it live on Steamworks; see problems.";
                return Ok(message + " Poll Api.UploadStatus() until state is not Uploading." + keeps + warning, missing);
            }
            finally
            {
                loaded.PreviewUploads = keep;
            }
        }

        /// <summary>The upload in progress, or how the last one ended: state Uploading, Succeeded, Failed or Unconfirmed.</summary>
        public static string UploadStatus() => ToJson(Uploads());

        /// <summary>
        /// The versions of an app's depots that Steam holds, to pick one for <see cref="DownloadDepot"/>: the build
        /// each branch has now (asked through SteamCMD with the saved login), and the app's last 10 builds when a
        /// Steamworks Web API key is saved on this machine. Asking takes 10 to 60 seconds: the first call, or
        /// <paramref name="refresh"/>, starts it and returns state Fetching; call again until state is Ready or Failed.
        /// Nothing on Steam is changed.
        /// </summary>
        /// <param name="app">The app's name or App ID; empty when the config has one app, or with <paramref name="depotId"/>.</param>
        /// <param name="depotId">List only this depot's versions; 0 lists every depot's.</param>
        /// <param name="refresh">Ask Steam again even when it already answered in this editor session.</param>
        public static string ListSteamBuilds(string app = null, uint depotId = 0, bool refresh = false, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            SteamApp steamApp = FindApp(loaded, app, depotId, out string error);
            if (steamApp == null)
            {
                return Fail(error);
            }

            SteamDepotListing listing = SteamDepotVersions.Get(steamApp.AppId);
            bool asked = false;
            if (refresh || listing.State == SteamDepotListing.ListingState.None)
            {
                if (!SteamDepotVersions.Refresh(steamApp.AppId, out string message))
                {
                    // Still being asked for this app is not a failure: the answer is on its way.
                    if (listing.State != SteamDepotListing.ListingState.Fetching)
                    {
                        return Fail(message);
                    }
                }
                else
                {
                    asked = true;
                    listing = SteamDepotVersions.Get(steamApp.AppId);
                }
            }

            List<SteamBuildInfo> builds = SteamBuildInfo.Scan(loaded.ResolvedOutputRoot);
            return ToJson(new SteamBuildsJson
            {
                ok = true,
                app = steamApp.Name,
                appId = steamApp.AppId,
                state = listing.State.ToString(),
                message = asked ? listing.Message + " Call Api.ListSteamBuilds() again in a few seconds, until state is Ready or Failed." : listing.Message,
                fetchedAt = listing.FetchedAt,
                source = listing.Source,
                history = SteamDepotVersions.History?.Describe() ?? string.Empty,
                branches = (listing.Branches ?? new List<string>()).ToArray(),
                versions = (depotId == 0 ? listing.Versions : listing.Of(depotId)).Select(version => new SteamVersionJson
                {
                    depotId = version.DepotId,
                    platform = SteamPlatforms.Name(steamApp.FindDepot(version.DepotId)?.Platform),
                    manifestId = version.ManifestId,
                    buildId = version.BuildId,
                    branches = version.Branches.ToArray(),
                    description = version.Description,
                    at = version.At,
                    bytes = version.Bytes,
                    size = version.Bytes > 0 ? ByteSize.FormatDecimal(version.Bytes) : string.Empty,
                    downloadBytes = version.DownloadBytes,
                    downloadSize = version.DownloadBytes > 0 ? ByteSize.FormatDecimal(version.DownloadBytes) : string.Empty,
                    inConfig = steamApp.FindDepot(version.DepotId) != null,
                    downloadedFolder = SteamDepotDownload.FindDownloaded(loaded, version.AppId, version.DepotId, version.ManifestId, builds)?.FullPath ?? string.Empty
                }).ToArray()
            });
        }

        /// <summary>
        /// Downloads one version of a depot from Steam into the builds folder, so it goes up again with another
        /// platform's build as one Steam build that holds every platform. SteamCMD does it in its own window with
        /// the saved login. Returns once SteamCMD is open; poll <see cref="DownloadStatus"/> until state is not
        /// Downloading. When that version is in the builds folder already, nothing is downloaded: it is only paired
        /// with <paramref name="forBuild"/>. Nothing on Steam is changed.
        /// </summary>
        /// <param name="depotId">The depot to download: one of the app's depots with no build (PreviewUpload's missing).</param>
        /// <param name="manifestId">The depot version, from <see cref="ListSteamBuilds"/> or the Steamworks Builds page. Or name it by <paramref name="buildId"/> or <paramref name="branch"/>.</param>
        /// <param name="buildId">The Steam build to take the depot's version from, as <see cref="ListSteamBuilds"/> lists it.</param>
        /// <param name="branch">The branch whose current version to take, as <see cref="ListSteamBuilds"/> lists it; with no version named at all, "public" (the default branch).</param>
        /// <param name="forBuild">The build it goes up with: "latest" (the newest build made here), a profile label, a folder name or a path.</param>
        /// <param name="keep">True keeps the downloaded folder in the builds folder; false deletes it once an upload it was part of has gone up.</param>
        /// <param name="endRunningSteamCmd">End a SteamCMD already running from the same folder instead of refusing.</param>
        /// <param name="allowPasswordPrompt">Download even when SteamCMD keeps no login, so its window will wait for a person to type the password.</param>
        public static string DownloadDepot(uint depotId, string manifestId = null, string buildId = null, string branch = null, string forBuild = "latest",
            bool keep = true, string app = null, string config = null, bool endRunningSteamCmd = false, bool allowPasswordPrompt = false)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            if (depotId == 0)
            {
                return Fail("Name the depot: depotId, one of PreviewUpload's missing depots.");
            }

            SteamApp steamApp = FindApp(loaded, app, depotId, out string error);
            if (steamApp == null)
            {
                return Fail(error);
            }

            if (steamApp.FindDepot(depotId) == null)
            {
                return Fail($"Depot {depotId} is not one of {steamApp.Name}'s depots on the Settings tab. Its depots: " +
                            string.Join(", ", steamApp.Depots.Where(depot => depot != null).Select(depot => $"{steamApp.ResolveDepotId(depot)} ({SteamPlatforms.Name(depot.Platform)})")) + ".");
            }

            SteamBuildInfo pair = FindBuild(loaded, forBuild, out error);
            if (pair == null)
            {
                return Fail(error);
            }

            if (pair.AppId != steamApp.AppId)
            {
                return Fail($"{pair.FolderName} is a build of app {pair.AppId}, but depot {depotId} belongs to app {steamApp.AppId}. One Steam build holds one app's depots.");
            }

            if (pair.DepotId == depotId && !pair.FromSteam)
            {
                return Fail($"{pair.FolderName} already goes to depot {depotId}: there is nothing to download for it. Name the depot that has no build.");
            }

            SteamDepotVersion picked = null;
            string manifest = (manifestId ?? string.Empty).Trim();
            SteamDepotListing listing = SteamDepotVersions.Get(steamApp.AppId);
            if (manifest.Length > 0)
            {
                if (!SteamDepotVersions.IsId(manifest))
                {
                    return Fail("manifestId is digits only, as Api.ListSteamBuilds() and the Steamworks Builds page show it.");
                }

                picked = listing.Of(depotId).FirstOrDefault(version => version.ManifestId == manifest);
            }
            else
            {
                if (listing.State != SteamDepotListing.ListingState.Ready)
                {
                    return Fail(listing.State == SteamDepotListing.ListingState.Fetching
                        ? "Steam is still being asked for the app's builds: call Api.ListSteamBuilds() until state is Ready, then download."
                        : "Ask Steam for the app's builds first: Api.ListSteamBuilds(depotId: " + depotId + "), until state is Ready. Or pass a manifestId.");
                }

                string wantedBuild = (buildId ?? string.Empty).Trim();
                string wantedBranch = string.IsNullOrWhiteSpace(branch) ? "public" : branch.Trim();
                if (string.Equals(wantedBranch, "default", StringComparison.OrdinalIgnoreCase))
                {
                    wantedBranch = "public";
                }

                picked = wantedBuild.Length > 0
                    ? listing.Of(depotId).FirstOrDefault(version => version.BuildId == wantedBuild)
                    : listing.Of(depotId).FirstOrDefault(version => version.Branches.Contains(wantedBranch, StringComparer.OrdinalIgnoreCase));
                if (picked == null)
                {
                    return Fail((wantedBuild.Length > 0
                                    ? $"Steam build {wantedBuild} is not among the listed versions of depot {depotId}."
                                    : $"No listed version of depot {depotId} is live on branch \"{wantedBranch}\".") +
                                " Api.ListSteamBuilds(depotId: " + depotId + ") lists them; a manifestId from the Steamworks Builds page works too.");
                }

                manifest = picked.ManifestId;
            }

            SteamCmd.Location steamCmd = SteamCmd.Find();
            string account = SteamBuildUserSettings.instance.SteamUsername;
            if (steamCmd.Success && !allowPasswordPrompt && SteamCmd.SavedLogin(steamCmd, account) == SteamCmd.LoginState.NotSaved)
            {
                return Fail($"SteamCMD keeps no login for \"{account}\", so its window would wait for a password.{SteamCmd.LoginClearedHint} A person has to log in once: " +
                            "Api.OpenLogin() opens SteamCMD for that. Or pass allowPasswordPrompt: true.");
            }

            var request = new DepotDownloadRequest
            {
                AppId = steamApp.AppId,
                DepotId = depotId,
                ManifestId = manifest,
                BuildId = picked?.BuildId ?? (buildId ?? string.Empty).Trim(),
                Branch = picked == null ? string.Empty : string.Join(", ", picked.Branches),
                Description = picked?.Description ?? string.Empty,
                Bytes = picked?.Bytes ?? 0,
                PairVersion = pair.FromSteam ? pair.Manifest.PairVersion : pair.Version,
                PairBuildType = pair.FromSteam ? pair.Manifest.PairBuildType : pair.BuildType,
                DeleteAfterUpload = !keep
            };

            bool started = SteamDepotDownload.Start(loaded, request, out string message, endRunningSteamCmd);
            if (!started)
            {
                return Fail(message);
            }

            return Ok(SteamDepotDownload.IsDownloading
                ? message + " Poll Api.DownloadStatus() until last.state is not Downloading, then Api.PreviewUpload() and Api.Upload()."
                : message + " Next: Api.PreviewUpload(), then Api.Upload().");
        }

        /// <summary>The depot download in progress, or how the last one ended: state Downloading, Succeeded, Failed or Cancelled.</summary>
        public static string DownloadStatus() => ToJson(Downloads());

        /// <summary>Ends the depot download in progress. What SteamCMD had fetched stays in its folder, so the same download picks up from there.</summary>
        public static string CancelDownload() => SteamDepotDownload.Cancel(out string message) ? Ok(message) : Fail(message);

        /// <summary>
        /// Copies the tool's skills for AI coding agents (a SKILL.md per task: set up, build, upload, send a missing
        /// platform's depot again, reports, delete builds, build types) into the project, where an agent finds them.
        /// </summary>
        /// <param name="folder">Where to: a path under the project folder or a full path; empty means .claude/skills, where Claude Code reads a project's skills.</param>
        /// <param name="overwrite">Replace a skill of the same name that is there and differs; false keeps it.</param>
        public static string InstallSkills(string folder = null, bool overwrite = true)
        {
            bool installed = SkillInstaller.Install(folder, overwrite, out string message, out List<string> written);
            return ToJson(new SkillsJson
            {
                ok = installed,
                message = message,
                folder = SkillInstaller.TargetFolder(folder),
                written = written.ToArray(),
                skills = SkillInstaller.List(folder).Select(skill => new SkillJson
                {
                    name = skill.Name, description = skill.Description, installed = skill.Installed, upToDate = skill.UpToDate
                }).ToArray()
            });
        }

        /// <summary>Sets the version the next batch stamps on Player Settings and the builds.</summary>
        public static string SetVersion(string version, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            Undo.RecordObject(loaded, "Set build version");
            loaded.BundleVersion = (version ?? string.Empty).Trim();
            EditorUtility.SetDirty(loaded);
            AssetDatabase.SaveAssets();
            return Ok($"Version set to {loaded.VersionOrPlayerSettings}.");
        }

        /// <summary>Turns a profile on or off for "build the profiles that are on".</summary>
        public static string SetProfileEnabled(string profile, bool enabled, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            SteamBuildProfile found = loaded != null ? loaded.FindProfile(profile) : null;
            if (found == null)
            {
                return Fail($"No profile labelled \"{profile}\".");
            }

            Undo.RecordObject(loaded, "Turn profile " + (enabled ? "on" : "off"));
            found.Enabled = enabled;
            EditorUtility.SetDirty(loaded);
            AssetDatabase.SaveAssets();
            return Ok($"{found.Label} is {(enabled ? "on" : "off")}.");
        }

        /// <summary>
        /// Uses a SteamCMD of your own instead of the tool's: a folder holding steamcmd.exe (steamcmd.sh on macOS), or the Steamworks SDK's
        /// tools/ContentBuilder. Empty goes back to the tool's own SteamCMD.
        /// </summary>
        public static string SetSteamCmdFolder(string folder = null)
        {
            if (!SteamCmd.UseOwn(folder, out string message))
            {
                return Fail(message);
            }

            SteamCmd.Location steamCmd = SteamCmd.Find();
            return steamCmd.Success ? Ok(message) : Fail(steamCmd.Message);
        }

        /// <summary>
        /// Shares one SteamCMD, and its login, between every Unity project on this machine (share: true), or gives
        /// each project its own again (false). Sharing moves this project's SteamCMD, with its login, to the shared
        /// folder when nothing is there yet. Off unless turned on. Ask the person first: it affects their other projects.
        /// </summary>
        public static string ShareSteamCmd(bool share = true)
        {
            bool done = SteamCmd.SetShared(share, out string message);
            return done ? Ok(message) : Fail(message);
        }

        /// <summary>Sets the Steam account that uploads. Kept per user, never in the shared config; projects without one use the last set on this machine.</summary>
        public static string SetSteamAccount(string username)
        {
            if (!SteamCmd.IsValidUsername(username))
            {
                return Fail("Not a Steam account name: letters, digits, _ . @ or -.");
            }

            SteamBuildUserSettings.instance.SteamUsername = username;
            return Ok($"Steam account set to {username.Trim()}.");
        }

        /// <summary>
        /// Downloads SteamCMD (about 3 MB) from Valve into the tool's own folder; poll Status() until steam.busy is
        /// false. SteamCMD updates itself every time it runs, starting with the login.
        /// </summary>
        public static string InstallSteamCmd()
        {
            bool started = SteamCmd.Install(out string message);
            return started ? Ok(message.TrimEnd('.') + ". Poll Api.Status() until steam.busy is false.") : Fail(message);
        }

        /// <summary>
        /// Opens SteamCMD in its own window to log in once. A person has to type the password and Steam Guard code
        /// there; after that, uploads need nobody.
        /// </summary>
        public static string OpenLogin()
        {
            bool opened = SteamCmd.OpenLogin(SteamCmd.Find(), SteamBuildUserSettings.instance.SteamUsername, out string message);
            return opened ? Ok(message + " A person has to finish this login.") : Fail(message);
        }

        /// <summary>Ends any SteamCMD running from the tool's folder, such as an upload stuck at a password prompt.</summary>
        public static string EndSteamCmd()
        {
            SteamCmd.Location steamCmd = SteamCmd.Find();
            if (!steamCmd.Installed)
            {
                return Fail(steamCmd.Message);
            }

            SteamUploadWatcher.Forget();
            int ended = SteamUploadWatcher.EndSteamCmd(steamCmd.SteamCmdPath);
            return Ok($"Ended {ended} SteamCMD process(es).");
        }

        /// <summary>
        /// Makes a config from the setup's answers, as the setup window does: one Steam app, the default Release and
        /// Development profiles, the build folder and the Player Settings version. The account is kept on this
        /// computer only. A config already at the path is kept; the new one gets a free name.
        /// </summary>
        /// <param name="appName">The game's name; it names the Steam app in the config. Empty uses Player Settings' product name.</param>
        /// <param name="appId">The Steam App ID; 0 when the game has none yet.</param>
        /// <param name="depotId">The depot builds go to; 0 uses App ID + 1.</param>
        /// <param name="outputFolder">Where builds go. Relative paths start at the project folder. Not inside Assets.</param>
        /// <param name="steamAccount">The uploading account's name (never a password). Empty leaves it unset.</param>
        /// <param name="path">The asset path, under Assets; empty uses Assets/SteamBuildConfig.asset.</param>
        public static string CreateConfig(string appName = null, uint appId = 0, uint depotId = 0, string outputFolder = "Builds",
            string steamAccount = null, string path = null)
        {
            if (!string.IsNullOrWhiteSpace(steamAccount) && !SteamCmd.IsValidUsername(steamAccount))
            {
                return Fail("Not a Steam account name: letters, digits, _ . @ or -.");
            }

            if (appId != 0 && depotId == appId)
            {
                return Fail("A depot ID is never the App ID itself; leave depotId at 0 for App ID + 1.");
            }

            try
            {
                SteamSetup.CreateConfig(new SetupAnswers
                {
                    AppName = appName ?? string.Empty,
                    AppId = appId,
                    DepotId = depotId,
                    OutputFolder = string.IsNullOrWhiteSpace(outputFolder) ? "Builds" : outputFolder,
                    SteamAccount = steamAccount ?? string.Empty,
                    ConfigPath = path ?? string.Empty
                }, out string created);
                return Ok($"Made {created}. Read Api.Status() for what is left to set up.");
            }
            catch (Exception exception)
            {
                return Fail("The config could not be made: " + exception.Message);
            }
        }

        /// <summary>
        /// Whether the game is set up to use Steam through Steamworks.NET: the SDK, steam_appid.txt in the project
        /// root, what starts Steam, and the App ID given to SteamAPI.RestartAppIfNecessary. Each check that needs
        /// work names its fix for <see cref="FixSteamworks"/>. Building and uploading need none of it.
        /// </summary>
        public static string SteamworksStatus(string config = null)
        {
            SteamworksReport report = SteamworksSetup.Check(LoadConfig(config), true);
            return ToJson(new SteamworksJson
            {
                sdk = report.Sdk,
                version = report.Version,
                source = report.Source,
                folder = report.Folder,
                appId = report.AppId,
                ready = report.HasSteamworksNet && report.Problems == 0,
                problems = report.Problems,
                busy = SteamworksSetup.IsBusy,
                busyText = SteamworksSetup.BusyText,
                checks = report.Items.Select(item => new SteamworksCheckJson
                {
                    id = item.Id,
                    title = item.Title,
                    state = item.State.ToString(),
                    message = item.Message,
                    fix = item.Fix,
                    fixLabel = item.FixLabel
                }).ToArray()
            });
        }

        /// <summary>
        /// Applies one fix named by <see cref="SteamworksStatus"/>: install (downloads Steamworks.NET), appid-file,
        /// restart-appid (edits scripts), get-steammanager (downloads SteamManager.cs) or add-to-scene (adds it to the
        /// build's first scene and saves it). The downloads carry on in the background: poll SteamworksStatus()
        /// until busy is false. Ask the person before the downloads.
        /// </summary>
        public static string FixSteamworks(string fix, string config = null)
        {
            bool done = SteamworksSetup.Fix(fix, LoadConfig(config), out string message);
            return done ? Ok(message) : Fail(message);
        }

        /// <summary>
        /// The build types: where they come from (the config's list or the project's own enum), the names, whether
        /// BuildInfo.cs is made and up to date, what play mode acts as, the values linked into the project, and problems.
        /// </summary>
        public static string BuildTypes(string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            return loaded == null ? Fail("No config found.") : ToJson(BuildTypesInfo(loaded));
        }

        /// <summary>
        /// Makes play mode act as a build type: BuildInfo.BuildType says it in the editor and steam_appid.txt in the
        /// project root holds its app's ID. Steam keeps the App ID it started with until Unity restarts.
        /// </summary>
        public static string SetPlayMode(string buildType, string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            List<string> names = loaded.BuildTypeNames();
            string match = names.Find(name => string.Equals(name, buildType?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                return Fail($"\"{buildType}\" is not a build type. The build types are: {string.Join(", ", names)}.");
            }

            bool done = BuildTypeSetup.SetPlayMode(loaded, match, out string message);
            return done ? Ok(message) : Fail(message);
        }

        /// <summary>
        /// Turns BuildInfo.cs on and writes it (enum BuildType and class BuildInfo, in Assets/BuildUploader Generated)
        /// with its data file. The editor compiles afterwards: poll Status() until it is done. Writes code into the
        /// project: ask the person first.
        /// </summary>
        public static string GenerateBuildInfo(string config = null)
        {
            SteamBuildConfig loaded = LoadConfig(config);
            if (loaded == null)
            {
                return Fail("No config found.");
            }

            Undo.RecordObject(loaded, "Make BuildInfo.cs");
            loaded.GenerateBuildInfo = true;
            EditorUtility.SetDirty(loaded);
            AssetDatabase.SaveAssets();
            bool done = BuildTypeSetup.Generate(loaded, out string message);
            return done ? Ok(message) : Fail(message, BuildTypeSetup.Problems(loaded));
        }

        private static BuildTypesJson BuildTypesInfo(SteamBuildConfig config)
        {
            string playMode = BuildTypeSetup.PlayModeBuildType(config);
            var problems = new List<string>(SteamBuildOverrides.LinkProblems(config));
            if (config.GenerateBuildInfo || config.BuildTypeSource == BuildTypeSource.OwnEnum)
            {
                problems.AddRange(BuildTypeSetup.Problems(config));
            }

            string state = config.GenerateBuildInfo ? BuildTypeSetup.State(config) : "off";
            return new BuildTypesJson
            {
                source = config.BuildTypeSource == BuildTypeSource.OwnEnum ? "ownEnum" : "list",
                names = config.BuildTypeNames().ToArray(),
                ownEnum = config.BuildTypeSource == BuildTypeSource.OwnEnum ? config.BuildTypeEnum : string.Empty,
                generateBuildInfo = config.GenerateBuildInfo,
                buildInfo = state.Length == 0 ? "up to date" : state,
                buildInfoNamespace = config.BuildInfoNamespace,
                playModeActsAs = playMode,
                playModeAppId = config.AppForBuildType(playMode)?.AppId ?? 0,
                defines = config.BuildTypeDefines,
                links = config.BuildValueLinks.Where(link => link?.Target != null)
                    .Select(link => $"{link.Value} -> {link.Target.name}.{link.Member}").ToArray(),
                problems = problems.ToArray()
            };
        }

        /// <summary>Opens the setup window, which asks a person the setup's questions one at a time.</summary>
        public static string OpenSetup()
        {
            SteamSetupWindow.Open();
            return Ok("Setup open: Tools > Build Uploader for Steam Setup…. A person answers it.");
        }

        /// <summary>Opens the window, for a person to look at.</summary>
        public static string OpenWindow()
        {
            BuildForSteamWindow.Open();
            return Ok("Window open: Tools > Build Uploader for Steam.");
        }

        /// <summary>The config at a path or with a name; empty gives the one the window uses, or the only one in the project.</summary>
        public static SteamBuildConfig LoadConfig(string pathOrName = null)
        {
            if (string.IsNullOrWhiteSpace(pathOrName))
            {
                SteamBuildConfig found = BuildForSteamWindow.FindConfig();
                Migrate(found);
                return found;
            }

            string trimmed = pathOrName.Trim();
            SteamBuildConfig config = AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(trimmed);
            if (config == null)
            {
                foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(SteamBuildConfig)))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.Equals(Path.GetFileNameWithoutExtension(path), trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        config = AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(path);
                        break;
                    }
                }
            }

            Migrate(config);
            return config;
        }

        /// <summary>Everything wrong with building these profiles: their own problems, the batch actions', and folders two of them share.</summary>
        /// <summary>What the given profiles' builds will likely get wrong but can still be built, each named by its profile.</summary>
        public static List<string> Warnings(SteamBuildConfig config, IList<SteamBuildProfile> profiles) =>
            profiles.SelectMany(profile => config.Warnings(profile).Select(warning => $"{profile.Label}: {warning}")).ToList();

        public static List<string> Problems(SteamBuildConfig config, IList<SteamBuildProfile> profiles)
        {
            var issues = new List<string>();
            foreach (SteamBuildProfile profile in profiles)
            {
                issues.AddRange(config.Problems(profile).Select(problem => $"{profile.Label}: {problem}"));
            }

            issues.AddRange(config.ActionProblems());
            issues.AddRange(SteamBuildOverrides.LinkProblems(config));
            if (config.GenerateBuildInfo)
            {
                issues.AddRange(BuildTypeSetup.Problems(config));
            }

            DateTime now = DateTime.Now;
            issues.AddRange(profiles.GroupBy(profile => config.FolderNameFor(profile, now), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => $"{string.Join(", ", group.Select(profile => profile.Label))} all build into \"{group.Key}\"."));
            return issues;
        }

        private static void Migrate(SteamBuildConfig config)
        {
            if (config == null)
            {
                return;
            }

            config.Upgrade();
            if (config.MoveMachineSettings(SteamBuildUserSettings.instance) | config.TakeUnsavedUpgrade())
            {
                EditorUtility.SetDirty(config);
                AssetDatabase.SaveAssets();
            }
        }

        private static bool SaveScenes(bool save, out string error)
        {
            error = string.Empty;
            var dirty = new List<Scene>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty)
                {
                    dirty.Add(scene);
                }
            }

            if (dirty.Count == 0)
            {
                return true;
            }

            if (!save)
            {
                error = "Open scenes have unsaved changes: " + string.Join(", ", dirty.Select(scene => scene.name)) + ". Pass saveOpenScenes: true.";
                return false;
            }

            if (dirty.Any(scene => string.IsNullOrEmpty(scene.path)))
            {
                error = "An open scene was never saved, so it has no file to save to. Save it, or close it, first.";
                return false;
            }

            if (!EditorSceneManager.SaveScenes(dirty.ToArray()))
            {
                error = "The open scenes could not be saved.";
                return false;
            }

            return true;
        }

        /// <summary>A build by "latest", folder name, profile label or path; with <paramref name="keptReports"/>, kept reports by folder name or path too.</summary>
        private static SteamBuildInfo FindBuild(SteamBuildConfig config, string reference, out string error, bool keptReports = false)
        {
            error = string.Empty;
            List<SteamBuildInfo> builds = SortedBuilds(config);
            List<SteamBuildInfo> kept = keptReports ? SteamBuildInfo.Scan(config.ResolvedOutputRoot, true) : new List<SteamBuildInfo>();
            string wanted = string.IsNullOrWhiteSpace(reference) ? "latest" : reference.Trim();
            SteamBuildInfo found = null;
            if (string.Equals(wanted, "latest", StringComparison.OrdinalIgnoreCase))
            {
                // The newest build made here: a depot version downloaded from Steam goes up with it, it is not the release.
                found = builds.FirstOrDefault(build => !build.FromSteam) ?? builds.FirstOrDefault();
            }
            else if (Directory.Exists(wanted))
            {
                found = SteamBuildInfo.TryRead(wanted);
            }
            else
            {
                found = builds.FirstOrDefault(build => string.Equals(build.FolderName, wanted, StringComparison.OrdinalIgnoreCase))
                        ?? kept.FirstOrDefault(build => string.Equals(build.FolderName, wanted, StringComparison.OrdinalIgnoreCase))
                        ?? builds.FirstOrDefault(build => string.Equals(build.Manifest.Label, wanted, StringComparison.OrdinalIgnoreCase))
                        ?? builds.FirstOrDefault(build => string.Equals(build.Manifest.Suffix, wanted, StringComparison.OrdinalIgnoreCase));
            }

            if (found == null)
            {
                error = builds.Count == 0
                    ? $"No builds in {config.ResolvedOutputRoot}. Build first: Api.Build()."
                    : $"No build matches \"{wanted}\". Builds: {string.Join(", ", builds.Take(10).Select(build => build.FolderName))}.";
            }

            return found;
        }

        /// <summary>The config's app by name or App ID, by one of its depots, or the only one it has.</summary>
        private static SteamApp FindApp(SteamBuildConfig config, string app, uint depotId, out string error)
        {
            error = string.Empty;
            List<SteamApp> apps = config.Apps.Where(each => each != null && each.AppId != 0).ToList();
            string wanted = (app ?? string.Empty).Trim();
            SteamApp found = null;
            if (wanted.Length > 0)
            {
                found = apps.FirstOrDefault(each => string.Equals(each.Name, wanted, StringComparison.OrdinalIgnoreCase)) ??
                        apps.FirstOrDefault(each => each.AppId.ToString(CultureInfo.InvariantCulture) == wanted);
            }
            else if (depotId != 0)
            {
                found = apps.FirstOrDefault(each => each.FindDepot(depotId) != null);
            }
            else if (apps.Count == 1)
            {
                found = apps[0];
            }

            if (found == null)
            {
                string names = string.Join(", ", apps.Select(each => $"{each.Name} ({each.AppId})"));
                error = apps.Count == 0 ? "The config has no app with an App ID: set it on the Settings tab."
                    : wanted.Length > 0 ? $"No app \"{wanted}\" in the config. Apps: {names}."
                    : depotId != 0 ? $"No app in the config has depot {depotId}. Apps: {names}. Add the depot on the Settings tab."
                    : $"The config has several apps: pass app (a name or App ID). Apps: {names}.";
            }

            return found;
        }

        private static MissingDepotJson Missing(SteamUploadService.MissingDepot missing) => new()
        {
            appId = missing.AppId,
            depotId = missing.DepotId,
            platform = missing.PlatformName,
            branch = missing.Branch,
            outcome = missing.Outcome.ToString(),
            kept = missing.Kept,
            warning = missing.Warning,
            advice = missing.Advice
        };

        /// <summary>The branch named for one upload, as the upload service takes it; null when none was named.</summary>
        private static Dictionary<uint, string> SetLiveFor(SteamBuildInfo build, string branch) =>
            branch == null || build == null ? null : new Dictionary<uint, string> { [build.AppId] = branch.Trim() };

        private static DownloadJson Downloads()
        {
            DepotDownloadResult last = SteamDepotDownload.LastResult;
            return new DownloadJson
            {
                downloading = SteamDepotDownload.IsDownloading,
                hasLast = last != null,
                last = last == null ? new DownloadLastJson() : new DownloadLastJson
                {
                    state = last.State.ToString(),
                    appId = last.AppId,
                    depotId = last.DepotId,
                    manifestId = last.ManifestId,
                    folder = last.Folder,
                    message = last.Message,
                    progress = last.Progress,
                    at = last.At
                }
            };
        }

        private static List<SteamBuildInfo> SortedBuilds(SteamBuildConfig config)
        {
            List<SteamBuildInfo> builds = SteamBuildInfo.Scan(config.ResolvedOutputRoot);
            SteamBuildInfo.Sort(builds, SteamBuildInfo.SortMode.Newest);
            return builds;
        }

        private static string[] ConfigPaths() =>
            AssetDatabase.FindAssets("t:" + nameof(SteamBuildConfig)).Select(AssetDatabase.GUIDToAssetPath).ToArray();

        private static SetupJson Setup(SteamBuildConfig config)
        {
            SteamBuildUserSettings settings = SteamBuildUserSettings.instance;
            SteamCmd.Location steamCmd = SteamCmd.Find();
            (string version, DateTime? built) = SteamCmd.VersionOf(steamCmd);
            return new SetupJson
            {
                supportedHost = SteamCmd.IsSupportedHost,
                steamCmdReady = steamCmd.Success,
                steamCmdFolder = steamCmd.Folder,
                steamCmdBuiltIn = steamCmd.BuiltIn,
                steamCmdShared = steamCmd.Shared,
                steamCmdVersion = version ?? string.Empty,
                steamCmdBuilt = built?.ToString("yyyy-MM-dd") ?? string.Empty,
                steamCmdMessage = steamCmd.Success ? SteamCmd.ExeName + " found" : steamCmd.Message,
                busy = SteamCmd.IsBusy,
                busyText = SteamCmd.BusyText,
                account = settings.SteamUsername,
                login = steamCmd.Success ? SteamCmd.SavedLogin(steamCmd, settings.SteamUsername).ToString() : SteamCmd.LoginState.Unknown.ToString()
            };
        }

        private static BatchJson Batch()
        {
            (int done, int count) = SteamBuildRunner.Progress;
            BatchResult last = SteamBuildRunner.LastResult;
            return new BatchJson
            {
                running = SteamBuildRunner.IsRunning,
                done = done,
                count = count,
                step = SteamBuildRunner.Step,
                hasLast = last != null,
                last = last == null ? new BatchLastJson() : new BatchLastJson
                {
                    succeeded = last.Succeeded,
                    message = last.Message,
                    config = last.Config,
                    builds = last.Builds.ToArray(),
                    uploadStarted = last.UploadStarted,
                    finishedAt = last.FinishedAt
                }
            };
        }

        private static UploadJson Uploads()
        {
            UploadResult last = SteamUploadWatcher.LastResult;
            return new UploadJson
            {
                watching = SteamUploadWatcher.IsWatching,
                hasLast = last != null,
                last = last == null ? new UploadLastJson() : new UploadLastJson
                {
                    state = last.State.ToString(),
                    build = last.Build,
                    appId = last.AppId,
                    buildId = last.BuildId,
                    builds = (last.Builds ?? new List<string>()).ToArray(),
                    appIds = (last.AppIds ?? new List<uint>()).ToArray(),
                    buildIds = (last.BuildIds ?? new List<string>()).ToArray(),
                    preview = last.Preview,
                    setLive = (last.SetLive ?? new List<string>()).ToArray(),
                    mayBeMerged = last.MayBeMerged,
                    neverStarted = last.NeverStarted,
                    exitCode = last.ExitCode,
                    message = last.Message,
                    at = last.At
                }
            };
        }

        private static ProfileJson Profile(SteamBuildConfig config, SteamBuildProfile profile)
        {
            SteamApp app = config.FindApp(profile.App);
            return new ProfileJson
            {
                label = profile.Label,
                enabled = profile.Enabled,
                suffix = profile.Suffix,
                buildType = config.BuildTypeOf(profile),
                app = profile.App,
                appId = app?.AppId ?? 0,
                depotId = app?.DepotIdFor(profile.Platform) ?? 0,
                platform = SteamPlatforms.Name(profile.Platform),
                target = profile.PlatformDisplay,
                development = (profile.Options & BuildOptions.Development) != 0,
                nextFolder = Path.Combine(config.ResolvedOutputRoot, config.FolderNameFor(profile, DateTime.Now)),
                beforeBuildActions = profile.BeforeBuild.Count,
                afterBuildActions = profile.AfterBuild.Count,
                problems = config.Problems(profile).ToArray(),
                warnings = config.Warnings(profile).ToArray()
            };
        }

        private static BuildJson BuildEntry(SteamBuildInfo build) => new()
        {
            folder = build.FolderName,
            path = build.FullPath,
            label = build.Manifest.Label,
            suffix = build.Manifest.Suffix,
            version = build.Manifest.Version,
            buildType = build.BuildType,
            appId = build.AppId,
            depotId = build.DepotId,
            platform = build.Platform,
            target = build.Manifest.Target,
            development = build.Manifest.Development,
            builtAt = build.CreatedAt.ToString("o"),
            valid = build.IsValid,
            problem = build.ValidationMessage,
            reportOnly = build.IsReportOnly,
            reportKeptAt = build.Manifest.ReportKeptAt,
            fromSteam = build.FromSteam,
            steamManifestId = build.Manifest.SteamManifestId ?? string.Empty,
            steamBuildId = build.Manifest.SteamBuildId ?? string.Empty,
            steamBranch = build.Manifest.SteamBranch ?? string.Empty,
            pairVersion = build.Manifest.PairVersion ?? string.Empty,
            pairBuildType = build.Manifest.PairBuildType ?? string.Empty,
            deleteAfterUpload = build.Manifest.DeleteAfterUpload
        };

        private static IEnumerable<string> NextSteps(SteamBuildConfig config, SetupJson steam, List<SteamBuildInfo> builds)
        {
            if (SteamBuildRunner.IsRunning)
            {
                yield return "A batch is building: poll Api.Status() until batch.running is false.";
                yield break;
            }

            if (SteamUploadWatcher.IsWatching)
            {
                yield return "An upload is running: poll Api.UploadStatus() until state is not Uploading.";
            }

            if (SteamDepotDownload.IsDownloading)
            {
                yield return "A depot is downloading from Steam: poll Api.DownloadStatus() until last.state is not Downloading.";
            }

            if (config.Apps.Count == 0 || config.Apps.All(app => app == null || app.AppId == 0))
            {
                yield return "Set the Steam App ID on the window's Settings tab (Steam apps).";
            }

            if (!steam.supportedHost)
            {
                yield return "Uploading needs the Windows or macOS editor; building works here.";
            }
            else if (!steam.steamCmdReady)
            {
                yield return steam.busy
                    ? "SteamCMD is downloading: poll Api.Status() until steam.busy is false."
                    : "Set up SteamCMD: Api.InstallSteamCmd() downloads it from Valve into the tool's folder (ask the person first: it downloads files).";
            }
            else if (!SteamCmd.IsValidUsername(steam.account))
            {
                yield return "Set the uploading account: Api.SetSteamAccount(\"name\").";
            }
            else if (steam.login == SteamCmd.LoginState.NotSaved.ToString())
            {
                yield return "A person has to log in to SteamCMD once (password and Steam Guard): Api.OpenLogin()." + SteamCmd.LoginClearedHint;
            }

            foreach (SteamworksItem item in SteamworksSetup.Check(config).Items.Where(item => item.State == SteamworksState.Problem && item.Fix.Length > 0))
            {
                bool downloads = item.Fix == SteamworksSetup.FixGetSteamManager;
                yield return $"Optional, for the game itself: {item.Title}: {item.Message.Split('\n')[0]} " +
                             $"Fix: Api.FixSteamworks(\"{item.Fix}\"){(downloads ? " (ask the person first: it downloads files)" : string.Empty)}.";
            }

            yield return builds.Count == 0
                ? "Build: Api.Build() builds the profiles that are on; Api.Build(\"Label\") builds one."
                : "Upload the newest build: Api.PreviewUpload(\"latest\") to check, then Api.Upload(\"latest\", description: \"...\").";
        }

        private static string Ok(string message, List<string> problems = null) =>
            ToJson(new ResultJson { ok = true, message = message, problems = problems?.ToArray() ?? Array.Empty<string>() });

        private static string Fail(string message, List<string> problems = null) =>
            ToJson(new ResultJson { ok = false, message = message, problems = problems?.ToArray() ?? Array.Empty<string>() });

        private static string ToJson(object value) => JsonUtility.ToJson(value, true);

        // JSON shapes. Lower-case fields, so the JSON reads like any other API's.
#pragma warning disable CS0649, IDE1006
        [Serializable]
        private sealed class CompareJson
        {
            public string build;
            public string comparedWith;
            public bool comparedWithBuildBefore;
            public long uploadBytes;
            public long comparedUploadBytes;
            public long uploadChange;
            public string uploadChangeText;
            public int files;
            public int comparedFiles;
            public long excludedBytes;
            public long comparedExcludedBytes;
            public CategoryPairJson[] groups;
            public CategoryPairJson[] assetTypes;
            public ChangeListJson buildFiles;
            public ChangeListJson playerData;
            public bool sourceAssetsCompared;
            public ChangeListJson sourceAssets;
            public string note;
        }

        [Serializable]
        private sealed class ReportJson
        {
            public string build;
            public string version;
            public bool reportOnly;
            public long uploadBytes;
            public string uploadText;
            public int files;
            public long excludedBytes;
            public int excludedFiles;
            public long playerDataBytes;
            public bool sourceAssetsSaved;
            public int sourceAssets;
            public CategoryJson[] groups;
            public CategoryJson[] assetTypes;
            public EntryJson[] largestFiles;
            public EntryJson[] largestAssets;
        }

        [Serializable]
        private sealed class CategoryJson
        {
            public string name;
            public long bytes;
            public int count;
            public double share;
        }

        [Serializable]
        private sealed class CategoryPairJson
        {
            public string name;
            public long bytes;
            public long comparedBytes;
            public long change;
        }

        [Serializable]
        private sealed class EntryJson
        {
            public string path;
            public long bytes;
        }

        [Serializable]
        private sealed class ChangeListJson
        {
            public int changed;
            public int grown;
            public int shrunk;
            public int added;
            public int removed;
            public long net;
            public string netText;
            public ChangeJson[] items = Array.Empty<ChangeJson>();
        }

        [Serializable]
        private sealed class ChangeJson
        {
            public string path;
            public string kind;
            public long before;
            public long after;
            public long change;
        }

        [Serializable]
        private sealed class SteamworksJson
        {
            public string sdk;
            public string version;
            public string source;
            public string folder;
            public uint appId;
            public bool ready;
            public int problems;
            public bool busy;
            public string busyText;
            public SteamworksCheckJson[] checks;
        }

        [Serializable]
        private sealed class SteamworksCheckJson
        {
            public string id;
            public string title;
            public string state;
            public string message;
            public string fix;
            public string fixLabel;
        }

        [Serializable]
        private sealed class ResultJson
        {
            public bool ok;
            public string message;
            public string[] problems;
        }

        [Serializable]
        private sealed class ListJson
        {
            public string[] items;
        }

        [Serializable]
        private sealed class StatusJson
        {
            public string tool;
            public string toolVersion;
            public string unityVersion;
            public string config = string.Empty;
            public string[] configs;
            public string productName = string.Empty;
            public string version = string.Empty;
            public string outputFolder = string.Empty;
            public bool uploadAfterBatch;
            public bool previewUploads;
            public SetupJson steam;
            public AppJson[] apps = Array.Empty<AppJson>();
            public BuildTypesJson buildTypes;
            public ProfileJson[] profiles = Array.Empty<ProfileJson>();
            public string[] actionProblems = Array.Empty<string>();
            public BatchJson batch;
            public UploadJson upload;
            public DownloadJson download;
            public string steamBuildHistory = string.Empty;
            public SkillJson[] skills = Array.Empty<SkillJson>();
            public int builds;
            public string latestBuild = string.Empty;
            public string[] nextSteps = Array.Empty<string>();
        }

        [Serializable]
        private sealed class SkillsJson
        {
            public bool ok;
            public string message;
            public string folder;
            public string[] written;
            public SkillJson[] skills;
        }

        [Serializable]
        private sealed class SkillJson
        {
            public string name;
            public string description;
            public bool installed;
            public bool upToDate;
        }

        [Serializable]
        private sealed class DownloadJson
        {
            public bool downloading;
            public bool hasLast;
            public DownloadLastJson last;
        }

        [Serializable]
        private sealed class DownloadLastJson
        {
            public string state = string.Empty;
            public uint appId;
            public uint depotId;
            public string manifestId = string.Empty;
            public string folder = string.Empty;
            public string message = string.Empty;
            public string progress = string.Empty;
            public string at = string.Empty;
        }

        [Serializable]
        private sealed class SteamBuildsJson
        {
            public bool ok;
            public string app;
            public uint appId;
            public string state;
            public string message;
            public string fetchedAt;
            public string source;
            public string history;

            /// <summary>The branches Steam's answer names; a password-protected branch is not among them.</summary>
            public string[] branches;
            public SteamVersionJson[] versions;
        }

        [Serializable]
        private sealed class SteamVersionJson
        {
            public uint depotId;
            public string platform;
            public string manifestId;
            public string buildId;
            public string[] branches;
            public string description;
            public string at;
            public long bytes;
            public string size;
            public long downloadBytes;
            public string downloadSize;
            public bool inConfig;
            public string downloadedFolder;
        }

        [Serializable]
        private sealed class MissingDepotJson
        {
            public uint appId;
            public uint depotId;
            public string platform;

            /// <summary>The branch the upload is set live on; empty for none.</summary>
            public string branch;

            /// <summary>NoBranch, Kept, Lost or Unknown: what becomes of the depot on that branch.</summary>
            public string outcome;

            /// <summary>True when Steam keeps the depot from the branch's build: nothing to do.</summary>
            public bool kept;
            public string warning;
            public string advice;
        }

        [Serializable]
        private sealed class SetupJson
        {
            public bool supportedHost;
            public bool steamCmdReady;
            public string steamCmdFolder;
            public bool steamCmdBuiltIn;
            public bool steamCmdShared;
            public string steamCmdVersion;
            public string steamCmdBuilt;
            public string steamCmdMessage;
            public bool busy;
            public string busyText;
            public string account;
            public string login;
        }

        [Serializable]
        private sealed class ProfileJson
        {
            public string label;
            public bool enabled;
            public string suffix;
            public string buildType;
            public string app;
            public uint appId;
            public uint depotId;
            public string platform;
            public string target;
            public bool development;
            public string nextFolder;
            public int beforeBuildActions;
            public int afterBuildActions;
            public string[] problems;
            public string[] warnings;
        }

        [Serializable]
        private sealed class BatchJson
        {
            public bool running;
            public int done;
            public int count;
            public string step;
            public bool hasLast;
            public BatchLastJson last;
        }

        [Serializable]
        private sealed class BatchLastJson
        {
            public bool succeeded;
            public string message = string.Empty;
            public string config = string.Empty;
            public string[] builds = Array.Empty<string>();
            public bool uploadStarted;
            public string finishedAt = string.Empty;
        }

        [Serializable]
        private sealed class UploadJson
        {
            public bool watching;
            public bool hasLast;
            public UploadLastJson last;
        }

        [Serializable]
        private sealed class UploadLastJson
        {
            public string state = string.Empty;
            public string build = string.Empty;
            public uint appId;
            public string buildId = string.Empty;
            public string[] builds = Array.Empty<string>();
            public uint[] appIds = Array.Empty<uint>();
            public string[] buildIds = Array.Empty<string>();
            public bool preview;

            /// <summary>The branch each app's build was to go live on, one per app; empty for none.</summary>
            public string[] setLive = Array.Empty<string>();

            /// <summary>True when buildId can be a build Steam merged from the upload and the branch's earlier build.</summary>
            public bool mayBeMerged;

            /// <summary>True when the upload failed because SteamCMD never ran: nothing was sent, and it can be started again.</summary>
            public bool neverStarted;
            public int exitCode;
            public string message = string.Empty;
            public string at = string.Empty;
        }

        [Serializable]
        private sealed class BuildsJson
        {
            public BuildJson[] builds;
            public BuildJson[] keptReports = Array.Empty<BuildJson>();
        }

        [Serializable]
        private sealed class BuildJson
        {
            public string folder;
            public string path;
            public string label;
            public string suffix;
            public string version;
            public string buildType;
            public uint appId;
            public uint depotId;
            public string platform;
            public string target;
            public bool development;
            public string builtAt;
            public bool valid;
            public string problem;
            public bool reportOnly;
            public string reportKeptAt;
            public bool fromSteam;
            public string steamManifestId;
            public string steamBuildId;
            public string steamBranch;
            public string pairVersion;
            public string pairBuildType;
            public bool deleteAfterUpload;
        }

        [Serializable]
        private sealed class PreviewJson
        {
            public bool ok;
            public bool canUpload;
            public string blocker;
            public string build;
            public uint appId;
            public uint depotId;

            /// <summary>The beta branch the upload is set live on; empty when on none.</summary>
            public string setLive;
            public string description;
            public bool previewOnly;
            public string account;
            public string login;
            public long uploadBytes;
            public string uploadSize;
            public int uploadFiles;
            public long leftOutBytes;
            public DepotJson[] depots;
            public string[] missingDepots;
            public MissingDepotJson[] missing;
            public string[] notes;
            public string[] warnings;
            public string appVdf;
        }

        [Serializable]
        private sealed class AppJson
        {
            public string name;
            public uint appId;
            public AppDepotJson[] depots;
            public string setLiveBranch;
            public string[] problems;
        }

        [Serializable]
        private sealed class AppDepotJson
        {
            public string platform;
            public uint depotId;
        }

        [Serializable]
        private sealed class BuildTypesJson
        {
            public bool ok = true;
            public string source;
            public string[] names;
            public string ownEnum;
            public bool generateBuildInfo;
            public string buildInfo;
            public string buildInfoNamespace;
            public string playModeActsAs;
            public uint playModeAppId;
            public bool defines;
            public string[] links;
            public string[] problems;
        }

        [Serializable]
        private sealed class DepotJson
        {
            public string build;
            public uint appId;
            public uint depotId;
            public string platform;
            public string buildType;
            public string version;
            public long uploadBytes;
            public int uploadFiles;
            public string[] leftOut;
            public string depotVdf;
        }
#pragma warning restore CS0649, IDE1006

        private const string HelpText = @"# Build Uploader for Steam: API for scripts and agents

Namespace BuildUploader, static class Api (editor only). Every call returns JSON, never opens a dialog,
and returns at once. Building, uploading and downloading carry on in the editor: poll Status() / UploadStatus() /
DownloadStatus().
Config arguments take an asset path or name; leave them out to use the project's config.

## Look
- Api.Status()                 config, apps and their depots by platform, build types, profiles (+problems), Steam
                               setup, batch, last upload, nextSteps. Read nextSteps first.
- Api.ListConfigs()            config assets in the project.
- Api.ListBuilds()             finished builds, newest first, and keptReports: deleted builds whose report was kept.
- Api.PreviewUpload(""latest"")  what an upload would send (depots, notes), what blocks it (canUpload, blocker), and
                               missing: the app's depots that no build goes to, each with an outcome (Kept, Lost,
                               Unknown, NoBranch) and a warning. Read it before every upload.
                               branch: ""beta"" previews it as set live on that beta branch.

## Build
- Api.Build()                  builds the profiles that are on. A profile's warnings (Status().profiles[].warnings)
                               do not stop it: a macOS build made off a Mac will most likely not start on a Mac.
                               Tell the person before building one there.
- Api.Build(""Release,Demo"")    builds those profiles (labels, comma-separated), on or not.
    options: force: true (build despite problems), saveOpenScenes: false (refuse if scenes are modified).
- Poll Api.Status() until batch.running is false; batch.last.succeeded, batch.last.message, batch.last.builds.
    Scripts may reload during a batch (a profile can override source code): keep polling, it carries on.
- Api.Cancel()                 stops the batch and puts the project back.
- Api.SetVersion(""1.2.0""), Api.SetProfileEnabled(""Demo"", false).

## Upload (Windows or macOS editor)
- Api.Upload(""latest"", description: ""what changed"")  a build: ""latest"", a profile label, a folder name or a path.
    options: previewOnly: true (check without sending), endRunningSteamCmd: true, allowPasswordPrompt: true,
    branch: ""beta"" (set this upload live on that beta branch, in place of the app's own Set live branch; the config
    is not changed; """" sets nothing live; ""default"" and ""public"" are refused),
    requireAllDepots: true (refuse unless every depot of the app is in the upload or is known to be kept by Steam
    from the branch's build).
- An app has a depot per platform. Upload sends the build together with the same app's newest builds of the same
  version and build type for its other depots: one Steam build for Windows, macOS and Linux. together: false sends
  that build alone. A demo or playtest with its own App ID is another app and another upload.
- macOS and Linux builds uploaded from Windows lose their executable permission; Valve advises uploading those
  depots from a Mac or Linux machine. PreviewUpload notes it. Set such a build live on a beta branch first.
- Poll Api.UploadStatus() until last.state is Succeeded, Failed or Unconfirmed (last.buildIds on success, one per app;
  Unconfirmed: SteamCMD ended without an error but named no build, so a person checks the app's Steamworks Builds page).
  last.setLive is the branch each app's build went live on. last.mayBeMerged true: the build ID can be a build Steam
  merged from the upload and the branch's earlier build (see the next section).
  last.neverStarted true, with state Failed: SteamCMD never ran (its window did not open, or its script was gone).
  Nothing was sent to Steam, so call Api.Upload again.
- The upload is staged in a SteamUploaderTemp folder next to the build's folder; it is deleted when SteamCMD is done
  and the SteamPipe logs are kept in the build's ""SteamBuildUploader DONT UPLOAD/upload logs"" folder.
- An upload is not live until it is set live: on a beta branch by the app's Set live branch or the branch argument,
  or by a person on the Steamworks builds page for the default branch. Steam never lets SteamCMD set the default
  branch live.

## One platform now, the others from Steam
A Steam build holds one version of every depot. Upload only the macOS build and that Steam build has no Windows depot.
PreviewUpload lists such depots under missing. There are two ways to keep the other platform.

Way 1, the easy one: let Steam merge. When a build is set live on a branch, Steam makes a second, merged build: the new
build plus the depots that the branch's build had and the new build lacks. The merged build goes live, so the other
platform's players on that branch keep their files, and nothing is downloaded. This is what Steam has been seen to do;
Valve's documentation does not describe it. It happens when the upload sets a beta branch live (the branch argument, or
the app's Set live branch), and when a person sets the build live on the Steamworks Builds page, on any branch
including the default one: the Build Change Preview page there says that it will merge, before the person confirms.
Nothing can be merged when the branch's build lacks the depot too. A new branch has no build, so nothing to merge from.
- Api.ListSteamBuilds(refresh: true), then poll Api.ListSteamBuilds() until state is Ready: what each branch holds now.
  branches[] names the branches Steam's answer lists. A password-protected branch is not in it.
- Api.PreviewUpload(""latest"", branch: ""beta""): each missing[] entry has outcome
    Kept      the branch's build holds the depot: Steam keeps it. Nothing to do.
    Lost      the branch's build has no such depot either: its players on that branch get no files. Use way 2.
    Unknown   the tool cannot see what the branch holds (Steam not asked yet, or the branch is not in its answer).
              Do not guess: a person looks at the branch's build on the Steamworks Builds page, or use way 2.
    NoBranch  the upload sets nothing live. Steam merges it when a person sets it live on Steamworks: the depot is
              kept if that branch's build holds it. Fine to upload; tell the person which platform it lacks.
- Api.Upload(""latest"", branch: ""beta"", requireAllDepots: true) uploads when every missing depot is Kept and refuses
  for Lost, Unknown and NoBranch. Without requireAllDepots it uploads anyway and its answer carries each warning in
  problems. Use that for Unknown only when the person has checked the branch themselves.
- UploadStatus then has last.mayBeMerged true: SteamCMD names the merged build, so last.buildId is that one and the
  upload itself is listed just under it on the Builds page.
- After an upload that was set live on a branch the tool forgets Steam's answer: ask again before the next preview.

Way 2: download the version of the depot that Steam already has and send it again with the build. Use it when no
branch is set live, when the branch lacks the depot, or when the tool cannot tell:
- Api.ListSteamBuilds(depotId: 481)  the versions of the app's depots on Steam: the build each branch holds now
                               (SteamCMD, with the saved login, no window), plus the app's last 10 builds when the person
                               saved a Steamworks Web API key on the Settings tab. Asking takes 10 to 60 seconds: the
                               first call (or refresh: true) starts it and returns state Fetching; call again every
                               5 seconds until state is Ready or Failed. versions[]: depotId, platform, manifestId,
                               buildId, branches (""public"" is the default branch), description, at, size.
- Api.DownloadDepot(depotId: 481, manifestId: ""<id>"", forBuild: ""latest"", keep: false)
                               downloads that depot version into the builds folder with SteamCMD, in its own window.
                               Instead of manifestId: buildId: ""<Steam build>"" or branch: ""public"", from the list.
                               forBuild is the build it goes up with. keep: false deletes the folder once the upload
                               has gone up; true keeps it in the builds folder. ASK THE PERSON FIRST which version, and
                               keep or delete: a depot can be several GB. If that version is in the builds folder
                               already, nothing is downloaded.
- Poll Api.DownloadStatus() until last.state is Succeeded, Failed or Cancelled (last.progress: SteamCMD's last line and how much is on disk so far; SteamCMD prints nothing while it downloads).
  Api.CancelDownload() stops it; the same download later picks up where it stopped.
- Then Api.PreviewUpload(""latest""): missing is empty and depots lists both. Api.Upload(""latest"", requireAllDepots: true).
- The download is listed by ListBuilds with fromSteam: true. It pairs only with the release it was fetched for
  (forBuild's version and build type), goes up as Steam has it (the project's left-out files and skipped folders do not
  apply to it), and Steam stores nothing new for it: identical files get the same manifest ID again.
- Without a Web API key only the builds that are live on a branch are listed. For an older one, the person copies the
  depot's manifest ID from the Steamworks Builds page and you pass it as manifestId.
- The Web API key is optional and typed only by the person, on the Settings tab. It is kept in the system's own store
  for secrets (Windows Credential Manager, macOS Keychain) or read from the STEAMWORKS_WEB_API_KEY environment
  variable, never in the project. No Api call takes it: never ask for it in chat.
- A macOS or Linux depot downloaded on Windows loses its executable permission, and so does the copy sent again. Do
  this for those depots on a Mac or Linux machine, or test the build on a beta branch before it goes to players.

## Reports
- Api.BuildReport(""latest"")    one build's size: upload, files by group (game content, code, engine, plugins…),
                               source assets by type (textures, models, audio…), largest files and assets.
- Api.CompareBuilds(""latest"", compareWith: """")  what changed between two builds: upload size, file counts, sizes by
                               group and asset type, and the
                               build files, player data and source assets that grew, shrank, came or went, biggest
                               first. compareWith empty = the build before it (same app and profile); otherwise a
                               folder name, profile label or path; kept reports by folder name. top: changes
                               listed per list (0 = all). A plus means the first build is bigger.
- Api.DeleteBuild(""<folder name>"", keepReport: true)  deletes a build for good. keepReport keeps only its size
                               report (well under 1 MB in most projects), listed under keptReports by ListBuilds and
                               still comparable; false deletes the whole folder. A kept report is deleted the same way.
                               ASK THE PERSON FIRST: it cannot be undone. Needs the folder name or path, not ""latest"".

## One-time setup (Status().steam says what is missing)
- Api.CreateConfig(appName: ""Space Shooter"", appId: 480, depotId: 0, outputFolder: ""Builds"", steamAccount: ""name"")
                               makes the project's config from the setup's answers (depotId 0 = App ID + 1).
                               More depots and apps (a demo) are added in the window or the setup.
                               Ask the person for these; Api.OpenSetup() lets them answer in the setup window.
- Api.InstallSteamCmd()        downloads SteamCMD from Valve into the tool's own SteamCMD~ folder (no SDK needed).
                               Ask the person first: it downloads files. SteamCMD updates itself every time it runs.
- Api.SetSteamCmdFolder(""<folder with steamcmd.exe, or steamcmd.sh on macOS>"") uses your own SteamCMD instead; empty goes back to the tool's.
- Api.SetSteamAccount(""builder_account"").  Also remembered for the person's other projects on this machine.
- Api.ShareSteamCmd(true)      one SteamCMD, and one login, for every Unity project on this machine; moves this
                               project's SteamCMD there if none is shared yet. false gives each project its own again.
                               Off unless turned on. Ask the person first: it affects their other projects.
- Api.OpenLogin()              opens SteamCMD to log in. A PERSON must type the password and Steam Guard code;
                               after that SteamCMD keeps the login and uploads need nobody. Never ask for or
                               handle the password yourself.
- Apps and their depots, build types, profiles and build actions are edited in the window: Api.OpenWindow().

## Build types (Release, Demo, Playtest… the game tells them apart)
- Each profile has a build type. They are the config's list, or the values of an enum the game already has.
- Api.BuildTypes()             where they come from, the names, whether BuildInfo.cs is made and up to date, what
                               play mode acts as, the values each build writes into the game's own config, problems.
- Api.SetPlayMode(""Demo"")      play mode acts as that build type: BuildInfo says it in the editor, and steam_appid.txt
                               in the project root gets its app's ID. Steam keeps the App ID it started with until
                               Unity restarts.
- Api.GenerateBuildInfo()      turns on and writes Assets/BuildUploader Generated/BuildInfo.cs (enum BuildType,
                               class BuildInfo) and its data file. ASK THE PERSON FIRST: it writes code into the
                               project, and the editor compiles. Each build stamps its own values, so builds of
                               different types need no recompile.
- Game code: BuildInfo.BuildType, BuildTypeName, AppId, DepotId, Version, Platform, Profile, IsDevelopment, IsBuild.
- A game with its own config script or asset links build values to its fields in the window (Settings, Build types,
  Each build also sets); each build writes them and the batch puts them back.

## Steamworks in the game (optional: building and uploading work without it)
- Api.SteamworksStatus()       whether the game can use Steam through Steamworks.NET: the SDK, steam_appid.txt in the
                               project root, what starts Steam (SteamManager or the game's own SteamAPI.Init), and the
                               App ID passed to SteamAPI.RestartAppIfNecessary. Each check that needs work names its fix.
- Api.FixSteamworks(""appid-file"")      writes the config's App ID into steam_appid.txt in the project root.
- Api.FixSteamworks(""restart-appid"")   puts the App ID into RestartAppIfNecessary calls that pass AppId_t.Invalid or
                                       another number; calls that pass a variable are left alone.
- Api.FixSteamworks(""add-to-scene"")    adds SteamManager to the build's first scene and saves the scene.
- Api.FixSteamworks(""install"")     opens Steamworks.NET's install guide in the browser and copies its Package Manager
                               git URL; a person adds the package (Asset Store tools may not add packages themselves).
- Api.FixSteamworks(""get-steammanager"") downloads SteamManager.cs from GitHub: ask the person first. Poll
                               SteamworksStatus() until busy is false.

## Skills for AI agents
- The package's Skills folder holds a SKILL.md per task: steam-setup, steam-build, steam-upload,
  steam-missing-platform, steam-build-reports, steam-delete-builds, steam-build-types.
- Api.InstallSkills()          copies them into .claude/skills in the project folder, where Claude Code reads a
                               project's skills. folder: another place (under the project folder, or a full path);
                               overwrite: false keeps a skill that is already there. Status().skills lists them.

## Calling it
- Unity MCP ""run C#"" tools or `unity command script eval`: return Api.Status(); etc.
- Command line: Unity -batchmode -projectPath <p> -executeMethod <your static method that calls Api.Build> (no -quit;
  quit from your method once Status() says the batch ended).

## Rules for agents
- Read nextSteps in Api.Status() before acting.
- Never ask a person for their Steam password, and never type it anywhere. Only SteamCMD's own window gets it.
- An upload goes to Steam for the app's team to see: ask the person before Api.Upload unless they asked for it.
- Read PreviewUpload's missing before every upload. Outcome Kept is fine. NoBranch is fine to upload, as it sets
  nothing live: tell the person which platform the upload lacks. Lost and Unknown need the person's word first: the
  upload itself would set a branch live that lacks that platform, or may lack it.
- Builds take minutes. Poll every 20 to 60 seconds.

Status values: steam.login is Saved, NotSaved or Unknown (on a Mac, opening the Steam app may clear a saved login). Upload last.state is Uploading, Succeeded, Failed or Unconfirmed.
Download last.state is Downloading, Succeeded, Failed or Cancelled. ListSteamBuilds state is None, Fetching, Ready or Failed.";
    }
}
