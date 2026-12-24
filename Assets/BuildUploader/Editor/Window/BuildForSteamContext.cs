using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace BuildUploader
{
    /// <summary>
    /// What the window's tabs share: the config being edited, the builds in its output folder and the one
    /// picked for upload or a size report. Tabs ask through here to change page or to have the page laid out
    /// again, and report what they did, so the window can say how it went.
    /// </summary>
    internal sealed class BuildForSteamContext
    {
        private SteamUploadService.Preview preview;

        public SteamBuildConfig Config { get; private set; }

        public SerializedObject Serialized { get; private set; }

        public List<SteamBuildInfo> Builds { get; private set; } = new();

        /// <summary>Deleted builds whose report was kept: listed apart on the Builds tab, and offered on the Reports tab.</summary>
        public List<SteamBuildInfo> KeptReports { get; private set; } = new();

        public SteamBuildInfo.SortMode Sort { get; set; }

        /// <summary>The build the Upload and Reports tabs show; the Reports tab picks it too.</summary>
        public SteamBuildInfo Selected { get; private set; }

        public BuildSizeReportData SizeReport { get; private set; }

        /// <summary>The two builds picked to compare on the Reports tab, by folder; empty until something is picked, which means the defaults.</summary>
        public string CompareLeft { get; set; } = string.Empty;

        public string CompareRight { get; set; } = string.Empty;

        /// <summary>The comparison the Reports tab shows: made when Compare is pressed, and kept until the next one.</summary>
        public BuildComparison Comparison { get; private set; }

        /// <summary>The builds, then the kept reports: what the Reports tab offers.</summary>
        public IEnumerable<SteamBuildInfo> Listed => Builds.Concat(KeptReports);

        /// <summary>The description the next upload of the picked build gets on Steamworks; empty uses its folder name.</summary>
        public string UploadDescription { get; set; } = string.Empty;

        /// <summary>
        /// The beta branch the next upload of the picked build is set live on, when it was changed on the Upload tab;
        /// null keeps the app's own. It is never written to the config.
        /// </summary>
        public string UploadBranch { get; set; }

        /// <summary>The branch for this upload as the upload service takes it; null when the app's own is kept.</summary>
        public Dictionary<uint, string> UploadSetLive() =>
            UploadBranch == null || Selected is not { IsValid: true } ? null : new Dictionary<uint, string> { [Selected.AppId] = UploadBranch };

        /// <summary>Steam said which builds an app's branches hold: a preview whose missing depots depend on that is made again.</summary>
        public void SteamAnswered(uint appId)
        {
            if (preview != null && preview.MissingDepots.Any(missing => missing.AppId == appId && missing.Branch.Length > 0))
            {
                preview = null;
            }
        }

        /// <summary>The picked build's companions (its app's other platforms of the same release) that were unticked, by folder.</summary>
        public HashSet<string> UploadSkipped { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The builds that can go up with the picked one: its app's other depots, same version and build type.</summary>
        public List<SteamBuildInfo> Companions() =>
            Selected is { IsValid: true } ? SteamUploadService.Companions(Selected, Config, Builds) : new List<SteamBuildInfo>();

        /// <summary>What an upload of the picked build sends: it, and the companions left ticked.</summary>
        public List<SteamBuildInfo> UploadBuilds()
        {
            var builds = new List<SteamBuildInfo>();
            if (Selected != null)
            {
                builds.Add(Selected);
                builds.AddRange(Companions().Where(build => !UploadSkipped.Contains(Path.GetFullPath(build.FullPath))));
            }

            return builds;
        }

        public bool HasConfig => Config != null;

        public event Action<string, Tone> Reported;

        /// <summary>A tab asks for another, by title.</summary>
        public event Action<string> Navigated;

        /// <summary>A tab changed something its page is laid out from.</summary>
        public event Action RebuildRequested;

        public void SetConfig(SteamBuildConfig config)
        {
            Config = config;
            Serialized = config != null ? new SerializedObject(config) : null;
            CompareLeft = string.Empty;
            CompareRight = string.Empty;
            Comparison = null;
            Select(null);
            RefreshBuilds();
        }

        public void RefreshBuilds()
        {
            Builds = Config != null ? SteamBuildInfo.Scan(Config.ResolvedOutputRoot) : new List<SteamBuildInfo>();
            KeptReports = Config != null ? SteamBuildInfo.Scan(Config.ResolvedOutputRoot, true) : new List<SteamBuildInfo>();
            SteamBuildInfo.Sort(Builds, Sort);
            SteamBuildInfo.Sort(KeptReports, Sort);
            if (Selected != null)
            {
                Selected = FindListed(Selected.FullPath);
                preview = null;
                SizeReport = null;
            }

            if (Comparison != null && (FindListed(Comparison.Left.FullPath) == null || FindListed(Comparison.Right.FullPath) == null))
            {
                Comparison = null;
            }

            if (CompareLeft.Length > 0 && FindListed(CompareLeft) == null)
            {
                CompareLeft = string.Empty;
            }

            if (CompareRight.Length > 0 && FindListed(CompareRight) == null)
            {
                CompareRight = string.Empty;
            }
        }

        /// <summary>
        /// Fills in the compare pickers that are empty: the left one with the picked build or the newest,
        /// the right one with the build before it, or else the next one listed.
        /// </summary>
        public void DefaultComparePair()
        {
            List<SteamBuildInfo> listed = Listed.ToList();
            if (CompareLeft.Length == 0)
            {
                CompareLeft = Selected?.FullPath ?? listed.FirstOrDefault()?.FullPath ?? string.Empty;
            }

            if (CompareLeft.Length > 0 && (CompareRight.Length == 0 || SamePath(CompareRight, CompareLeft)))
            {
                string previous = SteamBuildInfo.FindPrevious(CompareLeft);
                CompareRight = previous.Length > 0 && FindListed(previous) != null
                    ? previous
                    : listed.FirstOrDefault(build => !SamePath(build.FullPath, CompareLeft))?.FullPath ?? string.Empty;
            }
        }

        /// <summary>Reads both picked builds' reports and keeps them as the comparison to show. False, with why, when it cannot.</summary>
        public bool RunComparison(out string problem)
        {
            problem = string.Empty;
            SteamBuildInfo left = CompareLeft.Length > 0 ? FindListed(CompareLeft) : null;
            SteamBuildInfo right = CompareRight.Length > 0 ? FindListed(CompareRight) : null;
            if (left == null || right == null)
            {
                problem = "Pick two builds to compare.";
                return false;
            }

            if (SamePath(left.FullPath, right.FullPath))
            {
                problem = "Both pickers name the same build: pick two different ones.";
                return false;
            }

            var rules = new SteamUploadRules(Config);
            try
            {
                EditorUtility.DisplayProgressBar("Compare builds", "Reading " + left.FolderName, 0.3f);
                BuildSizeReportData leftReport = BuildSizeReport.ReadOrWrite(left.FullPath, rules);
                EditorUtility.DisplayProgressBar("Compare builds", "Reading " + right.FolderName, 0.7f);
                BuildSizeReportData rightReport = BuildSizeReport.ReadOrWrite(right.FullPath, rules);
                Comparison = new BuildComparison(left, right, leftReport, rightReport);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            return true;
        }

        /// <summary>Compares a build with the one before it, and opens the Reports tab on the comparison.</summary>
        public void CompareWithPrevious(SteamBuildInfo build)
        {
            CompareLeft = build.FullPath;
            CompareRight = string.Empty;
            DefaultComparePair();
            if (RunComparison(out string problem))
            {
                Open("Compare");
            }
            else
            {
                Report(problem, Tone.Warning);
            }
        }

        /// <summary>The build or kept report in this folder, as listed; null when neither list has it.</summary>
        public SteamBuildInfo FindListed(string folder) =>
            Builds.Find(build => SamePath(build.FullPath, folder)) ?? KeptReports.Find(build => SamePath(build.FullPath, folder));

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        public void Select(SteamBuildInfo build)
        {
            if (build == null || Selected == null || build.FullPath != Selected.FullPath)
            {
                UploadDescription = string.Empty;
                UploadBranch = null;
                UploadSkipped.Clear();
            }

            Selected = build;
            preview = null;
            SizeReport = null;
        }

        /// <summary>The selected build's upload preview, scanned once per selection unless asked again.</summary>
        public SteamUploadService.Preview Preview(bool rescan = false)
        {
            if (Selected == null)
            {
                return null;
            }

            if (preview == null || rescan)
            {
                preview = SteamUploadService.CreatePreview(UploadBuilds(), Config, UploadDescription, UploadSetLive());
            }

            return preview;
        }

        /// <summary>Drops the cached upload preview, so the next look scans again.</summary>
        public void InvalidatePreview() => preview = null;

        /// <summary>Reads the picked build's size report, writing a folder-only one first where it is missing.</summary>
        public void LoadReports(bool reload = false)
        {
            if (Selected == null || (SizeReport != null && !reload))
            {
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("Build report", "Reading " + Selected.FolderName, 0.5f);
                SizeReport = BuildSizeReport.ReadOrWrite(Selected.FullPath, new SteamUploadRules(Config));
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        public void Open(string tab) => Navigated?.Invoke(tab);

        /// <summary>The newest build that can be uploaded, or null.</summary>
        public SteamBuildInfo NewestBuild => Builds.Where(build => build is { IsValid: true }).OrderByDescending(build => build.CreatedAt).FirstOrDefault();

        /// <summary>
        /// Starts a batch of these profiles after the checks a person should see: an output folder, problems and
        /// warnings (asked about), and unsaved scenes. The Build tab and the Build button on top both use it.
        /// </summary>
        public void StartBuild(List<SteamBuildProfile> queued)
        {
            if (queued.Count == 0)
            {
                Report("Nothing to build: no profile is on", Tone.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(Config.OutputRoot))
            {
                Report("Nothing built: set an output folder first", Tone.Warning);
                return;
            }

            List<string> issues = Api.Problems(Config, queued);
            List<string> warnings = Api.Warnings(Config, queued);
            if (issues.Count + warnings.Count > 0)
            {
                string text = (issues.Count > 0 ? "Some profiles have problems:\n\n• " + string.Join("\n• ", issues) + "\n\n" : string.Empty)
                              + (warnings.Count > 0 ? "Before you build:\n\n• " + string.Join("\n• ", warnings) + "\n\n" : string.Empty)
                              + "Build anyway?";
                if (!EditorUtility.DisplayDialog("Build Uploader for Steam", text, "Build anyway", "Cancel"))
                {
                    return;
                }
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                Report("Batch not started: the open scenes were not saved", Tone.Muted);
                return;
            }

            AssetDatabase.SaveAssets();
            SteamBuildRunner.Start(Config, queued);
            RequestRebuild();
        }


        public void RequestRebuild() => RebuildRequested?.Invoke();

        public void Report(string message, Tone tone) => Reported?.Invoke(message, tone);

        /// <summary>A context for trying an action by hand: the first enabled row, its folder as of now, and no report.</summary>
        public BuildActionContext SampleContext(BuildActionStage stage, SteamBuildProfile profile = null)
        {
            SteamBuildProfile row = profile ?? Config.Profiles.Find(each => each is { Enabled: true }) ?? (Config.Profiles.Count > 0 ? Config.Profiles[0] : null);
            bool batchWide = stage == BuildActionStage.BeforeBatch || stage == BuildActionStage.AfterBatch;
            var context = new BuildActionContext
            {
                Stage = stage,
                Config = Config,
                Version = row != null ? Config.VersionFor(row) : Config.VersionOrPlayerSettings,
                Target = row != null && !row.HasUnityBuildProfile ? row.Target : EditorUserBuildSettings.activeBuildTarget
            };
            if (!batchWide && row != null)
            {
                context.Profile = row;
                context.App = Config.FindApp(row.App);
                context.BuildType = Config.BuildTypeOf(row);
                context.AppId = context.App?.AppId ?? 0;
                context.DepotId = context.App?.DepotIdFor(row.Platform) ?? 0;
                context.Platform = SteamPlatforms.Name(row.Platform);
                context.BuildFolder = System.IO.Path.Combine(Config.ResolvedOutputRoot, Config.FolderNameFor(row, DateTime.Now));
                context.PlayerPath = System.IO.Path.Combine(context.BuildFolder, Config.ProductNameFor(row));
            }

            if (stage == BuildActionStage.AfterBatch)
            {
                context.Succeeded = true;
                context.BuildFolders = Builds.ConvertAll(build => build.FullPath);
            }

            return context;
        }
    }

    /// <summary>Two builds and their reports, as the Reports tab compares them; what changed is worked out once.</summary>
    internal sealed class BuildComparison
    {
        private List<BuildSizeChange> fileChanges;
        private List<BuildSizeChange> packChanges;
        private List<SizeCategory> leftGroups;
        private List<SizeCategory> rightGroups;
        private List<SizeCategory> leftTypes;
        private List<SizeCategory> rightTypes;

        public BuildComparison(SteamBuildInfo left, SteamBuildInfo right, BuildSizeReportData leftReport, BuildSizeReportData rightReport)
        {
            Left = left;
            Right = right;
            LeftReport = leftReport;
            RightReport = rightReport;
        }

        public SteamBuildInfo Left { get; }

        public SteamBuildInfo Right { get; }

        public BuildSizeReportData LeftReport { get; }

        public BuildSizeReportData RightReport { get; }

        public bool HasAssets => LeftReport.HasPackedAssets && RightReport.HasPackedAssets;

        public List<BuildSizeChange> FileChanges => fileChanges ??= BuildSizeCompare.Changes(LeftReport.Files, RightReport.Files);

        public List<BuildSizeChange> PackChanges => packChanges ??= BuildSizeCompare.Changes(LeftReport.Packs, RightReport.Packs);

        public List<SizeCategory> LeftGroups => leftGroups ??= BuildSizeCategories.ByFileGroup(LeftReport.Files);

        public List<SizeCategory> RightGroups => rightGroups ??= BuildSizeCategories.ByFileGroup(RightReport.Files);

        public List<SizeCategory> LeftTypes => leftTypes ??= BuildSizeCategories.ByAssetType(LeftReport.Packed);

        public List<SizeCategory> RightTypes => rightTypes ??= BuildSizeCategories.ByAssetType(RightReport.Packed);
    }
}
