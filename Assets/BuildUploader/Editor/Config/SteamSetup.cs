using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>The answers the setup asks for; everything else in a new config starts from the defaults.</summary>
    [Serializable]
    public sealed class SetupAnswers
    {
        /// <summary>Names the Steam app in the config; build profiles pick their app by it.</summary>
        public string AppName = string.Empty;

        /// <summary>0 when the game has no App ID yet.</summary>
        public uint AppId;

        /// <summary>The depot builds go to. 0 uses App ID + 1, Steam's first depot.</summary>
        public uint DepotId;

        /// <summary>Where builds are written. A relative path is taken from the project folder.</summary>
        public string OutputFolder = "Builds";

        /// <summary>The Steam account that uploads. Kept on this computer only, never in the config. Empty skips it.</summary>
        public string SteamAccount = string.Empty;

        /// <summary>Where the config asset goes, under Assets. Empty uses <see cref="SteamSetup.DefaultConfigPath"/>.</summary>
        public string ConfigPath = string.Empty;

        /// <summary>The app's depots for other platforms, besides the first (DepotId), such as macOS and Linux.</summary>
        public List<SetupDepot> MoreDepots = new();

        /// <summary>More Steam apps with App IDs of their own, such as a demo or a playtest.</summary>
        public List<SetupApp> MoreApps = new();
    }

    /// <summary>A depot the setup adds: its platform and ID.</summary>
    [Serializable]
    public sealed class SetupDepot
    {
        public DepotPlatform Platform = DepotPlatform.macOS;
        public uint DepotId;
    }

    /// <summary>Another Steam app the setup adds, such as a demo: its name, App ID and Windows depot.</summary>
    [Serializable]
    public sealed class SetupApp
    {
        public string Name = "Demo";
        public uint AppId;

        /// <summary>0 is the App ID + 1.</summary>
        public uint DepotId;
    }

    /// <summary>Makes a config from <see cref="SetupAnswers"/>: what the setup window and <see cref="Api.CreateConfig"/> share.</summary>
    public static class SteamSetup
    {
        public const string DefaultConfigPath = "Assets/SteamBuildConfig.asset";

        public static bool HasAnyConfig => AssetDatabase.FindAssets("t:" + nameof(SteamBuildConfig)).Length > 0;

        /// <summary>The game's name as Player Settings has it, for the first answer.</summary>
        public static string SuggestedAppName => string.IsNullOrWhiteSpace(PlayerSettings.productName) ? "My Game" : PlayerSettings.productName.Trim();

        /// <summary>Why a build folder will not do, or null when it will.</summary>
        public static string OutputFolderProblem(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return "Pick a folder.";
            }

            string full;
            try
            {
                full = SteamBuildConfig.ResolveProjectPath(folder).TrimEnd('\\', '/');
            }
            catch (Exception)
            {
                return "That is not a folder path.";
            }

            string project = SteamBuildConfig.ProjectFolder.TrimEnd('\\', '/');
            if (string.Equals(full, project, StringComparison.OrdinalIgnoreCase))
            {
                return "Not the project folder itself: pick or name a folder for builds, such as Builds.";
            }

            foreach (string unityFolder in new[] { "Assets", "Packages", "Library", "ProjectSettings", "UserSettings", "Temp" })
            {
                string inside = Path.Combine(project, unityFolder);
                if (string.Equals(full, inside, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(inside + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return $"Not inside {unityFolder}: Unity uses that folder, and builds there would be imported or deleted.";
                }
            }

            return null;
        }

        /// <summary>Why a config path will not do, or null when it will.</summary>
        public static string ConfigPathProblem(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            string normalized = path.Trim().Replace('\\', '/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal) || !normalized.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                return "The config has to be an .asset file under Assets, such as Assets/SteamBuildConfig.asset.";
            }

            return null;
        }

        /// <summary>
        /// Makes and saves a config from the answers: one Steam app, the default Release and Development profiles
        /// uploading to it, the build folder, and the Player Settings version. The account goes into this
        /// computer's user settings. A file already at the path is kept; the new config gets a free name next to it.
        /// </summary>
        public static SteamBuildConfig CreateConfig(SetupAnswers answers, out string path)
        {
            if (answers == null)
            {
                throw new ArgumentNullException(nameof(answers));
            }

            string folderProblem = OutputFolderProblem(answers.OutputFolder);
            if (folderProblem != null)
            {
                throw new InvalidOperationException(folderProblem);
            }

            string pathProblem = ConfigPathProblem(answers.ConfigPath);
            if (pathProblem != null)
            {
                throw new InvalidOperationException(pathProblem);
            }

            string appName = string.IsNullOrWhiteSpace(answers.AppName) ? SuggestedAppName : answers.AppName.Trim();
            var config = ScriptableObject.CreateInstance<SteamBuildConfig>();
            config.ResetToDefaults();
            config.BundleVersion = PlayerSettings.bundleVersion;
            config.OutputRoot = SteamBuildConfig.ToProjectRelative(SteamBuildConfig.ResolveProjectPath(answers.OutputFolder));
            SteamApp app = config.Apps[0];
            app.Name = appName;
            app.AppId = answers.AppId;
            DepotPlatform platform = config.Profiles.Select(profile => profile.Platform).FirstOrDefault(each => each.HasValue) ?? DepotPlatform.Windows;
            app.Depots = new List<SteamDepot>
            {
                new() { Platform = platform, DepotId = answers.AppId != 0 && answers.DepotId == answers.AppId + 1 ? 0 : answers.DepotId }
            };
            foreach (SteamBuildProfile profile in config.Profiles)
            {
                profile.App = appName;
            }

            // A depot per added platform, and a release profile that builds it. A macOS build only works when made
            // on a Mac, so elsewhere its profile starts off; so does one this Unity has no Build Support module for.
            SteamBuildProfile release = config.Profiles.FirstOrDefault(profile => profile.Label == "Release");
            foreach (SetupDepot depot in answers.MoreDepots ?? new List<SetupDepot>())
            {
                if (depot == null || app.DepotFor(depot.Platform) != null || SteamPlatforms.TargetFor(depot.Platform) is not { } target)
                {
                    continue;
                }

                app.Depots.Add(new SteamDepot { Platform = depot.Platform, DepotId = depot.DepotId });
                string name = SteamPlatforms.Name(depot.Platform);
                config.Profiles.Add(new SteamBuildProfile
                {
                    Label = "Release " + name,
                    Suffix = "MAIN " + name.ToUpperInvariant(),
                    App = appName,
                    BuildType = release?.BuildType ?? "Release",
                    Target = target,
                    Enabled = (depot.Platform != DepotPlatform.macOS || SteamCmd.IsMac) && SteamPlatforms.ModuleProblem(target).Length == 0
                });
            }

            // Another app, such as a demo: its own Windows depot and a profile that builds it.
            foreach (SetupApp more in answers.MoreApps ?? new List<SetupApp>())
            {
                if (more == null || string.IsNullOrWhiteSpace(more.Name) || config.FindApp(more.Name.Trim()) != null)
                {
                    continue;
                }

                string name = more.Name.Trim();
                config.Apps.Add(new SteamApp
                {
                    Name = name,
                    AppId = more.AppId,
                    Depots = new List<SteamDepot> { new() { Platform = DepotPlatform.Windows, DepotId = more.AppId != 0 && more.DepotId == more.AppId + 1 ? 0 : more.DepotId } }
                });
                string type = config.BuildTypeNames().FirstOrDefault(each => name.IndexOf(each, StringComparison.OrdinalIgnoreCase) >= 0) ?? release?.BuildType ?? "Release";
                config.Profiles.Add(new SteamBuildProfile
                {
                    Label = name,
                    Suffix = SteamBuildConfig.SanitizeFileName(name.ToUpperInvariant(), "APP"),
                    App = name,
                    BuildType = type
                });
            }

            string wanted = string.IsNullOrWhiteSpace(answers.ConfigPath) ? DefaultConfigPath : answers.ConfigPath.Trim().Replace('\\', '/');
            CreateFolders(Path.GetDirectoryName(wanted)?.Replace('\\', '/'));
            path = AssetDatabase.GenerateUniqueAssetPath(wanted);
            AssetDatabase.CreateAsset(config, path);
            AssetDatabase.SaveAssets();

            if (SteamCmd.IsValidUsername(answers.SteamAccount))
            {
                SteamBuildUserSettings.instance.SteamUsername = answers.SteamAccount;
            }

            BuildForSteamWindow.Remember(config);
            return config;
        }

        /// <summary>Makes each missing folder of an Assets path, so the asset can be created in it.</summary>
        private static void CreateFolders(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            CreateFolders(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
