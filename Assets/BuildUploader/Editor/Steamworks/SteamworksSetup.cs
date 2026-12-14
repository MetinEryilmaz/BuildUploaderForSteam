using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace BuildUploader
{
    /// <summary>How one Steamworks check came out.</summary>
    public enum SteamworksState
    {
        Ok,
        Info,
        Problem
    }

    /// <summary>One Steamworks check: what it found, and the fix it offers, if any.</summary>
    public sealed class SteamworksItem
    {
        public string Id = string.Empty;
        public string Title = string.Empty;
        public SteamworksState State;
        public string Message = string.Empty;

        /// <summary>The fix <see cref="SteamworksSetup.Fix"/> takes for this, or empty.</summary>
        public string Fix = string.Empty;

        public string FixLabel = string.Empty;
    }

    /// <summary>What <see cref="SteamworksSetup.Check"/> found in the project.</summary>
    public sealed class SteamworksReport
    {
        /// <summary>"Steamworks.NET", "Facepunch.Steamworks", or empty when neither is in the project.</summary>
        public string Sdk = string.Empty;

        public string Version = string.Empty;
        public string Source = string.Empty;

        /// <summary>The SDK's folder, such as Packages/com.rlabrecque.steamworks.net.</summary>
        public string Folder = string.Empty;

        /// <summary>The App ID the fixes write: the config's first app.</summary>
        public uint AppId;

        public readonly List<SteamworksItem> Items = new();

        public bool HasSteamworksNet => Sdk == SteamworksSetup.SteamworksNetName;

        public int Problems => Items.Count(item => item.State == SteamworksState.Problem);
    }

    /// <summary>
    /// Whether the game itself is set up to use Steam, with Steamworks.NET: the SDK is in the project,
    /// steam_appid.txt in the project root holds the app's ID (Steam reads it in play mode), something starts
    /// Steam when the game starts (SteamManager in the first scene, or a script of the game's own), and
    /// SteamAPI.RestartAppIfNecessary is given the app's ID. Each problem comes with a fix. Building and
    /// uploading need none of this; only a game that uses Steam's features does.
    /// </summary>
    public static class SteamworksSetup
    {
        public const string SteamworksNetName = "Steamworks.NET";
        public const string PackageName = "com.rlabrecque.steamworks.net";

        /// <summary>The Package Manager git URL from Steamworks.NET's install guide; a release tag is added after #.</summary>
        public const string GitUrl = "https://github.com/rlabrecque/Steamworks.NET.git?path=/com.rlabrecque.steamworks.net";

        /// <summary>Steamworks.NET's own install guide. The tool sends people there instead of installing it: Asset Store
        /// tools may not add packages to a project.</summary>
        public const string InstallGuideUrl = "https://steamworks.github.io/installation/";

        /// <summary>rlabrecque's SteamManager, which Steamworks.NET's install guide recommends. Public domain.</summary>
        public const string SteamManagerUrl = "https://raw.githubusercontent.com/rlabrecque/Steamworks.NET-SteamManager/master/SteamManager.cs";

        public const string SteamManagerPath = "Assets/Scripts/Steamworks.NET/SteamManager.cs";

        public const string FixInstall = "install";
        public const string FixAppIdFile = "appid-file";
        public const string FixRestartAppId = "restart-appid";
        public const string FixGetSteamManager = "get-steammanager";
        public const string FixAddToScene = "add-to-scene";

        /// <summary>The checks read every script in Assets; after a change in the project they run again at most this often.</summary>
        private const double RecheckSeconds = 5d;

        private static readonly Regex StartCall = new(@"\bSteamAPI\s*\.\s*Init(Ex|Safe)?\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex ManagerUse = new(@"\bSteamManager\s*\.\s*Initialized\b", RegexOptions.CultureInvariant);

        // SteamAPI.RestartAppIfNecessary(<argument>), with up to two levels of brackets in the argument.
        private static readonly Regex RestartCall = new(
            @"\bSteamAPI\s*\.\s*RestartAppIfNecessary\s*\(\s*(?<arg>(?:[^()]|\((?:[^()]|\([^()]*\))*\))*)\)",
            RegexOptions.CultureInvariant);

        private static readonly Regex InvalidAppId = new(@"^AppId_t\s*\.\s*Invalid$", RegexOptions.CultureInvariant);
        private static readonly Regex LiteralAppId = new(
            @"^(?:\(\s*AppId_t\s*\)\s*\(?\s*(?<n>\d+)[uU]?\s*\)?|new\s+AppId_t\s*\(\s*(?:\(\s*uint\s*\)\s*)?(?<n>\d+)[uU]?\s*\))$",
            RegexOptions.CultureInvariant);

        private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        private static SteamworksReport cached;
        private static string cachedKey;
        private static bool stale;
        private static double checkedAt = -RecheckSeconds;
        private static Task<SteamworksReport> pending;
        private static string pendingKey;

        // The download in progress.
        private static UnityWebRequest web;
        private static Action<UnityWebRequest> webDone;
        private static string busyText = string.Empty;
        private static int progressId = -1;

        static SteamworksSetup()
        {
            EditorApplication.projectChanged += () => stale = true;
        }

        /// <summary>Says how an install or download ended: whether it worked, and a line for the user.</summary>
        public static event Action<bool, string> Finished;

        /// <summary>SteamManager is being downloaded.</summary>
        public static bool IsBusy => web != null;

        public static string BusyText => IsBusy ? busyText : string.Empty;

        /// <summary>0 to 1, or -1 when the progress is not known.</summary>
        public static float BusyProgress => web != null && web.downloadProgress > 0f ? web.downloadProgress : -1f;

        /// <summary>
        /// The checks' results, worked out now when they are out of date. They read every script in Assets, so
        /// they are kept: run again when the App IDs or the platform change, when <paramref name="force"/> is
        /// set, or a few seconds after something in the project changed. The window uses <see cref="Peek"/>.
        /// </summary>
        public static SteamworksReport Check(SteamBuildConfig config, bool force = false)
        {
            uint[] appIds = AppIds(config);
            string key = KeyOf(appIds);
            if (cached != null && cachedKey == key && !force && !Expired)
            {
                return cached;
            }

            Keep(Evaluate(Gather(appIds)), key);
            return cached;
        }

        /// <summary>
        /// The last results, for a window that must not wait: when they are out of date the scripts are read again
        /// on a worker thread, and a later call returns the new results. Null until the first check is done.
        /// </summary>
        public static SteamworksReport Peek(SteamBuildConfig config)
        {
            if (pending is { IsCompleted: true })
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                {
                    Keep(pending.Result, pendingKey);
                }
                else
                {
                    Debug.LogWarning("[BuildUploader] The Steamworks check failed: " + pending.Exception?.GetBaseException().Message);
                    stale = false;
                }

                pending = null;
            }

            uint[] appIds = AppIds(config);
            string key = KeyOf(appIds);
            if (pending == null && (cached == null || cachedKey != key || Expired))
            {
                // What needs the asset database is gathered here, on the main thread; the files are read on a worker.
                Inputs inputs = Gather(appIds);
                pendingKey = key;
                checkedAt = EditorApplication.timeSinceStartup;
                stale = false;
                pending = Task.Run(() => Evaluate(inputs));
            }

            return cached != null && cachedKey == key ? cached : null;
        }

        /// <summary>Has the checks run again soon, for a "Check again" button.</summary>
        public static void Recheck()
        {
            stale = true;
            checkedAt = -RecheckSeconds;
        }

        private static bool Expired => stale && EditorApplication.timeSinceStartup - checkedAt > RecheckSeconds && !BuildPipeline.isBuildingPlayer;

        private static string KeyOf(uint[] appIds) => string.Join(",", appIds) + "|" + EditorUserBuildSettings.activeBuildTarget;

        private static void Keep(SteamworksReport report, string key)
        {
            cached = report;
            cachedKey = key;
            checkedAt = EditorApplication.timeSinceStartup;
            stale = false;
        }

        /// <summary>
        /// Applies one fix by its id (see <see cref="SteamworksItem.Fix"/>). <see cref="FixInstall"/> opens
        /// Steamworks.NET's install guide for the person to add it; <see cref="FixGetSteamManager"/> downloads from
        /// GitHub and carries on in the background; the rest are done when this returns. Nothing here asks: the window asks before calling it.
        /// </summary>
        public static bool Fix(string fix, SteamBuildConfig config, out string message)
        {
            SteamworksReport report = Check(config, true);
            bool done;
            switch ((fix ?? string.Empty).Trim().ToLowerInvariant())
            {
                case FixInstall:
                    done = StartInstall(report, out message);
                    break;
                case FixAppIdFile:
                    done = WriteAppIdFile(report, out message);
                    break;
                case FixRestartAppId:
                    done = SetRestartAppId(report, out message);
                    break;
                case FixGetSteamManager:
                    done = StartSteamManagerDownload(report, out message);
                    break;
                case FixAddToScene:
                    done = AddSteamManagerToScene(out message);
                    break;
                default:
                    message = $"No fix called \"{fix}\". Fixes: {FixInstall}, {FixAppIdFile}, {FixRestartAppId}, {FixGetSteamManager}, {FixAddToScene}.";
                    return false;
            }

            Recheck();
            return done;
        }

        /// <summary>The first enabled scene of the build, where SteamManager goes; empty when the build has none.</summary>
        public static string FirstBuildScene() =>
            EditorBuildSettings.scenes.FirstOrDefault(scene => scene.enabled && File.Exists(scene.path))?.path ?? string.Empty;

        /// <summary>The script edits <see cref="FixRestartAppId"/> would make: file and the argument it replaces.</summary>
        public static List<(string Path, string From)> RestartEdits(SteamworksReport report)
        {
            var edits = new List<(string, string)>();
            if (report.AppId == 0)
            {
                return edits;
            }

            foreach (ScriptText script in ProjectScripts(report.Folder))
            {
                foreach (Match call in RestartCall.Matches(script.Text))
                {
                    string arg = call.Groups["arg"].Value.Trim();
                    if (NeedsAppId(arg, report.AppId))
                    {
                        edits.Add((script.Path, arg));
                    }
                }
            }

            return edits;
        }

        /// <summary>What the checks need from the asset database, gathered on the main thread.</summary>
        private sealed class Inputs
        {
            public uint[] AppIds;
            public SteamworksReport Report;
            public List<string> ScriptPaths = new();
            public string AppIdFile = string.Empty;

            /// <summary>SteamManager.cs, the build scene holding it, and the build's first scene; empty when none.</summary>
            public string Manager = string.Empty;

            public string ManagerScene = string.Empty;
            public string FirstScene = string.Empty;
        }

        private static Inputs Gather(uint[] appIds)
        {
            var inputs = new Inputs
            {
                AppIds = appIds,
                Report = new SteamworksReport { AppId = appIds.Length > 0 ? appIds[0] : 0 },
                AppIdFile = AppIdFilePath
            };
            FindSdk(inputs.Report);
            if (!inputs.Report.HasSteamworksNet)
            {
                return inputs;
            }

            inputs.ScriptPaths = ScriptPaths(inputs.Report.Folder);
            inputs.Manager = FindSteamManager();
            inputs.ManagerScene = inputs.Manager.Length > 0 ? SceneUsing(inputs.Manager) : string.Empty;
            inputs.FirstScene = FirstBuildScene();
            return inputs;
        }

        /// <summary>Reads the files and works out each check. Touches no Unity API, so it may run on a worker thread.</summary>
        private static SteamworksReport Evaluate(Inputs inputs)
        {
            SteamworksReport report = inputs.Report;
            uint[] appIds = inputs.AppIds;
            if (!report.HasSteamworksNet)
            {
                report.Items.Add(report.Sdk.Length > 0
                    ? Item("sdk", "Steamworks SDK", SteamworksState.Info,
                        $"{report.Sdk} is in the project. These checks and fixes are for Steamworks.NET, so the rest is up to you.")
                    : Item("sdk", "Steamworks SDK", SteamworksState.Info,
                        "Steamworks.NET is not in the project. A game needs it only to use Steam: achievements, the overlay, multiplayer, " +
                        "or making sure players start it through Steam. Building and uploading work without it.",
                        FixInstall, "Get Steamworks.NET"));
                return report;
            }

            report.Items.Add(Item("sdk", "Steamworks SDK", SteamworksState.Ok,
                $"Steamworks.NET {Fallback(report.Version, "(version unknown)")}, {report.Source}."));

            List<ScriptText> scripts = ReadScripts(inputs.ScriptPaths);
            CheckAppIdFile(report, appIds, inputs.AppIdFile);
            CheckStart(report, scripts, inputs);
            CheckRestart(report, scripts, appIds);
            return report;
        }

        private static void FindSdk(SteamworksReport report)
        {
            // Steamworks.NET: its runtime assembly definition, wherever it was installed from.
            foreach (string guid in AssetDatabase.FindAssets(PackageName + " t:AssemblyDefinitionAsset"))
            {
                string asmdef = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.Equals(Path.GetFileNameWithoutExtension(asmdef), PackageName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                report.Sdk = SteamworksNetName;
                PackageInfo package = asmdef.StartsWith("Packages/", StringComparison.Ordinal) ? PackageInfo.FindForAssetPath(asmdef) : null;
                if (package != null)
                {
                    report.Version = package.version;
                    report.Folder = package.assetPath;
                    report.Source = package.source switch
                    {
                        PackageSource.Git => "installed by Package Manager from git",
                        PackageSource.Registry => "installed by Package Manager from a registry",
                        PackageSource.Embedded => "in the Packages folder",
                        _ => "installed by Package Manager"
                    };
                    return;
                }

                // Installed from the .unitypackage or copied by hand: Assets/com.rlabrecque.steamworks.net/Runtime/...
                string folder = Path.GetDirectoryName(asmdef)?.Replace('\\', '/') ?? string.Empty;
                for (int up = 0; up < 3 && folder.Length > 0; up++)
                {
                    string manifest = Path.Combine(folder, "package.json");
                    if (File.Exists(manifest))
                    {
                        Match version = Regex.Match(File.ReadAllText(manifest), @"""version""\s*:\s*""(?<v>[^""]+)""");
                        report.Version = version.Success ? version.Groups["v"].Value : string.Empty;
                        break;
                    }

                    folder = Path.GetDirectoryName(folder)?.Replace('\\', '/') ?? string.Empty;
                }

                report.Folder = folder.Length > 0 ? folder : Path.GetDirectoryName(asmdef)?.Replace('\\', '/') ?? string.Empty;
                report.Source = "in " + report.Folder;
                return;
            }

            // Facepunch.Steamworks, which these fixes do not cover.
            if (LoadedAssemblies.All().Any(assembly => assembly.GetName().Name.StartsWith("Facepunch.Steamworks", StringComparison.OrdinalIgnoreCase)))
            {
                report.Sdk = "Facepunch.Steamworks";
            }
        }

        private static void CheckAppIdFile(SteamworksReport report, uint[] appIds, string path)
        {
            const string title = "steam_appid.txt in the project root";
            if (appIds.Length == 0)
            {
                report.Items.Add(Item("appid-file", title, SteamworksState.Info, "Set the App ID under Steam apps first: this file has to hold it."));
                return;
            }

            string fixLabel = $"Write {report.AppId}";
            if (!File.Exists(path))
            {
                report.Items.Add(Item("appid-file", title, SteamworksState.Problem,
                    "Missing, so Steam cannot start in play mode: Steam reads the App ID from this file when the game was not started by Steam.",
                    FixAppIdFile, fixLabel));
                return;
            }

            string text = ReadFirstLine(path);
            if (uint.TryParse(text, out uint id) && appIds.Contains(id))
            {
                report.Items.Add(Item("appid-file", title, SteamworksState.Ok, $"Holds {id}, so play mode starts Steam as this app."));
                return;
            }

            string found = text.Length == 0 ? "is empty" : $"holds {Shorten(text)}";
            string spacewar = id == 480 ? " (480 is Valve's test app, Spacewar, which Steamworks.NET puts there)" : string.Empty;
            report.Items.Add(Item("appid-file", title, SteamworksState.Problem,
                $"It {found}{spacewar}, but the app is {report.AppId}: play mode would start Steam as the wrong app.",
                FixAppIdFile, fixLabel));
        }

        private static void CheckStart(SteamworksReport report, List<ScriptText> scripts, Inputs inputs)
        {
            const string title = "Starting Steam";
            string manager = inputs.Manager;
            if (manager.Length > 0)
            {
                string scene = inputs.ManagerScene;
                if (scene.Length > 0)
                {
                    report.Items.Add(Item("start", title, SteamworksState.Ok, $"SteamManager is in {scene}, so Steam starts with the game."));
                    return;
                }

                string first = inputs.FirstScene;
                bool used = scripts.Any(script => !SamePath(script.Path, manager) && ManagerUse.IsMatch(script.Text));
                string where = first.Length > 0 ? $"to {Path.GetFileNameWithoutExtension(first)}" : string.Empty;
                report.Items.Add(Item("start", title, used ? SteamworksState.Info : SteamworksState.Problem,
                    $"SteamManager ({manager}) is in no scene of the build. " +
                    (used
                        ? "It still starts the first time a script reads SteamManager.Initialized; to start Steam with the game, add it to the first scene."
                        : "Nothing reads SteamManager.Initialized either, so Steam never starts. Add it to the first scene.") +
                    (first.Length == 0 ? " The build has no scenes yet: add them in Build Settings first." : string.Empty),
                    first.Length > 0 ? FixAddToScene : string.Empty, $"Add {where}".Trim()));
                return;
            }

            List<string> starters = scripts.Where(script => StartCall.IsMatch(script.Text)).Select(script => script.Path).ToList();
            if (starters.Count > 0)
            {
                string more = starters.Count > 1 ? $" and {starters.Count - 1} more" : string.Empty;
                report.Items.Add(Item("start", title, SteamworksState.Ok, $"Started by the game's own code: {starters[0]}{more} calls SteamAPI.Init."));
                return;
            }

            report.Items.Add(Item("start", title, SteamworksState.Problem,
                "Nothing starts Steam: no script calls SteamAPI.Init. SteamManager, the script Steamworks.NET's guide recommends, " +
                $"starts Steam, keeps it running and shuts it down. Adding it downloads it from GitHub into {SteamManagerPath}.",
                FixGetSteamManager, "Add SteamManager"));
        }

        private static void CheckRestart(SteamworksReport report, List<ScriptText> scripts, uint[] appIds)
        {
            const string title = "Starting through Steam";
            var lines = new List<string>();
            SteamworksState state = SteamworksState.Ok;
            bool fixable = false;
            foreach (ScriptText script in scripts)
            {
                foreach (Match call in RestartCall.Matches(script.Text))
                {
                    string arg = call.Groups["arg"].Value.Trim();
                    string file = Path.GetFileName(script.Path);
                    if (InvalidAppId.IsMatch(arg))
                    {
                        lines.Add($"{file} passes AppId_t.Invalid, so a player who starts the game outside Steam is not sent through Steam.");
                        state = SteamworksState.Problem;
                        fixable |= report.AppId > 0;
                    }
                    else if (TryLiteral(arg, out uint id))
                    {
                        if (appIds.Contains(id))
                        {
                            lines.Add($"{file} passes {id}: a player who starts the game outside Steam is sent through Steam.");
                        }
                        else
                        {
                            lines.Add($"{file} passes {id}, but the app is {report.AppId}.");
                            state = SteamworksState.Problem;
                            fixable |= report.AppId > 0;
                        }
                    }
                    else
                    {
                        lines.Add($"{file} passes {Shorten(arg)}; make sure that is {Fallback(report.AppId > 0 ? report.AppId.ToString() : null, "the app's ID")}.");
                        if (state == SteamworksState.Ok)
                        {
                            state = SteamworksState.Info;
                        }
                    }
                }
            }

            if (lines.Count == 0)
            {
                report.Items.Add(Item("restart", title, SteamworksState.Info,
                    "Nothing calls SteamAPI.RestartAppIfNecessary, so players can start the game without Steam. SteamManager calls it."));
                return;
            }

            report.Items.Add(Item("restart", title, state, string.Join("\n", lines),
                fixable ? FixRestartAppId : string.Empty, fixable ? $"Set to {report.AppId}" : string.Empty));
        }

        private static bool WriteAppIdFile(SteamworksReport report, out string message)
        {
            if (report.AppId == 0)
            {
                message = "Set the App ID under Steam apps first.";
                return false;
            }

            try
            {
                // Plain digits, no byte order mark: Steam reads the number straight from the file.
                File.WriteAllText(AppIdFilePath, report.AppId.ToString(), new UTF8Encoding(false));
            }
            catch (Exception exception)
            {
                message = "steam_appid.txt could not be written: " + exception.Message;
                return false;
            }

            message = $"steam_appid.txt in the project root now holds {report.AppId}. Restart Unity before testing in play mode: Steam keeps the App ID it started with.";
            return true;
        }

        private static bool SetRestartAppId(SteamworksReport report, out string message)
        {
            if (report.AppId == 0)
            {
                message = "Set the App ID under Steam apps first.";
                return false;
            }

            var changed = new List<string>();
            try
            {
                foreach (ScriptText script in ProjectScripts(report.Folder))
                {
                    if (!RestartCall.IsMatch(script.Text))
                    {
                        continue;
                    }

                    byte[] bytes = File.ReadAllBytes(script.Path);
                    bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                    string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                    string updated = ReplaceRestartAppId(text, report.AppId);
                    if (updated != text)
                    {
                        File.WriteAllText(script.Path, updated, new UTF8Encoding(bom));
                        changed.Add(script.Path);
                    }
                }
            }
            catch (Exception exception)
            {
                message = "Could not change the script: " + exception.Message;
                return false;
            }

            if (changed.Count == 0)
            {
                message = "No RestartAppIfNecessary call needed changing.";
                return false;
            }

            changed.ForEach(path => AssetDatabase.ImportAsset(path));
            message = $"RestartAppIfNecessary now gets {report.AppId} in {string.Join(", ", changed)}.";
            return true;
        }

        /// <summary>
        /// Puts the App ID into each SteamAPI.RestartAppIfNecessary call that passes AppId_t.Invalid or another
        /// number; calls that pass a variable, and calls in comments, are left alone.
        /// </summary>
        private static string ReplaceRestartAppId(string text, uint appId) =>
            RestartCall.Replace(text, call =>
            {
                int lineStart = text.LastIndexOf('\n', Math.Max(0, call.Index - 1)) + 1;
                bool commented = text.IndexOf("//", lineStart, call.Index - lineStart, StringComparison.Ordinal) >= 0;
                Group arg = call.Groups["arg"];
                if (commented || !NeedsAppId(arg.Value.Trim(), appId))
                {
                    return call.Value;
                }

                return call.Value.Substring(0, arg.Index - call.Index) + $"(AppId_t){appId}" + call.Value.Substring(arg.Index - call.Index + arg.Length);
            });

        private static bool NeedsAppId(string arg, uint appId) =>
            InvalidAppId.IsMatch(arg) || (TryLiteral(arg, out uint id) && id != appId);

        private static bool TryLiteral(string arg, out uint id)
        {
            Match literal = LiteralAppId.Match(arg);
            id = 0;
            return literal.Success && uint.TryParse(literal.Groups["n"].Value, out id);
        }

        private static bool AddSteamManagerToScene(out string message)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                message = "Leave play mode first.";
                return false;
            }

            string script = FindSteamManager();
            Type type = script.Length > 0 ? AssetDatabase.LoadAssetAtPath<MonoScript>(script)?.GetClass() : null;
            if (type == null || !typeof(MonoBehaviour).IsAssignableFrom(type))
            {
                message = script.Length == 0
                    ? "There is no SteamManager script yet."
                    : "SteamManager is not compiled for the active platform. Steamworks.NET only works on Windows, macOS and Linux: switch to one of them in Build Settings.";
                return false;
            }

            string path = FirstBuildScene();
            if (path.Length == 0)
            {
                message = "The build has no scenes: add them in Build Settings first.";
                return false;
            }

            Scene scene = SceneManager.GetSceneByPath(path);
            bool opened = !scene.isLoaded;
            try
            {
                if (opened)
                {
                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                }

                // A second SteamManager would destroy itself in Awake; say where the first one is instead.
                Component existing = scene.GetRootGameObjects()
                    .Select(root => root.GetComponentInChildren(type, true))
                    .FirstOrDefault(component => component != null);
                if (existing != null)
                {
                    message = $"{Path.GetFileNameWithoutExtension(path)} already has a SteamManager, on \"{existing.gameObject.name}\".";
                    return true;
                }

                bool hadChanges = scene.isDirty;
                var host = new GameObject("SteamManager");
                SceneManager.MoveGameObjectToScene(host, scene);
                host.AddComponent(type);
                Undo.RegisterCreatedObjectUndo(host, "Add SteamManager");
                EditorSceneManager.MarkSceneDirty(scene);

                // A scene with changes of the user's own is left for them to save.
                if (!hadChanges)
                {
                    EditorSceneManager.SaveScene(scene);
                }

                message = hadChanges
                    ? $"SteamManager added to {Path.GetFileNameWithoutExtension(path)}; save the scene to keep it (it had other unsaved changes)."
                    : $"SteamManager added to {Path.GetFileNameWithoutExtension(path)} and the scene saved.";
            }
            catch (Exception exception)
            {
                message = "SteamManager could not be added: " + exception.Message;
                return false;
            }
            finally
            {
                if (opened && scene.IsValid() && !scene.isDirty)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }

            return true;
        }

        /// <summary>
        /// Opens Steamworks.NET's install guide and copies its Package Manager git URL, for the person to add it:
        /// Asset Store rules don't let a tool add packages to a project itself.
        /// </summary>
        private static bool StartInstall(SteamworksReport report, out string message)
        {
            if (report.Sdk.Length > 0)
            {
                message = $"{report.Sdk} is already in the project.";
                return false;
            }

            EditorGUIUtility.systemCopyBuffer = GitUrl;
            Application.OpenURL(InstallGuideUrl);
            message = "Steamworks.NET's install guide is open in your browser, and its git URL is copied. In Package Manager, " +
                      "press + > Install package from git URL, paste and press Install. The check updates once it is in the project.";
            return true;
        }

        private static bool StartSteamManagerDownload(SteamworksReport report, out string message)
        {
            if (!report.HasSteamworksNet)
            {
                message = "Install Steamworks.NET first.";
                return false;
            }

            if (FindSteamManager().Length > 0 || File.Exists(SteamManagerPath))
            {
                message = "The project already has a SteamManager.";
                return false;
            }

            if (IsBusy)
            {
                message = "Something is already being downloaded; wait for it to finish.";
                return false;
            }

            uint appId = report.AppId;
            StartProgress("Add SteamManager", "Downloading SteamManager.cs");
            Get(SteamManagerUrl, null, request =>
            {
                string text = request.downloadHandler.text ?? string.Empty;
                if (text.Length > 200_000 || text.IndexOf("class SteamManager", StringComparison.Ordinal) < 0 ||
                    text.IndexOf("MonoBehaviour", StringComparison.Ordinal) < 0)
                {
                    Finish(false, "The download was not SteamManager.cs; nothing was added.");
                    return;
                }

                try
                {
                    string updated = appId > 0 ? ReplaceRestartAppId(text, appId) : text;
                    Directory.CreateDirectory(Path.GetDirectoryName(SteamManagerPath) ?? "Assets");
                    File.WriteAllText(SteamManagerPath, updated, new UTF8Encoding(false));
                    AssetDatabase.ImportAsset(SteamManagerPath);
                    string withId = appId > 0 && updated != text ? $" with RestartAppIfNecessary set to {appId}" : string.Empty;
                    string scene = FirstBuildScene();
                    Finish(true, $"SteamManager added at {SteamManagerPath}{withId}. Once Unity has compiled it, press " +
                                 (scene.Length > 0 ? $"Add to {Path.GetFileNameWithoutExtension(scene)}." : "Add, after adding the build's scenes in Build Settings."));
                }
                catch (Exception exception)
                {
                    Finish(false, "SteamManager could not be written: " + exception.Message);
                }
            });

            message = "Downloading SteamManager from GitHub.";
            return true;
        }

        /// <summary>Downloads a URL, into a file when one is given; calls <paramref name="done"/> only when it worked.</summary>
        private static void Get(string url, string file, Action<UnityWebRequest> done)
        {
            web = file == null
                ? UnityWebRequest.Get(url)
                : new UnityWebRequest(url, UnityWebRequest.kHttpVerbGET, new DownloadHandlerFile(file) { removeFileOnAbort = true }, null);
            web.SetRequestHeader("User-Agent", "BuildUploader");
            if (url.StartsWith("https://api.github.com/", StringComparison.Ordinal))
            {
                web.SetRequestHeader("Accept", "application/vnd.github+json");
            }

            webDone = done;
            web.SendWebRequest();
            EditorApplication.update -= PollWeb;
            EditorApplication.update += PollWeb;
            AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            AssemblyReloadEvents.beforeAssemblyReload += Abort;
        }

        private static void PollWeb()
        {
            if (web == null)
            {
                EditorApplication.update -= PollWeb;
                return;
            }

            ReportProgress(web.downloadProgress);
            if (!web.isDone)
            {
                return;
            }

            EditorApplication.update -= PollWeb;
            UnityWebRequest finished = web;
            Action<UnityWebRequest> done = webDone;
            web = null;
            webDone = null;
            using (finished)
            {
                if (finished.result != UnityWebRequest.Result.Success)
                {
                    Finish(false, $"Download from {finished.url} failed: {Fallback(finished.error, "cancelled")}.");
                    return;
                }

                try
                {
                    done?.Invoke(finished);
                }
                catch (Exception exception)
                {
                    Finish(false, "Failed: " + exception.Message);
                }
            }
        }

        private static void Abort()
        {
            web?.Abort();
            PollWeb();
        }

        private static void StartProgress(string title, string description)
        {
            busyText = description;
            progressId = Progress.Start(title, description);
            Progress.RegisterCancelCallback(progressId, () =>
            {
                web?.Abort();
                return true;
            });
        }

        private static void ReportProgress(float value)
        {
            if (progressId < 0 || !Progress.Exists(progressId))
            {
                return;
            }

            if (value > 0f)
            {
                Progress.Report(progressId, value, busyText);
            }
            else
            {
                Progress.SetDescription(progressId, busyText);
            }
        }

        private static void Finish(bool done, string message)
        {
            if (progressId >= 0 && Progress.Exists(progressId))
            {
                Progress.Finish(progressId, done ? Progress.Status.Succeeded : Progress.Status.Failed);
            }

            progressId = -1;
            busyText = string.Empty;
            Recheck();
            if (done)
            {
                Debug.Log("[BuildUploader] " + message);
            }
            else
            {
                Debug.LogWarning("[BuildUploader] " + message);
            }

            Finished?.Invoke(done, message);
        }

        private static string AppIdFilePath => Path.Combine(SteamBuildConfig.ProjectFolder, "steam_appid.txt");

        private static uint[] AppIds(SteamBuildConfig config) =>
            config == null ? Array.Empty<uint>() : config.Apps.Where(app => app != null && app.AppId > 0).Select(app => app.AppId).Distinct().ToArray();

        /// <summary>A script named SteamManager.cs under Assets, or empty.</summary>
        private static string FindSteamManager()
        {
            foreach (string guid in AssetDatabase.FindAssets("SteamManager t:MonoScript", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.Equals(Path.GetFileName(path), "SteamManager.cs", StringComparison.OrdinalIgnoreCase))
                {
                    return path;
                }
            }

            return string.Empty;
        }

        /// <summary>The first enabled build scene that holds the script, directly or in a prefab; empty when none does.</summary>
        private static string SceneUsing(string script)
        {
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled && File.Exists(scene.path) &&
                    AssetDatabase.GetDependencies(scene.path, true).Any(dependency => SamePath(dependency, script)))
                {
                    return Path.GetFileNameWithoutExtension(scene.path);
                }
            }

            return string.Empty;
        }

        private sealed class ScriptText
        {
            public string Path;

            /// <summary>The script without its comments.</summary>
            public string Text;
        }

        /// <summary>The project's own scripts that mention Steam: Assets, without this tool and without the SDK.</summary>
        private static List<ScriptText> ProjectScripts(string sdkFolder) => ReadScripts(ScriptPaths(sdkFolder));

        /// <summary>The project's own C# scripts: Assets, without this tool and without the SDK. Main thread only.</summary>
        private static List<string> ScriptPaths(string sdkFolder)
        {
            string own = OwnFolder();
            var paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsUnder(path, own) && !IsUnder(path, sdkFolder))
                {
                    paths.Add(path);
                }
            }

            return paths;
        }

        /// <summary>The scripts that mention Steam, without their comments. Any thread.</summary>
        private static List<ScriptText> ReadScripts(List<string> paths)
        {
            var scripts = new List<ScriptText>();
            foreach (string path in paths)
            {
                try
                {
                    if (new FileInfo(path).Length > 2_000_000)
                    {
                        continue;
                    }

                    string text = File.ReadAllText(path);
                    if (text.IndexOf("Steam", StringComparison.Ordinal) >= 0)
                    {
                        scripts.Add(new ScriptText { Path = path, Text = Comments.Replace(text, match => match.Value.StartsWith("/*") ? " " : string.Empty) });
                    }
                }
                catch (Exception)
                {
                    // An unreadable script is not ours to judge.
                }
            }

            return scripts;
        }

        /// <summary>This tool's own folder (its scripts mention Steam everywhere).</summary>
        private static string OwnFolder()
        {
            return PackageFiles.Folder;
        }

        private static bool IsUnder(string path, string folder) =>
            !string.IsNullOrEmpty(folder) && path.Replace('\\', '/').StartsWith(folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

        private static bool SamePath(string a, string b) =>
            string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

        private static string ReadFirstLine(string path)
        {
            try
            {
                string text = File.ReadAllText(path).TrimStart('﻿');
                int end = text.IndexOfAny(new[] { '\r', '\n' });
                return (end >= 0 ? text.Substring(0, end) : text).Trim();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string Shorten(string text) => text.Length > 40 ? text.Substring(0, 40) + "…" : text;

        private static string Fallback(string text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

        private static SteamworksItem Item(string id, string title, SteamworksState state, string message, string fix = "", string fixLabel = "") =>
            new() { Id = id, Title = title, State = state, Message = message, Fix = fix ?? string.Empty, FixLabel = fixLabel ?? string.Empty };
    }
}
