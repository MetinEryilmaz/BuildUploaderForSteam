using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.Build.Profile;
#endif

namespace BuildUploader
{
    /// <summary>
    /// Builds rows of a config one after another. For each row it applies the row's overrides, switches to its
    /// Unity Build Profile, runs its before-build actions, waits for scripts to compile, builds, and then writes
    /// the build's manifest, steam_appid.txt, extra files and size report and runs its after-build actions.
    /// Rewriting a script reloads the editor's scripts, so where the batch is lives in the session and the batch
    /// carries on after the reload. At the end, or on a failure or cancel, every override and the active Build
    /// Profile are put back. Steps are driven from <see cref="EditorApplication.update"/>, which keeps running
    /// while the editor is in the background.
    /// </summary>
    [InitializeOnLoad]
    public static class SteamBuildRunner
    {
        private const string Prefix = "SteamBuildUploader.Batch.";
        private const string ActiveKey = Prefix + "Active";
        private const string IndexKey = Prefix + "Index";
        private const string ConfigKey = Prefix + "Config";
        private const string RowsKey = Prefix + "Rows";
        private const string VersionKey = Prefix + "Version";
        private const string OriginalsKey = Prefix + "Originals";
        private const string StartProfileKey = Prefix + "StartProfile";
        private const string PendingKey = Prefix + "Pending";
        private const string BuiltKey = Prefix + "Built";
        private const string StepKey = Prefix + "Step";
        private const string ResultKey = Prefix + "Result";

        /// <summary>Time a requested compile is given to start before the build goes ahead.</summary>
        private const double SettleSeconds = 0.5d;

        private static SteamBuildConfig config;
        private static List<SteamBuildProfile> queue;
        private static bool building;
        private static bool stepDue;
        private static bool waitingNoted;
        private static double stepNotBefore;

        static SteamBuildRunner()
        {
            EditorApplication.update += Pump;

            // A script reload in the middle of a batch: carry on from where the session says it was.
            if (IsRunning && SessionState.GetBool(PendingKey, false))
            {
                stepDue = true;
                stepNotBefore = 0d;
            }
        }

        /// <summary>Every status line the batch writes, as it writes it.</summary>
        public static event Action<string> StatusChanged;

        public static event Action BatchFinished;

        public static bool IsRunning => SessionState.GetBool(ActiveKey, false);

        /// <summary>Rows done so far and rows in the batch.</summary>
        public static (int Done, int Count) Progress
        {
            get
            {
                string rows = SessionState.GetString(RowsKey, string.Empty);
                int count = rows.Length == 0 ? 0 : rows.Split(',').Length;
                return (SessionState.GetInt(IndexKey, 0), count);
            }
        }

        /// <summary>The last status line of the running batch, or of the last one.</summary>
        public static string Step => SessionState.GetString(StepKey, string.Empty);

        /// <summary>How the last batch in this editor session ended, or null when none has.</summary>
        public static BatchResult LastResult
        {
            get
            {
                string json = SessionState.GetString(ResultKey, string.Empty);
                return json.Length == 0 ? null : JsonUtility.FromJson<BatchResult>(json);
            }
        }

        /// <summary>Builds the config's enabled rows.</summary>
        public static bool Start(SteamBuildConfig batchConfig) => Start(batchConfig, null);

        /// <summary>Builds the given rows of the config in its order, or its enabled rows when <paramref name="profiles"/> is null.</summary>
        public static bool Start(SteamBuildConfig batchConfig, IEnumerable<SteamBuildProfile> profiles)
        {
            if (IsRunning)
            {
                Raise("A batch is already building.");
                return false;
            }

            if (batchConfig == null)
            {
                Raise("No config given.");
                return false;
            }

            HashSet<SteamBuildProfile> wanted = profiles != null ? new HashSet<SteamBuildProfile>(profiles) : null;
            var rows = new List<int>();
            for (int i = 0; i < batchConfig.Profiles.Count; i++)
            {
                SteamBuildProfile profile = batchConfig.Profiles[i];
                if (profile != null && (wanted != null ? wanted.Contains(profile) : profile.Enabled))
                {
                    rows.Add(i);
                }
            }

            if (rows.Count == 0)
            {
                Raise(wanted != null ? "None of those profiles is in the config." : "No profile is enabled.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(batchConfig.OutputRoot))
            {
                Raise("No output folder is set.");
                return false;
            }

            config = batchConfig;
            queue = rows.Select(i => batchConfig.Profiles[i]).ToList();

            // BuildInfo.cs follows the build types; when it changed, the editor compiles before the first build.
            if (batchConfig.GenerateBuildInfo && BuildTypeSetup.State(batchConfig).Length > 0)
            {
                if (!BuildTypeSetup.Generate(batchConfig, out string generated))
                {
                    Raise(generated, true);
                    config = null;
                    queue = null;
                    return false;
                }

                Raise(generated);
            }

            string version = batchConfig.VersionOrPlayerSettings;
            if (PlayerSettings.bundleVersion != version)
            {
                PlayerSettings.bundleVersion = version;
            }

            SessionState.SetBool(ActiveKey, true);
            SessionState.SetInt(IndexKey, 0);
            SessionState.SetString(ConfigKey, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(batchConfig)));
            SessionState.SetString(RowsKey, string.Join(",", rows));
            SessionState.SetString(VersionKey, version);
            SessionState.SetString(OriginalsKey, SteamBuildOverrides.Serialize(SteamBuildOverrides.CaptureOriginals(batchConfig, queue)));
            SessionState.SetString(StartProfileKey, ActiveProfileGuid());
            SessionState.EraseString(BuiltKey);
            SessionState.EraseString(ResultKey);

            Raise($"Starting a batch of {queue.Count} build{(queue.Count == 1 ? string.Empty : "s")}.");
            var context = new BuildActionContext
            {
                Stage = BuildActionStage.BeforeBatch,
                Config = batchConfig,
                Version = version,
                Target = EditorUserBuildSettings.activeBuildTarget
            };
            if (!BuildActions.RunAll(batchConfig.BeforeBatch, context, out string error))
            {
                Finish(false, "Batch not started: " + error, runAfterBatch: false);
                return false;
            }

            BeginRow();
            return true;
        }

        public static void Cancel()
        {
            if (IsRunning)
            {
                Finish(false, "Batch cancelled.");
            }
        }

        private static void Pump()
        {
            if (!stepDue || building)
            {
                return;
            }

            if (!IsRunning)
            {
                stepDue = false;
                return;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                stepNotBefore = EditorApplication.timeSinceStartup + SettleSeconds;
                if (!waitingNoted)
                {
                    waitingNoted = true;
                    Raise("Waiting for scripts to compile…");
                }

                return;
            }

            if (EditorApplication.timeSinceStartup < stepNotBefore)
            {
                return;
            }

            stepDue = false;
            waitingNoted = false;
            BuildRow();
        }

        private static void QueueStep()
        {
            SessionState.SetBool(PendingKey, true);
            stepDue = true;
            stepNotBefore = EditorApplication.timeSinceStartup + SettleSeconds;
            EditorApplication.QueuePlayerLoopUpdate();
        }

        /// <summary>Puts the row's overrides, Build Profile and before-build actions in place; the build waits for any compile this causes.</summary>
        private static void BeginRow()
        {
            if (!TryLoad())
            {
                Finish(false, "The batch's config or rows are gone.");
                return;
            }

            int index = SessionState.GetInt(IndexKey, 0);
            if (index >= queue.Count)
            {
                Finish(true, BatchDoneMessage());
                return;
            }

            SteamBuildProfile profile = queue[index];
            Raise($"Preparing {index + 1}/{queue.Count}: {profile.Label}");

            Dictionary<string, string> originals = SteamBuildOverrides.Deserialize(SessionState.GetString(OriginalsKey, string.Empty));
            SteamBuildOverrides.Apply(SteamBuildOverrides.DesiredFor(config, profile, originals));
            SwitchProfile(profile);
            BuildTypeSetup.WriteData(config, BuildTypeSetup.BuildData(config, profile, profile.EffectiveTarget, config.VersionFor(profile)));

            BuildActionContext context = RowContext(profile, BuildActionStage.BeforeBuild, DateTime.Now);
            if (!BuildActions.RunAll(config.BeforeEachBuild, context, out string error) || !BuildActions.RunAll(profile.BeforeBuild, context, out error))
            {
                Finish(false, $"Build stopped before {profile.Label}: {error}");
                return;
            }

            AssetDatabase.Refresh();
            QueueStep();
        }

        private static void BuildRow()
        {
            if (!IsRunning || building)
            {
                return;
            }

            if (!TryLoad())
            {
                Finish(false, "The batch's config or rows are gone.");
                return;
            }

            SessionState.SetBool(PendingKey, false);
            int index = SessionState.GetInt(IndexKey, 0);
            if (index >= queue.Count)
            {
                Finish(true, BatchDoneMessage());
                return;
            }

            SteamBuildProfile profile = queue[index];
            DateTime startedAt = DateTime.Now;
            BuildActionContext context = RowContext(profile, BuildActionStage.BeforeBuild, startedAt);
            string folderName = Path.GetFileName(context.BuildFolder);

            Directory.CreateDirectory(context.BuildFolder);
            Raise($"Building {index + 1}/{queue.Count}: {folderName}");

            BuildReport report;
            building = true;
            try
            {
                report = BuildPlayer(profile, context);
            }
            catch (Exception exception)
            {
                building = false;
                Debug.LogException(exception);
                Finish(false, $"Build failed: {profile.Label} threw {exception.GetType().Name}: {exception.Message}");
                return;
            }

            building = false;
            if (report == null || report.summary.result != BuildResult.Succeeded)
            {
                string result = report == null ? "no report" : report.summary.result.ToString();
                Finish(false, $"Build failed: {profile.Label} ({result}). The console has Unity's errors.");
                return;
            }

            AfterBuild(profile, context, startedAt, report);
            string built = SessionState.GetString(BuiltKey, string.Empty);
            SessionState.SetString(BuiltKey, built.Length == 0 ? context.BuildFolder : built + "\n" + context.BuildFolder);

            context.Stage = BuildActionStage.AfterBuild;
            context.Report = report;
            if (!BuildActions.RunAll(profile.AfterBuild, context, out string error) || !BuildActions.RunAll(config.AfterEachBuild, context, out error))
            {
                SessionState.SetInt(IndexKey, index + 1);
                Finish(false, $"Batch stopped after {profile.Label}: {error}");
                return;
            }

            SessionState.SetInt(IndexKey, index + 1);
            if (index + 1 >= queue.Count)
            {
                Finish(true, BatchDoneMessage());
                return;
            }

            BeginRow();
        }

        private static BuildReport BuildPlayer(SteamBuildProfile profile, BuildActionContext context)
        {
#if UNITY_6000_0_OR_NEWER
            if (profile.UnityBuildProfile != null)
            {
                return BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
                {
                    buildProfile = profile.UnityBuildProfile,
                    locationPathName = context.PlayerPath,
                    options = profile.Options
                });
            }
#endif
            string define = config.BuildTypeDefines ? BuildTypeSetup.DefineFor(context.BuildType) : string.Empty;
            return BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                locationPathName = context.PlayerPath,
                target = context.Target,
                targetGroup = BuildPipeline.GetBuildTargetGroup(context.Target),
                options = profile.Options,
                extraScriptingDefines = define.Length > 0 ? new[] { define } : null
            });
        }

        private static BuildActionContext RowContext(SteamBuildProfile profile, BuildActionStage stage, DateTime when)
        {
            BuildTarget target = profile.HasUnityBuildProfile ? EditorUserBuildSettings.activeBuildTarget : profile.Target;
            string folder = Path.Combine(config.ResolvedOutputRoot, config.FolderNameFor(profile, when));
            SteamApp app = config.FindApp(profile.App);
            DepotPlatform? platform = SteamPlatforms.FromTarget(target);
            return new BuildActionContext
            {
                Stage = stage,
                Config = config,
                Profile = profile,
                App = app,
                BuildType = config.BuildTypeOf(profile),
                AppId = app?.AppId ?? 0,
                DepotId = app?.DepotIdFor(platform) ?? 0,
                Platform = SteamPlatforms.Name(platform),
                Version = config.VersionFor(profile),
                Target = target,
                BuildFolder = folder,
                PlayerPath = Path.Combine(folder, ExecutableName(config.ProductNameFor(profile), target))
            };
        }

        private static void AfterBuild(SteamBuildProfile profile, BuildActionContext context, DateTime startedAt, BuildReport report)
        {
            SteamApp app = context.App;
            string folder = context.BuildFolder;
            SteamBuildInfo.WriteManifest(folder, new SteamBuildManifest
            {
                Label = profile.Label,
                Suffix = profile.Suffix,
                Version = context.Version,
                ProductName = config.ProductNameFor(profile),
                AppName = app?.Name ?? string.Empty,
                AppId = context.AppId,
                DepotId = context.DepotId,
                BuildType = context.BuildType,
                Platform = context.Platform,
                Target = context.Target.ToString(),
                Executable = Path.GetFileName(context.PlayerPath),
                Development = (profile.Options & BuildOptions.Development) != 0,
                BuiltAt = startedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
            });

            if (config.WriteSteamAppIdFile && app is { AppId: > 0 })
            {
                File.WriteAllText(Path.Combine(folder, "steam_appid.txt"), app.AppId.ToString(CultureInfo.InvariantCulture));
            }

            foreach (BuildFileCopy copy in config.CopyIntoBuild)
            {
                CopyIntoBuild(copy, folder);
            }

            try
            {
                BuildSizeReport.Write(folder, report, new SteamUploadRules(config));
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[BuildUploader] The size report could not be written: " + exception.Message);
            }
        }

        private static void CopyIntoBuild(BuildFileCopy copy, string playerFolder)
        {
            if (copy == null)
            {
                return;
            }

            string source = config.ResolvePath(copy.SourceFolder);
            if (source.Length == 0 || !Directory.Exists(source))
            {
                Debug.LogWarning($"[BuildUploader] Nothing copied into the build: '{copy.SourceFolder}' does not exist.");
                return;
            }

            string destination = string.IsNullOrWhiteSpace(copy.Destination) ? playerFolder : Path.Combine(playerFolder, copy.Destination.Trim());
            string pattern = string.IsNullOrWhiteSpace(copy.SearchPattern) ? "*" : copy.SearchPattern.Trim();
            int copied = 0;
            foreach (string file in Directory.GetFiles(source, pattern, SearchOption.AllDirectories))
            {
                if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string target = Path.Combine(destination, SteamBuildConfig.RelativeTo(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target, true);
                copied++;
            }

            Debug.Log($"[BuildUploader] Copied {copied} file(s) from {copy.SourceFolder} into {destination}");
        }

        private static void Finish(bool succeeded, string message, bool runAfterBatch = true)
        {
            TryLoad();
            Raise(message, !succeeded);

            Dictionary<string, string> originals = SteamBuildOverrides.Deserialize(SessionState.GetString(OriginalsKey, string.Empty));
            if (originals.Count > 0)
            {
                SteamBuildOverrides.Apply(originals);
                Raise("Overrides put back.");
            }

            RestoreProfile();
            BuildTypeSetup.RestorePlayMode(config);

            string[] built = SessionState.GetString(BuiltKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            SteamBuildConfig finishedConfig = config;
            if (runAfterBatch && finishedConfig != null && finishedConfig.AfterBatch.Count > 0)
            {
                var context = new BuildActionContext
                {
                    Stage = BuildActionStage.AfterBatch,
                    Config = finishedConfig,
                    Version = SessionState.GetString(VersionKey, string.Empty),
                    Target = EditorUserBuildSettings.activeBuildTarget,
                    Succeeded = succeeded,
                    BuildFolders = built
                };
                if (!BuildActions.RunAll(finishedConfig.AfterBatch, context, out string error))
                {
                    Raise("An after-batch action failed: " + error);
                }
            }

            var result = new BatchResult
            {
                Succeeded = succeeded,
                Message = message,
                Config = finishedConfig != null ? AssetDatabase.GetAssetPath(finishedConfig) : string.Empty,
                Builds = new List<string>(built),
                FinishedAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture)
            };

            foreach (string key in new[] { ConfigKey, RowsKey, VersionKey, OriginalsKey, StartProfileKey, BuiltKey })
            {
                SessionState.EraseString(key);
            }

            SessionState.EraseInt(IndexKey);
            SessionState.EraseBool(ActiveKey);
            SessionState.EraseBool(PendingKey);
            config = null;
            queue = null;
            building = false;
            stepDue = false;
            waitingNoted = false;
            AssetDatabase.Refresh();

            if (succeeded && finishedConfig != null && finishedConfig.UploadAfterBatch && built.Length > 0)
            {
                // Every app the batch built goes up, each with its other platforms' builds of the same version and type.
                List<SteamBuildInfo> builds = built.Select(SteamBuildInfo.TryRead).Where(build => build is { IsValid: true }).ToList();
                List<SteamBuildInfo> upload = SteamUploadService.WithCompanions(builds, finishedConfig);
                string uploadMessage = "the batch made no build that can be uploaded.";
                bool started = upload.Count > 0 && SteamUploadService.TryUpload(upload, finishedConfig, null, out uploadMessage);
                result.UploadStarted = started;
                Raise(started ? uploadMessage : "Upload after batch skipped: " + uploadMessage);
            }

            SessionState.SetString(ResultKey, JsonUtility.ToJson(result));
            BatchFinished?.Invoke();
        }

        private static string BatchDoneMessage()
        {
            int count = queue?.Count ?? 0;
            return $"Batch done: {count} build{(count == 1 ? string.Empty : "s")} in {config?.ResolvedOutputRoot}";
        }

        private static bool TryLoad()
        {
            if (config != null && queue is { Count: > 0 })
            {
                return true;
            }

            config = AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(AssetDatabase.GUIDToAssetPath(SessionState.GetString(ConfigKey, string.Empty)));
            if (config == null)
            {
                return false;
            }

            config.Upgrade();

            queue = new List<SteamBuildProfile>();
            foreach (string part in SessionState.GetString(RowsKey, string.Empty).Split(','))
            {
                if (int.TryParse(part, out int row) && row >= 0 && row < config.Profiles.Count && config.Profiles[row] != null)
                {
                    queue.Add(config.Profiles[row]);
                }
            }

            return queue.Count > 0;
        }

        private static string ActiveProfileGuid()
        {
#if UNITY_6000_0_OR_NEWER
            BuildProfile active = BuildProfile.GetActiveBuildProfile();
            return active != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(active)) : string.Empty;
#else
            return string.Empty;
#endif
        }

        private static void SwitchProfile(SteamBuildProfile profile)
        {
#if UNITY_6000_0_OR_NEWER
            Activate(profile.UnityBuildProfile != null ? profile.UnityBuildProfile : RestoreTarget());
#endif
        }

        private static void RestoreProfile()
        {
#if UNITY_6000_0_OR_NEWER
            BuildProfile restore = RestoreTarget();
            if (restore != null)
            {
                Activate(restore);
            }
            else if (BuildProfile.GetActiveBuildProfile() != null && SessionState.GetString(StartProfileKey, string.Empty).Length == 0)
            {
                Raise($"The active Build Profile was left on {BuildProfile.GetActiveBuildProfile().name}; set Restore Build Profile in Settings to switch back by itself.");
            }
#endif
        }

#if UNITY_6000_0_OR_NEWER
        /// <summary>The config's restore profile, or the one active when the batch started.</summary>
        private static BuildProfile RestoreTarget()
        {
            if (config != null && config.RestoreBuildProfile != null)
            {
                return config.RestoreBuildProfile;
            }

            string guid = SessionState.GetString(StartProfileKey, string.Empty);
            return guid.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<BuildProfile>(AssetDatabase.GUIDToAssetPath(guid));
        }

        private static void Activate(BuildProfile profile)
        {
            if (profile == null || BuildProfile.GetActiveBuildProfile() == profile)
            {
                return;
            }

            Raise($"Switching the active Build Profile to {profile.name}.");
            BuildProfile.SetActiveBuildProfile(profile);
        }
#endif

        private static string ExecutableName(string productName, BuildTarget target)
        {
            string name = SteamBuildConfig.SanitizeFileName(productName, "Player");
            switch (target)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                    return name + ".exe";
                case BuildTarget.StandaloneOSX:
                    return name + ".app";
                case BuildTarget.StandaloneLinux64:
                    return name + ".x86_64";
                default:
                    return name;
            }
        }

        private static void Raise(string message, bool error = false)
        {
            if (error)
            {
                Debug.LogError("[BuildUploader] " + message);
            }
            else
            {
                Debug.Log("[BuildUploader] " + message);
            }

            SessionState.SetString(StepKey, message);
            StatusChanged?.Invoke(message);
        }
    }

    /// <summary>How a batch ended.</summary>
    [Serializable]
    public sealed class BatchResult
    {
        public bool Succeeded;
        public string Message = string.Empty;
        public string Config = string.Empty;
        public List<string> Builds = new();
        public bool UploadStarted;
        public string FinishedAt = string.Empty;
    }
}
