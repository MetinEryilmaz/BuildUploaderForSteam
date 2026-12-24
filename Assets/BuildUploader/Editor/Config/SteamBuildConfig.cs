using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Serialization;
using Object = UnityEngine.Object;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.Build.Profile;
#endif

namespace BuildUploader
{
    /// <summary>
    /// Everything the window needs to know about a project: where builds go and how their folders are named,
    /// the Steam apps and depots they are uploaded to, what never ships, what runs before and after each
    /// build, and the profiles of a batch. The tool itself knows no game; a project describes itself here.
    /// The asset is meant to be shared: what belongs to one machine or person lives in
    /// <see cref="SteamBuildUserSettings"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "SteamBuildConfig", menuName = "Build Uploader for Steam/Config")]
    public sealed class SteamBuildConfig : ScriptableObject
    {
        public const string FolderNameTokens = "{product} {version} {label} {suffix} {buildtype} {platform} {app} {appname} {date} {time}";
        public static readonly string[] DefaultBuildTypes = { "Release", "Demo", "Playtest", "Dev" };

        /// <summary>The layout of the data; a config saved by an earlier version is brought up to date when it is loaded.</summary>
        internal const int CurrentDataVersion = 2;
        public const string DefaultFolderNameTemplate = "{product}_v{version} {suffix}";

        [Tooltip("Where builds are written, one folder per build. A relative path is taken from the project folder.")]
        public string OutputRoot = "Builds";

        [Tooltip("Name of each build's folder. Tokens: " + FolderNameTokens)]
        public string FolderNameTemplate = DefaultFolderNameTemplate;

        [Tooltip("Written to Player Settings before a batch. Empty keeps the Player Settings version.")]
        public string BundleVersion = string.Empty;

        [Tooltip("After a successful batch, upload its builds: each app's depots go up together as one Steam build.")]
        public bool UploadAfterBatch;

        [Tooltip("Upload as a preview: SteamCMD checks and reports the build without sending it.")]
        public bool PreviewUploads;

        public List<SteamApp> Apps = new();

        [Tooltip("Where the build types profiles pick from come from: this list, or an enum the game already has.")]
        public BuildTypeSource BuildTypeSource = BuildTypeSource.List;

        [Tooltip("The kinds of build the game tells apart. The game reads the one it was built as from BuildInfo.BuildType.")]
        public List<string> BuildTypes = new(DefaultBuildTypes);

        [Tooltip("The project's own enum of build types, as \"Namespace.Type, Assembly\".")]
        public string BuildTypeEnum = string.Empty;

        [Tooltip("Write BuildInfo.cs (enum BuildType and class BuildInfo) into the project, and stamp each build's values for it.")]
        public bool GenerateBuildInfo;

        [Tooltip("Namespace of the generated BuildType and BuildInfo. Empty puts them in the global namespace.")]
        public string BuildInfoNamespace = string.Empty;

        [Tooltip("Also define BUILD_<TYPE> (BUILD_DEMO, BUILD_RELEASE…) for each build, so code can be left out with #if.")]
        public bool BuildTypeDefines;

        [Tooltip("Values every build also writes into the project, and puts back after the batch.")]
        public List<BuildValueLink> BuildValueLinks = new();

        [Tooltip("A folder whose name contains one of these is neither copied to staging nor uploaded.")]
        public List<string> SkipFolderMarkers = new()
        {
            "DONT UPLOAD",
            "DO NOT SEND",
            "DoNotShip",
            "DontShipItWithYourGame",
            "BackUpThisFolder_ButDontShip"
        };

        [Tooltip("Written as the depot's FileExclusion lines: copied into staging, left out by Steam. " +
                 "Valve asks for steam_appid.txt to stay out of the depot, so SteamAPI.RestartAppIfNecessary works for players.")]
        public List<string> DepotFileExclusions = new() { "*.pdb", "steam_appid.txt" };

#if UNITY_6000_0_OR_NEWER
        [Tooltip("Active Unity Build Profile to switch back to after a batch, and for rows without one. Empty uses the one active when the batch started.")]
        public BuildProfile RestoreBuildProfile;
#endif

        [Tooltip("Write steam_appid.txt next to the player, so a build started outside Steam knows its app.")]
        public bool WriteSteamAppIdFile = true;

        [Tooltip("Files copied next to the player after every build, keeping sub-folders.")]
        public List<BuildFileCopy> CopyIntoBuild = new();

        [Tooltip("Run once when a batch starts, before anything is changed. A method returning false stops the batch.")]
        public List<BuildAction> BeforeBatch = new();

        [Tooltip("Run before every build, once its overrides and Build Profile are in place. A method returning false stops the batch.")]
        public List<BuildAction> BeforeEachBuild = new();

        [Tooltip("Run after every build that succeeded, once its folder is complete. A method returning false stops the batch.")]
        public List<BuildAction> AfterEachBuild = new();

        [Tooltip("Run once when a batch ends, whether it succeeded or not, after the project is put back.")]
        public List<BuildAction> AfterBatch = new();

        public List<SteamBuildProfile> Profiles = new();

        // Earlier versions kept these per-machine values in the shared asset; they move to the user settings once.
        [SerializeField, HideInInspector, FormerlySerializedAs("ContentBuilderRoot")] private string legacyContentBuilderRoot = string.Empty;
        [SerializeField, HideInInspector, FormerlySerializedAs("UploadUsername")] private string legacyUploadUsername = string.Empty;

        // 0 in every config saved before 1.2, which had no field for it.
        [SerializeField, HideInInspector] private int dataVersion;

        /// <summary>Set when <see cref="Upgrade"/> changed the loaded config, until it is saved.</summary>
        [NonSerialized] private bool upgradedUnsaved;

        public static string ProjectFolder => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        /// <summary>The output folder as an absolute path, or empty when none is set.</summary>
        public string ResolvedOutputRoot => ResolveProjectPath(OutputRoot);

        public string VersionOrPlayerSettings => string.IsNullOrWhiteSpace(BundleVersion) ? PlayerSettings.bundleVersion : BundleVersion.Trim();

        /// <summary>A path as typed in a config: absolute, or relative to the project folder. Empty stays empty.</summary>
        public static string ResolveProjectPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string trimmed = path.Trim();
            return Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(ProjectFolder, trimmed));
        }

        /// <summary>A path inside the project as a relative one, so the config travels; anything else stays absolute.</summary>
        public static string ToProjectRelative(string absolute)
        {
            if (string.IsNullOrWhiteSpace(absolute))
            {
                return string.Empty;
            }

            string full = Path.GetFullPath(absolute).TrimEnd('\\', '/');
            string root = ProjectFolder.TrimEnd('\\', '/');
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                return ".";
            }

            return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(root.Length + 1).Replace('\\', '/')
                : full.Replace('\\', '/');
        }

        /// <summary>Path of a file under a folder, relative to it, with forward slashes.</summary>
        public static string RelativeTo(string folder, string file)
        {
            string root = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(file);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length) : Path.GetFileName(full);
        }

        public string ResolvePath(string path) => ResolveProjectPath(path);

        public SteamApp FindApp(string name)
        {
            foreach (SteamApp app in Apps)
            {
                if (app != null && string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return app;
                }
            }

            return null;
        }

        public SteamApp FindApp(uint appId)
        {
            foreach (SteamApp app in Apps)
            {
                if (app != null && app.AppId == appId)
                {
                    return app;
                }
            }

            return null;
        }

        public SteamApp FindApp(uint appId, uint depotId)
        {
            foreach (SteamApp app in Apps)
            {
                if (app != null && app.AppId == appId && app.FindDepot(depotId) != null)
                {
                    return app;
                }
            }

            return FindApp(appId);
        }

        /// <summary>The depot a profile uploads to: its app's depot for the platform it builds; null when there is none.</summary>
        public SteamDepot DepotFor(SteamBuildProfile profile, out SteamApp app)
        {
            app = FindApp(profile.App);
            DepotPlatform? platform = profile.Platform;
            return app != null && platform.HasValue ? app.DepotFor(platform.Value) : null;
        }

        /// <summary>The build types profiles pick from: this config's list, or the names of the project's own enum.</summary>
        public List<string> BuildTypeNames()
        {
            if (BuildTypeSource == BuildTypeSource.OwnEnum)
            {
                Type type = BuildTypeSetup.FindEnum(BuildTypeEnum);
                return type != null ? new List<string>(Enum.GetNames(type)) : new List<string>();
            }

            var names = new List<string>();
            foreach (string name in BuildTypes)
            {
                string trimmed = name?.Trim() ?? string.Empty;
                if (trimmed.Length > 0 && !names.Exists(other => string.Equals(other, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    names.Add(trimmed);
                }
            }

            return names;
        }

        /// <summary>The build type a profile builds as, spelled as the list spells it; empty when it is not in the list.</summary>
        public string BuildTypeOf(SteamBuildProfile profile)
        {
            string wanted = profile?.BuildType?.Trim() ?? string.Empty;
            return BuildTypeNames().Find(name => string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        }

        /// <summary>The app a build type is played as: that of the first profile of the type, the profiles that are on first.</summary>
        public SteamApp AppForBuildType(string buildType)
        {
            SteamBuildProfile match = null;
            foreach (SteamBuildProfile profile in Profiles)
            {
                if (profile != null && string.Equals(profile.BuildType, buildType, StringComparison.OrdinalIgnoreCase) && (match == null || (profile.Enabled && !match.Enabled)))
                {
                    match = profile;
                }
            }

            SteamApp app = match != null ? FindApp(match.App) : null;
            return app ?? Apps.Find(each => each != null);
        }

        public SteamBuildProfile FindProfile(string label)
        {
            foreach (SteamBuildProfile profile in Profiles)
            {
                if (profile != null && string.Equals(profile.Label, label, StringComparison.OrdinalIgnoreCase))
                {
                    return profile;
                }
            }

            return null;
        }

        /// <summary>The version a row builds: its Build Profile's own version when it overrides one, otherwise the batch version.</summary>
        public string VersionFor(SteamBuildProfile profile)
        {
#if UNITY_6000_0_OR_NEWER
            if (BuildProfilePlayerSettings.TryGetBundleVersion(profile.UnityBuildProfile, out string version))
            {
                return version;
            }
#endif
            return VersionOrPlayerSettings;
        }

        public string ProductNameFor(SteamBuildProfile profile)
        {
#if UNITY_6000_0_OR_NEWER
            if (BuildProfilePlayerSettings.TryGetProductName(profile.UnityBuildProfile, out string name))
            {
                return name;
            }
#endif
            return PlayerSettings.productName;
        }

        public string FolderNameFor(SteamBuildProfile profile, DateTime when)
        {
            SteamApp app = FindApp(profile.App);
            string template = string.IsNullOrWhiteSpace(FolderNameTemplate) ? DefaultFolderNameTemplate : FolderNameTemplate;
            string name = new StringBuilder(template)
                .Replace("{product}", ProductNameFor(profile))
                .Replace("{version}", VersionFor(profile))
                .Replace("{label}", profile.Label)
                .Replace("{suffix}", profile.Suffix)
                .Replace("{buildtype}", BuildTypeOf(profile))
                .Replace("{platform}", SteamPlatforms.Name(profile.Platform))
                .Replace("{app}", app != null ? app.AppId.ToString() : "0")
                .Replace("{appname}", app != null ? app.Name : string.Empty)
                .Replace("{date}", when.ToString("yyyy-MM-dd"))
                .Replace("{time}", when.ToString("HHmm"))
                .ToString();
            return SanitizeFileName(name, "Build");
        }

        /// <summary>What is wrong with a row before it can be built, or empty when nothing is.</summary>
        /// <summary>What a profile's build will likely get wrong but can still be built: a macOS build made off a Mac.</summary>
        public List<string> Warnings(SteamBuildProfile profile)
        {
            var warnings = new List<string>();
            string mac = SteamPlatforms.MacBuildWarning(profile?.Platform);
            if (mac.Length > 0)
            {
                warnings.Add(mac);
            }

            return warnings;
        }

        /// <summary>
        /// Says when the shared Scene List (File > Build Profiles > Scene List) has no scene turned on, so a profile
        /// without a Unity Build Profile of its own has nothing to build; empty otherwise.
        /// </summary>
        public static string SceneListProblem() =>
            EditorBuildSettings.scenes.Any(scene => scene.enabled && !string.IsNullOrEmpty(scene.path))
                ? string.Empty
                : "The Scene List is empty, so there is nothing to build: add the game's scenes in File > Build Profiles > Scene List.";

        public List<string> Problems(SteamBuildProfile profile)
        {
            var problems = new List<string>();
            SteamApp app = FindApp(profile.App);
            if (app == null)
            {
                problems.Add(string.IsNullOrWhiteSpace(profile.App) ? "No Steam app picked." : $"No Steam app named \"{profile.App}\".");
            }
            else
            {
                problems.AddRange(AppProblems(app));
                DepotPlatform? platform = profile.Platform;
                if (platform == null)
                {
                    problems.Add($"{profile.PlatformDisplay} is not a platform Steam ships (Windows, macOS or Linux).");
                }
                else if (app.DepotFor(platform.Value) == null)
                {
                    problems.Add($"Steam app \"{app.Name}\" has no {SteamPlatforms.Name(platform)} depot; add one on the Settings tab.");
                }
            }

            List<string> types = BuildTypeNames();
            if (types.Count > 0 && BuildTypeOf(profile).Length == 0)
            {
                problems.Add(string.IsNullOrWhiteSpace(profile.BuildType) ? "No build type picked." : $"\"{profile.BuildType}\" is not one of the build types.");
            }

            string module = SteamPlatforms.ModuleProblem(profile.EffectiveTarget);
            if (module.Length > 0)
            {
                problems.Add(module);
            }

            if (!profile.HasUnityBuildProfile && SceneListProblem().Length > 0)
            {
                problems.Add(SceneListProblem());
            }

            problems.AddRange(SteamBuildOverrides.Problems(profile));
            AddActionProblems(problems, "Before this build", profile.BeforeBuild);
            AddActionProblems(problems, "After this build", profile.AfterBuild);
            return problems;
        }

        public static List<string> AppProblems(SteamApp app)
        {
            var problems = new List<string>();
            if (app.AppId == 0)
            {
                problems.Add($"Steam app \"{app.Name}\" has no App ID.");
            }

            if (app.Depots.Count(depot => depot != null) == 0)
            {
                problems.Add($"Steam app \"{app.Name}\" has no depot.");
            }

            foreach (IGrouping<DepotPlatform, SteamDepot> platform in app.Depots.Where(depot => depot != null).GroupBy(depot => depot.Platform).Where(group => group.Count() > 1))
            {
                problems.Add($"Steam app \"{app.Name}\" has {platform.Count()} {SteamPlatforms.Name(platform.Key)} depots; builds only go to the first.");
            }

            foreach (IGrouping<uint, SteamDepot> same in app.Depots.Where(depot => depot != null).GroupBy(app.ResolveDepotId).Where(group => group.Key != 0 && group.Count() > 1))
            {
                problems.Add($"Steam app \"{app.Name}\" lists depot {same.Key} twice; give each platform its own depot (0 means App ID + 1).");
            }

            string branch = app.SetLiveBranch == null ? string.Empty : app.SetLiveBranch.Trim();
            if (IsDefaultBranch(branch))
            {
                problems.Add($"Steam app \"{app.Name}\" sets \"{branch}\" live; Steam only lets that branch be set live on the Steamworks site.");
            }

            return problems;
        }

        /// <summary>The default branch by either of its names: "default" on Steamworks, "public" in SteamCMD.</summary>
        public static bool IsDefaultBranch(string branch) =>
            string.Equals(branch?.Trim(), "default", StringComparison.OrdinalIgnoreCase) || string.Equals(branch?.Trim(), "public", StringComparison.OrdinalIgnoreCase);

        /// <summary>Why an upload cannot be set live on this branch; empty when it can, and for no branch at all.</summary>
        public static string BranchProblem(string branch)
        {
            string name = (branch ?? string.Empty).Trim();
            return name.Length == 0 ? string.Empty
                : IsDefaultBranch(name) ? $"An upload cannot set \"{name}\" live: Steam only lets the default branch be set live on the Steamworks site. Name a beta branch, or none."
                : name.Any(char.IsControl) ? "The branch name has a line break or another control character in it."
                : string.Empty;
        }

        /// <summary>Problems with the batch-wide actions, which every row runs.</summary>
        public List<string> ActionProblems()
        {
            var problems = new List<string>();
            AddActionProblems(problems, "Before batch", BeforeBatch);
            AddActionProblems(problems, "Before each build", BeforeEachBuild);
            AddActionProblems(problems, "After each build", AfterEachBuild);
            AddActionProblems(problems, "After batch", AfterBatch);
            return problems;
        }

        public static string SanitizeFileName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return fallback;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(name.Length);
            foreach (char character in name)
            {
                if (Array.IndexOf(invalid, character) < 0)
                {
                    builder.Append(character);
                }
            }

            string sanitized = builder.ToString().Trim().TrimEnd('.');
            return sanitized.Length == 0 ? fallback : sanitized;
        }

        public void ResetToDefaults()
        {
            Apps = new List<SteamApp> { new() { Name = "Main", Depots = new List<SteamDepot> { new() { Platform = DepotPlatform.Windows } } } };
            Profiles = new List<SteamBuildProfile>
            {
                new() { Label = "Development", Suffix = "DEV", App = "Main", BuildType = "Dev", Options = BuildOptions.Development, Enabled = false },
                new() { Label = "Release", Suffix = "MAIN", App = "Main", BuildType = "Release" }
            };
            if (BuildTypeSource == BuildTypeSource.List && BuildTypes.Count == 0)
            {
                BuildTypes = new List<string>(DefaultBuildTypes);
            }

            dataVersion = CurrentDataVersion;
        }

        /// <summary>
        /// Brings a config saved by an earlier version up to date, in memory: each app's one depot becomes a depot
        /// for the platform of the profiles that use it; the same App ID entered twice, the old way to add a
        /// platform, becomes one app with both depots; each profile gets a build type guessed from its suffix.
        /// True when anything changed; <see cref="TakeUnsavedUpgrade"/> says it once more, so it can be saved.
        /// </summary>
        internal bool Upgrade()
        {
            if (dataVersion >= CurrentDataVersion)
            {
                return false;
            }

            Apps ??= new List<SteamApp>();
            Profiles ??= new List<SteamBuildProfile>();
            Apps.RemoveAll(app => app == null);
            foreach (SteamApp app in Apps)
            {
                DepotPlatform platform = DepotPlatform.Windows;
                foreach (SteamBuildProfile profile in Profiles)
                {
                    if (profile != null && SameName(profile.App, app.Name) && profile.Platform.HasValue)
                    {
                        platform = profile.Platform.Value;
                        break;
                    }
                }

                app.Depots = new List<SteamDepot> { new() { Platform = platform, DepotId = app.legacyDepotId } };
                app.legacyDepotId = 0;
            }

            for (int i = 0; i < Apps.Count; i++)
            {
                SteamApp keep = Apps[i];
                for (int j = Apps.Count - 1; j > i; j--)
                {
                    SteamApp other = Apps[j];
                    if (keep.AppId == 0 || other.AppId != keep.AppId)
                    {
                        continue;
                    }

                    foreach (SteamDepot depot in other.Depots)
                    {
                        if (keep.FindDepot(other.ResolveDepotId(depot)) == null)
                        {
                            keep.Depots.Add(new SteamDepot { Platform = depot.Platform, DepotId = depot.DepotId });
                        }
                    }

                    if (string.IsNullOrWhiteSpace(keep.SetLiveBranch))
                    {
                        keep.SetLiveBranch = other.SetLiveBranch;
                    }

                    foreach (SteamBuildProfile profile in Profiles)
                    {
                        if (profile != null && SameName(profile.App, other.Name))
                        {
                            profile.App = keep.Name;
                        }
                    }

                    Apps.RemoveAt(j);
                }
            }

            if (BuildTypes == null || BuildTypes.Count == 0)
            {
                BuildTypes = new List<string>(DefaultBuildTypes);
            }

            foreach (SteamBuildProfile profile in Profiles)
            {
                if (profile != null && string.IsNullOrWhiteSpace(profile.BuildType))
                {
                    profile.BuildType = GuessBuildType(profile);
                }
            }

            dataVersion = CurrentDataVersion;
            upgradedUnsaved = true;
            return true;
        }

        /// <summary>True once after <see cref="Upgrade"/> changed the config, so the caller saves it.</summary>
        internal bool TakeUnsavedUpgrade()
        {
            bool unsaved = upgradedUnsaved;
            upgradedUnsaved = false;
            return unsaved;
        }

        /// <summary>A build type for a profile made before there were any: from its suffix, label and options.</summary>
        internal string GuessBuildType(SteamBuildProfile profile)
        {
            string text = " " + Regex.Replace($"{profile.Suffix} {profile.Label}".ToUpperInvariant(), "[^A-Z0-9]+", " ") + " ";
            string guess = text.Contains("DEMO") ? "Demo"
                : text.Contains("PLAYTEST") || text.Contains(" PT ") ? "Playtest"
                : text.Contains(" DEV") || (profile.Options & BuildOptions.Development) != 0 ? "Dev"
                : "Release";
            List<string> names = BuildTypeNames();
            return names.Find(name => string.Equals(name, guess, StringComparison.OrdinalIgnoreCase)) ?? (names.Count > 0 ? names[0] : guess);
        }

        private static bool SameName(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Moves the account name an earlier version kept in this shared asset into the user settings, where it
        /// belongs, and clears it and the old SteamCMD folder here: the tool now keeps its own SteamCMD. True when
        /// the asset changed.
        /// </summary>
        internal bool MoveMachineSettings(SteamBuildUserSettings settings)
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(legacyContentBuilderRoot))
            {
                legacyContentBuilderRoot = string.Empty;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(legacyUploadUsername))
            {
                if (string.IsNullOrWhiteSpace(settings.SteamUsername))
                {
                    settings.SteamUsername = legacyUploadUsername;
                }

                legacyUploadUsername = string.Empty;
                changed = true;
            }

            return changed;
        }

        private static void AddActionProblems(List<string> problems, string list, List<BuildAction> actions)
        {
            if (actions == null)
            {
                return;
            }

            foreach (BuildAction action in actions)
            {
                if (action != null && action.Enabled && !BuildActions.TryResolve(action, out _, out string error))
                {
                    problems.Add($"{list}: {error}");
                }
            }
        }

        private void Reset() => ResetToDefaults();
    }

    /// <summary>The operating system a depot's files are for. A profile uploads to the depot of the platform it builds.</summary>
    public enum DepotPlatform
    {
        Windows,
        [InspectorName("macOS")] macOS,
        Linux,
        [InspectorName("Any platform")] Any
    }

    /// <summary>One depot of a Steam app: the files of one platform.</summary>
    [Serializable]
    public sealed class SteamDepot
    {
        [Tooltip("Builds for this platform upload here. Any platform takes the platforms no other depot of the app has.")]
        public DepotPlatform Platform = DepotPlatform.Windows;

        [Tooltip("The depot's ID from Steamworks (SteamPipe > Depots). 0 uses App ID + 1, the app's first depot.")]
        public uint DepotId;
    }

    /// <summary>
    /// A Steam app: the game, its demo or a playtest, each with its own App ID. Its depots hold one platform
    /// each; an upload sends the builds of all of them together, as one Steam build.
    /// </summary>
    [Serializable]
    public sealed class SteamApp
    {
        public string Name = "Main";

        public uint AppId;

        [Tooltip("One depot per platform the app ships on. A profile uploads to the depot of the platform it builds.")]
        public List<SteamDepot> Depots = new() { new SteamDepot() };

        [Tooltip("Beta branch the upload is set live on. Empty sets nothing live; Steam never lets SteamCMD set the default branch live.")]
        public string SetLiveBranch = string.Empty;

        // Before 1.2 an app had one depot; a second platform was the same App ID added again.
        [SerializeField, HideInInspector, FormerlySerializedAs("DepotId")] internal uint legacyDepotId;

        /// <summary>A depot's ID, with 0 read as App ID + 1.</summary>
        public uint ResolveDepotId(SteamDepot depot) => depot == null ? 0 : depot.DepotId != 0 ? depot.DepotId : AppId == 0 ? 0 : AppId + 1;

        /// <summary>The depot builds for a platform go to: the one for that platform, else one for any platform, else null.</summary>
        public SteamDepot DepotFor(DepotPlatform platform)
        {
            SteamDepot any = null;
            foreach (SteamDepot depot in Depots)
            {
                if (depot == null)
                {
                    continue;
                }

                if (depot.Platform == platform)
                {
                    return depot;
                }

                any ??= depot.Platform == DepotPlatform.Any ? depot : null;
            }

            return any;
        }

        /// <summary>The ID of the depot builds for a platform go to; 0 when the app has none for it.</summary>
        public uint DepotIdFor(DepotPlatform? platform) => platform.HasValue ? ResolveDepotId(DepotFor(platform.Value)) : 0;

        /// <summary>The depot with this ID, or null.</summary>
        public SteamDepot FindDepot(uint depotId)
        {
            foreach (SteamDepot depot in Depots)
            {
                if (depot != null && ResolveDepotId(depot) == depotId)
                {
                    return depot;
                }
            }

            return null;
        }

        [Obsolete("An app has a depot per platform: use DepotFor or DepotIdFor.")]
        public uint ResolvedDepotId => Depots.Count > 0 ? ResolveDepotId(Depots[0]) : 0;
    }

    /// <summary>Platforms as Steam's depots know them.</summary>
    public static class SteamPlatforms
    {
        /// <summary>The depot platform of a build target; null for a target Steam does not ship, such as Android.</summary>
        public static DepotPlatform? FromTarget(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                    return DepotPlatform.Windows;
                case BuildTarget.StandaloneOSX:
                    return DepotPlatform.macOS;
                case BuildTarget.StandaloneLinux64:
                    return DepotPlatform.Linux;
                default:
                    return null;
            }
        }

        /// <summary>The build target that makes a platform's depot: 64-bit for Windows. Null for Any.</summary>
        public static BuildTarget? TargetFor(DepotPlatform platform) => platform switch
        {
            DepotPlatform.Windows => BuildTarget.StandaloneWindows64,
            DepotPlatform.macOS => BuildTarget.StandaloneOSX,
            DepotPlatform.Linux => BuildTarget.StandaloneLinux64,
            _ => null
        };

        /// <summary>
        /// Says when this editor cannot build for a target because its Build Support module is not installed;
        /// empty when it can.
        /// </summary>
        public static string ModuleProblem(BuildTarget target)
        {
            if (BuildPipeline.IsBuildTargetSupported(BuildPipeline.GetBuildTargetGroup(target), target))
            {
                return string.Empty;
            }

            string name = Name(FromTarget(target));
            if (name.Length == 0)
            {
                name = target.ToString();
            }

            return $"This Unity cannot build for {name} yet: add \"{name} Build Support\" in Unity Hub (Installs, the gear next to this Unity version, Add modules), then restart Unity.";
        }

        /// <summary>The depot platform of a target written as text, as manifests keep it.</summary>
        public static DepotPlatform? FromTargetName(string target) =>
            Enum.TryParse(target, out BuildTarget parsed) ? FromTarget(parsed) : null;

        /// <summary>A platform as text: Windows, macOS, Linux; also what BuildInfo.Platform holds.</summary>
        public static string Name(DepotPlatform? platform) =>
            platform == null ? string.Empty : platform == DepotPlatform.Any ? "Any platform" : platform.Value.ToString();

        /// <summary>
        /// Why a macOS build made on Windows or Linux will most likely not start on a Mac, or empty. Windows cannot
        /// keep the app's executable flag, neither can code-sign it, Apple silicon Macs refuse unsigned code, and
        /// Unity builds IL2CPP for macOS only on a Mac with Xcode. On a Mac, Unity signs the app itself.
        /// </summary>
        public static string MacBuildWarning(DepotPlatform? platform)
        {
            if (platform != DepotPlatform.macOS || Editor == DepotPlatform.macOS)
            {
                return string.Empty;
            }

            string host = Editor == DepotPlatform.Linux ? "Linux, which cannot code-sign the app" : "Windows, which cannot keep the app's executable flag or code-sign it";
            string text = $"This macOS build is made on {host}. Apple silicon Macs refuse to run unsigned apps, so it will most likely not start on a Mac. " +
                          "Build and upload the macOS version on a Mac, where Unity signs the app.";
            return UsesIl2Cpp ? text + " This project also uses IL2CPP, which Unity builds for macOS only on a Mac with Xcode, so the build will fail here." : text;
        }

        /// <summary>Whether the project's standalone players use IL2CPP (the project setting; a Build Profile can override it).</summary>
        private static bool UsesIl2Cpp
        {
            get
            {
#if UNITY_2021_2_OR_NEWER
                return PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone) == ScriptingImplementation.IL2CPP;
#else
                return PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone) == ScriptingImplementation.IL2CPP;
#endif
            }
        }

        /// <summary>The platform the editor runs on.</summary>
        public static DepotPlatform Editor =>
            Application.platform == RuntimePlatform.OSXEditor ? DepotPlatform.macOS
            : Application.platform == RuntimePlatform.LinuxEditor ? DepotPlatform.Linux
            : DepotPlatform.Windows;
    }

    /// <summary>Where the build types profiles pick from come from.</summary>
    public enum BuildTypeSource
    {
        [InspectorName("This list")] List,
        [InspectorName("An enum in my project")] OwnEnum
    }

    /// <summary>A value every build sets in the project: its build type, App ID, version and so on.</summary>
    public enum BuildValue
    {
        [InspectorName("Build type")] BuildType,
        [InspectorName("App ID")] AppId,
        [InspectorName("Depot ID")] DepotId,
        Version,
        Platform,
        [InspectorName("Profile name")] ProfileLabel,
        Development
    }

    /// <summary>
    /// A build value written into the project for each build and put back after the batch: a field's
    /// initialiser in a C# script (the editor recompiles), or a serialized property on an asset (it does not).
    /// </summary>
    [Serializable]
    public sealed class BuildValueLink
    {
        public BuildValue Value;

        [Tooltip("A C# script, whose field initialiser is rewritten (the editor recompiles), or an asset such as a ScriptableObject, whose property is set (no recompile).")]
        public Object Target;

        [Tooltip("The field in the script, such as BuildType, or the property path on the asset, such as settings.buildType.")]
        public string Member = string.Empty;
    }

    /// <summary>One row of a batch: what to build, which app it is for, and what to change in the project while it builds.</summary>
    [Serializable]
    public sealed class SteamBuildProfile
    {
        public bool Enabled = true;

        public string Label = "Build";

        [Tooltip("Short tag for the folder name ({suffix}), such as DEV, DEMO or MAIN.")]
        public string Suffix = "DEV";

        [Tooltip("What kind of build this is: Release, Demo, Playtest… The game reads it from BuildInfo.BuildType. The list is on the Settings tab.")]
        public string BuildType = string.Empty;

        [Tooltip("Name of the Steam app this build is uploaded to. The depot is the app's depot for the platform built.")]
        public string App = "Main";

#if UNITY_6000_0_OR_NEWER
        [Tooltip("Unity Build Profile whose scenes, platform and scripting defines this build uses. Empty builds the enabled scenes for the target below.")]
        public BuildProfile UnityBuildProfile;
#endif

        [Tooltip("Platform built when no Unity Build Profile is set.")]
        public BuildTarget Target = BuildTarget.StandaloneWindows64;

        public BuildOptions Options = BuildOptions.None;

        [Tooltip("Field initialisers rewritten in a C# script for this build and put back afterwards.")]
        public List<SourceFieldOverride> SourceOverrides = new();

        [Tooltip("Serialized properties set on an asset for this build and put back afterwards.")]
        public List<AssetPropertyOverride> AssetOverrides = new();

        [Tooltip("Run before this build, after the batch's Before each build actions. A method returning false stops the batch.")]
        public List<BuildAction> BeforeBuild = new();

        [Tooltip("Run after this build succeeded, before the batch's After each build actions. A method returning false stops the batch.")]
        public List<BuildAction> AfterBuild = new();

        public bool HasUnityBuildProfile
        {
            get
            {
#if UNITY_6000_0_OR_NEWER
                return UnityBuildProfile != null;
#else
                return false;
#endif
            }
        }

        public string PlatformDisplay
        {
            get
            {
#if UNITY_6000_0_OR_NEWER
                if (UnityBuildProfile != null)
                {
                    return UnityBuildProfile.name;
                }
#endif
                return Target.ToString();
            }
        }

        /// <summary>The target this profile builds: its Unity Build Profile's, or <see cref="Target"/>.</summary>
        public BuildTarget EffectiveTarget
        {
            get
            {
#if UNITY_6000_0_OR_NEWER
                if (UnityBuildProfile != null && BuildProfilePlayerSettings.TryGetBuildTarget(UnityBuildProfile, out BuildTarget target))
                {
                    return target;
                }
#endif
                return Target;
            }
        }

        /// <summary>The platform this profile builds for, which picks its app's depot; null for a target Steam does not ship.</summary>
        public DepotPlatform? Platform => SteamPlatforms.FromTarget(EffectiveTarget);
    }

    /// <summary>
    /// A field's initialiser in a script, such as <c>public static bool SendAnalytics = false;</c>, rewritten
    /// for one build. The value is written as it stands, so it is C#: <c>true</c>, <c>20</c>, <c>"text"</c>,
    /// <c>BuildKind.Demo</c>.
    /// </summary>
    [Serializable]
    public sealed class SourceFieldOverride
    {
        public MonoScript Script;
        public string Field = string.Empty;
        public string Value = string.Empty;
    }

    /// <summary>
    /// A serialized property on an asset set for one build. The value is a bool, number, text, an enum name
    /// or index, or an asset path or GUID for an object reference.
    /// </summary>
    [Serializable]
    public sealed class AssetPropertyOverride
    {
        public Object Asset;

        [Tooltip("The property path as the Inspector serializes it, such as m_Name or settings.isDemo.")]
        public string Property = string.Empty;

        public string Value = string.Empty;
    }

    [Serializable]
    public sealed class BuildFileCopy
    {
        [Tooltip("Folder to copy from. A relative path is taken from the project folder.")]
        public string SourceFolder = string.Empty;

        public string SearchPattern = "*";

        [Tooltip("Sub-folder next to the player to copy into. Empty copies beside the executable.")]
        public string Destination = string.Empty;
    }
}
