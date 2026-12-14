using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The setup, for someone who has never built a game: a welcome, then three steps. Connect to Steam (SteamCMD,
    /// the login, and whether the game has Steamworks), where builds go, and the game on Steam (App ID, depots, more
    /// apps). The config is made from the answers. It opens by itself the first time the package is in a project
    /// with no config. Tools > Build Uploader for Steam Setup… and New… in the main window open it again.
    /// A project that already has a config, such as one cloned from a teammate's repository, only needs this
    /// computer connected: then the setup asks only the first step, for SteamCMD and the person's own login, and
    /// opens by itself once when that is missing.
    /// </summary>
    public sealed class SteamSetupWindow : EditorWindow
    {
        private const string WindowTitle = "Build Uploader for Steam Setup";
        private const string SteamworksUrl = SteamworksPages.AllApps;
        private const float NarrowWidth = 480f;

        private enum Page
        {
            Welcome,
            Connect,
            Folder,
            App,
            Done
        }

        private static readonly Page[] Steps = { Page.Connect, Page.Folder, Page.App };

        /// <summary>The steps for a project whose config is already there: only this computer's connection to Steam.</summary>
        private static readonly Page[] JoinSteps = { Page.Connect };

        /// <summary>The welcome's short list.</summary>
        private static readonly string[] TopFeatures =
        {
            "Builds your game for Steam in one click: Windows, macOS, Linux, a demo, all at once.",
            "Uploads it to Steam with Valve's own uploader, SteamCMD. No command line.",
            "You log in once. Your password only ever goes into Valve's own window.",
            "Shows what takes up space in each build, and what changed since the last one.",
            "Tells your game which build it is: the full game, a demo or a playtest."
        };

        /// <summary>Everything, for the "See everything it does" sheet.</summary>
        private static readonly (string Group, string[] Items)[] AllFeatures =
        {
            ("Building", new[]
            {
                "One click builds every profile that is on, one after another, each into its own folder.",
                "Windows, macOS and Linux, each with its own depot on Steam.",
                "Each profile can use one of Unity's Build Profiles, with its own scenes and settings.",
                "The version is written into Player Settings, and into each build's folder name.",
                "Before and after each build: copy, move or delete files, and more, without writing code.",
                "Can change values in your game's scripts or assets for one build and put them back afterwards.",
                "Warns before a build that will not work, such as a macOS build made on Windows."
            }),
            ("Build types", new[]
            {
                "Release, Demo, Playtest, Dev, or the build types your game already has.",
                "BuildInfo.cs, if you want it, tells your game's code which build it is, its App ID and version.",
                "Play mode can act as any build type, with the right Steam App ID."
            }),
            ("Uploading to Steam", new[]
            {
                "Downloads Valve's SteamCMD for you and runs it. No Steamworks SDK needed for uploading.",
                "You log in once in SteamCMD's own window; it remembers the login. Unity never sees the password.",
                "One upload sends every platform of an app together, as one Steam build.",
                "Shows what will be sent before it is sent, and leaves out files that should not ship.",
                "Can set an upload live on a beta branch by itself.",
                "Keeps the SteamPipe logs of every upload next to the build.",
                "Can share one SteamCMD and one login between all your Unity projects."
            }),
            ("Build reports", new[]
            {
                "How big each build is, and what takes the space: textures, models, audio, code, engine.",
                "Compares two builds: what grew, shrank, came or went.",
                "Keeps a deleted build's report, so it can still be compared."
            }),
            ("Steamworks in your game", new[]
            {
                "Checks whether your game has Steamworks.NET, a steam_appid.txt, and something that starts Steam.",
                "Points you to Steamworks.NET, can add SteamManager for you, and fixes what it finds."
            }),
            ("Teams and automation", new[]
            {
                "The config is an asset you can commit; accounts and paths stay on each person's computer.",
                "A toolbar button, and an API that scripts and AI agents can call."
            })
        };

        [Serializable]
        private sealed class DepotEntry
        {
            public DepotPlatform Platform;
            public string Id = string.Empty;
        }

        [Serializable]
        private sealed class AppEntry
        {
            public string Name = "Demo";
            public string AppId = string.Empty;
            public string DepotId = string.Empty;
            public bool DepotTyped;
        }

        [SerializeField] private Page page;
        [SerializeField] private bool started;
        [SerializeField] private string appName = string.Empty;
        [SerializeField] private string appId = string.Empty;
        [SerializeField] private string depotId = string.Empty;
        [SerializeField] private bool depotTyped;
        [SerializeField] private List<DepotEntry> moreDepots = new();
        [SerializeField] private List<AppEntry> moreApps = new();
        [SerializeField] private string outputFolder = string.Empty;
        [SerializeField] private string account = string.Empty;
        [SerializeField] private string configPath = string.Empty;
        [SerializeField] private string createdPath = string.Empty;
        [SerializeField] private bool typedOnPage;
        [SerializeField] private bool joining;
        [SerializeField] private string joinConfigPath = string.Empty;

        private VisualElement overlay;
        private ScrollView scroll;
        private VisualElement body;
        private Label count;
        private VisualElement progressFill;
        private Button backButton;
        private Button otherButton;
        private Button nextButton;
        private Label error;
        private Func<string> problem;
        private Action next;
        private Action other;
        private IVisualElementScheduledItem ticker;

        /// <summary>
        /// Opens the setup: only the connection to Steam when the project already has a config, the whole setup
        /// when it has none.
        /// </summary>
        [MenuItem("Tools/Build Uploader for Steam Setup…", priority = 2001)]
        public static void Open() => OpenAs(SteamSetup.HasAnyConfig);

        /// <summary>Opens the whole setup, to make another config even when the project has one.</summary>
        public static void OpenNew() => OpenAs(false);

        /// <summary>
        /// Whether this computer still needs SteamCMD or a Steam login before it can upload. A login that cannot be
        /// checked counts as there.
        /// </summary>
        internal static bool NeedsConnecting
        {
            get
            {
                if (!SteamCmd.IsSupportedHost)
                {
                    return false;
                }

                SteamCmd.Location steamCmd = SteamCmd.Find();
                string user = SteamBuildUserSettings.instance.SteamUsername;
                return !steamCmd.Success || !SteamCmd.IsValidUsername(user) || SteamCmd.SavedLogin(steamCmd, user.Trim()) == SteamCmd.LoginState.NotSaved;
            }
        }

        private static void OpenAs(bool join)
        {
            bool opening = !HasOpenInstances<SteamSetupWindow>();
            var window = GetWindow<SteamSetupWindow>(true, WindowTitle, true);
            window.titleContent = new GUIContent(WindowTitle, Icons.Small); // GetWindow's title drops the icon.
            window.minSize = new Vector2(400f, 480f);
            if (!window.started || window.page == Page.Done || window.joining != join)
            {
                window.Restart(join);
            }

            if (opening)
            {
                Rect main = EditorGUIUtility.GetMainWindowPosition();
                var size = new Vector2(600f, 660f);
                window.position = new Rect(main.x + (main.width - size.x) / 2f, main.y + (main.height - size.y) / 2f, size.x, size.y);
            }

            window.Show();
            window.Focus();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle, Icons.Small);
            SteamCmd.SetupFinished += OnSetupFinished;
            SteamworksSetup.Finished += OnSetupFinished;
        }

        private void OnDisable()
        {
            SteamCmd.SetupFinished -= OnSetupFinished;
            SteamworksSetup.Finished -= OnSetupFinished;
        }

        /// <summary>Coming back from Unity Hub, the Build Profiles window or SteamCMD's window: show what changed.</summary>
        private void OnFocus()
        {
            if (body != null && page is Page.Connect or Page.Folder)
            {
                Show(page, true);
            }
        }

        private void Restart(bool join)
        {
            started = true;
            joining = join;
            SteamBuildConfig existing = join ? BuildForSteamWindow.FindConfig() : null;
            joinConfigPath = existing != null ? AssetDatabase.GetAssetPath(existing) : string.Empty;
            appName = SteamSetup.SuggestedAppName;
            appId = string.Empty;
            depotId = string.Empty;
            depotTyped = false;
            moreDepots = new List<DepotEntry>();
            moreApps = new List<AppEntry>();
            outputFolder = SteamBuildConfig.ResolveProjectPath("Builds");
            account = SteamBuildUserSettings.instance.SteamUsername;
            configPath = AssetDatabase.GenerateUniqueAssetPath(SteamSetup.DefaultConfigPath);
            createdPath = string.Empty;
            if (body != null)
            {
                Show(Page.Welcome);
            }
            else
            {
                page = Page.Welcome;
            }
        }

        private void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            WindowStyle.Apply(root);
            root.AddToClassList("sbu-setup");

            VisualElement top = WindowStyle.WithClass(new VisualElement(), "sbu-setup__top");
            VisualElement topRow = WindowStyle.WithClass(new VisualElement(), "sbu-setup__top-row");
            VisualElement brand = WindowStyle.WithClass(new VisualElement(), "sbu-setup__brand-row");
            brand.Add(WindowStyle.Icon("sbu-setup__brand-logo"));
            brand.Add(WindowStyle.WithClass(new Label(Api.ProductName), "sbu-setup__brand"));
            topRow.Add(brand);
            count = WindowStyle.WithClass(new Label(), "sbu-setup__count");
            topRow.Add(count);
            top.Add(topRow);
            top.Add(WindowStyle.Meter(out progressFill));
            root.Add(top);

            scroll = WindowStyle.WithClass(new ScrollView(ScrollViewMode.Vertical), "sbu-setup__scroll");
            body = WindowStyle.WithClass(new VisualElement(), "sbu-setup__page");
            scroll.Add(body);
            root.Add(scroll);

            VisualElement footer = WindowStyle.WithClass(new VisualElement(), "sbu-setup__footer");
            backButton = WindowStyle.Button("Back", Back, ghost: true);
            otherButton = WindowStyle.Button(string.Empty, () => other?.Invoke(), ghost: true);
            nextButton = WindowStyle.Button("Continue", Next, primary: true);
            footer.Add(backButton);
            footer.Add(WindowStyle.WithClass(new VisualElement(), "sbu-setup__footer-spacer"));
            footer.Add(otherButton);
            footer.Add(nextButton);
            root.Add(footer);

            overlay = BuildFeatureSheet();
            root.Add(overlay);

            root.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            root.RegisterCallback<GeometryChangedEvent>(change => root.EnableInClassList("sbu-narrow", change.newRect.width < NarrowWidth));

            if (!started)
            {
                Restart(SteamSetup.HasAnyConfig);
            }

            Show(page);
        }

        private void Show(Page shown, bool keepScroll = false)
        {
            float offset = scroll.scrollOffset.y;
            if (page != shown)
            {
                typedOnPage = false;
            }

            page = shown;
            ticker?.Pause();
            ticker = null;
            body.Clear();
            error = null;
            problem = null;
            next = null;
            other = null;

            switch (shown)
            {
                case Page.Welcome: Welcome(); break;
                case Page.Connect: Connect(); break;
                case Page.Folder: Folder(); break;
                case Page.App: App(); break;
                case Page.Done: Done(); break;
            }

            Page[] steps = joining ? JoinSteps : Steps;
            int step = Array.IndexOf(steps, shown);
            count.text = shown == Page.Welcome ? "Welcome" : step < 0 ? "Done" : steps.Length == 1 ? "One step" : $"Step {step + 1} of {steps.Length}";
            float fraction = shown == Page.Welcome ? 0.04f : step >= 0 ? (step + 1f) / (steps.Length + 1f) : 1f;
            WindowStyle.SetMeter(progressFill, fraction, shown == Page.Done ? Tone.Success : Tone.Info);

            backButton.style.visibility = shown is Page.Welcome or Page.Done ? Visibility.Hidden : Visibility.Visible;
            otherButton.style.display = other != null ? DisplayStyle.Flex : DisplayStyle.None;
            Revalidate(typedOnPage);
            if (keepScroll)
            {
                scroll.schedule.Execute(() => scroll.scrollOffset = new Vector2(0f, offset));
            }
            else
            {
                scroll.scrollOffset = Vector2.zero;
            }
        }

        // ---------- pages ----------

        private void Welcome()
        {
            if (joining)
            {
                JoinWelcome();
                return;
            }

            body.Add(WindowStyle.Logo("sbu-setup__hero-logo"));
            body.Add(Text("Welcome to " + Api.ProductName, "sbu-setup__hero"));
            body.Add(Text("Build your game for Steam and upload it, without leaving Unity. You do not need to know how Unity builds a game: this does it for you.",
                "sbu-setup__lead"));
            VisualElement list = WindowStyle.WithClass(new VisualElement(), "sbu-setup__features");
            foreach (string feature in TopFeatures)
            {
                list.Add(Feature(feature));
            }

            body.Add(list);
            body.Add(Buttons(WindowStyle.Button("See everything it does", () => ShowFeatures(true), ghost: true)));
            body.Add(Text("Setting it up takes three short steps, about five minutes. Everything can be changed later.", "sbu-setup__note"));
            body.Add(Text(Api.Disclaimer, "sbu-setup__legal"));
            next = () => Show(Page.Connect);
            nextButton.text = "Get started";
            other = Close;
            otherButton.text = "Not now";
        }

        /// <summary>The config that came with the project, which the setup connects this computer for.</summary>
        private SteamBuildConfig JoinConfig =>
            (string.IsNullOrEmpty(joinConfigPath) ? null : AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(joinConfigPath)) ?? BuildForSteamWindow.FindConfig();

        /// <summary>The welcome for a project that is already set up: its settings are here, this computer is not connected yet.</summary>
        private void JoinWelcome()
        {
            SteamBuildConfig config = JoinConfig;
            body.Add(WindowStyle.Logo("sbu-setup__hero-logo"));
            body.Add(Text("Welcome to " + Api.ProductName, "sbu-setup__hero"));
            body.Add(Text("This project is already set up for Steam. Its settings came with the project: the apps, depots, build profiles and build actions.",
                "sbu-setup__lead"));
            if (config != null)
            {
                VisualElement list = WindowStyle.WithClass(new VisualElement(), "sbu-setup__features");
                foreach (SteamApp app in config.Apps.Where(app => app != null))
                {
                    list.Add(Feature(app.AppId > 0 ? $"{app.Name}: App ID {app.AppId}" : $"{app.Name}: no App ID yet"));
                }

                body.Add(list);
                body.Add(Text($"Settings from {AssetDatabase.GetAssetPath(config)}.", "sbu-setup__note"));
            }

            body.Add(Text("What is left is this computer: Valve's uploader, SteamCMD, and your own Steam login. Logins never come with the project, " +
                          "so everyone on the team logs in with their own account. One short step, about five minutes.", "sbu-setup__hint"));
            body.Add(Buttons(WindowStyle.Button("Set up a new config instead", () => Restart(false), ghost: true)));
            body.Add(Text(Api.Disclaimer, "sbu-setup__legal"));
            next = () => Show(Page.Connect);
            nextButton.text = "Get started";
            other = Close;
            otherButton.text = "Not now";
        }

        /// <summary>The end for a project that was already set up: open the window on its config.</summary>
        private void JoinDone()
        {
            SteamBuildConfig config = JoinConfig;
            bool connected = !NeedsConnecting;
            body.Add(Text(connected ? "You're all set" : "Almost there", "sbu-setup__hero"));
            body.Add(Text(connected
                    ? $"This computer can build and upload now, with the project's settings{(config != null ? " in " + AssetDatabase.GetAssetPath(config) : string.Empty)}. Open {Api.ProductName} and press Build."
                    : "You can build now. Uploading needs one more thing first:",
                "sbu-setup__lead"));
            if (!connected)
            {
                body.Add(Check(false, "Before the first upload: get SteamCMD and log in, on the Settings tab under Steam setup."));
            }

            next = () =>
            {
                BuildForSteamWindow.OpenWith(config);
                Close();
            };
            nextButton.text = "Open " + Api.ProductName;
            other = Close;
            otherButton.text = "Close";
        }

        /// <summary>Step 1: what the tool depends on, from Valve. SteamCMD and the login uploads need; Steamworks only the game does.</summary>
        private void Connect()
        {
            body.Add(Text("Connect to Steam", "sbu-setup__question"));
            body.Add(Text("This tool depends on two things from Valve, the company behind Steam. Both are free. Here is where each one stands.", "sbu-setup__hint"));
            error = Text(string.Empty, "sbu-setup__error");

            SteamCmd.Location steamCmd = SteamCmd.Find();
            SteamCmd.LoginState login = steamCmd.Success && SteamCmd.IsValidUsername(account) ? SteamCmd.SavedLogin(steamCmd, account.Trim()) : SteamCmd.LoginState.Unknown;
            SteamworksReport steamworks = SteamworksSetup.Peek(null);

            // 1. SteamCMD, with the login as part of it.
            VisualElement cmd = Need("1", "SteamCMD", "Needed to upload",
                "Valve's own uploader: the program Steam provides for sending a game's files to Steam. " +
                "This tool downloads it, keeps it out of your game and out of git, and runs it for you.",
                out Label cmdBadge);
            if (!SteamCmd.IsSupportedHost)
            {
                WindowStyle.SetBadge(cmdBadge, "not on this computer", Tone.Muted);
                cmd.Add(Text(SteamCmd.UnsupportedHostMessage, "sbu-setup__need-text"));
            }
            else if (SteamCmd.IsBusy)
            {
                WindowStyle.SetBadge(cmdBadge, "downloading", Tone.Info);
                cmd.Add(Progress(() => SteamCmd.BusyProgress, () => SteamCmd.BusyText));
            }
            else if (!steamCmd.Success)
            {
                WindowStyle.SetBadge(cmdBadge, "to do", Tone.Warning);
                cmd.Add(Buttons(
                    WindowStyle.Button("Download SteamCMD", DownloadSteamCmd, primary: true),
                    WindowStyle.Button("Use one I already have…", PickSteamCmd, ghost: true)));
                cmd.Add(Text($"About 3 MB from Valve, into {SteamCmd.ToolFolder}. It updates itself whenever it runs.", "sbu-setup__note"));
            }
            else
            {
                bool loggedIn = login == SteamCmd.LoginState.Saved;
                WindowStyle.SetBadge(cmdBadge, loggedIn ? "ready" : "log in next", loggedIn ? Tone.Success : Tone.Info);
                string about = SteamCmd.Describe(steamCmd); // starts with "Installed" until SteamCMD has run once
                cmd.Add(Check(true, (about.StartsWith("Installed", StringComparison.Ordinal) ? string.Empty : "Installed. ") + about + (steamCmd.Shared ? " Shared with your other projects on this computer." : string.Empty)));
                cmd.Add(LoginPart(steamCmd, login));
            }

            body.Add(cmd);

            // 2. Steamworks: the game's own dependency, not this tool's.
            VisualElement works = Need("2", "Steamworks in your game", "Needed by your game, not by this tool",
                "Valve's library that your game's own code uses for achievements, the Steam overlay, friends and so on. " +
                "Building and uploading work without it. This only checks whether your game has it, and can help you add it.",
                out Label worksBadge);
            if (SteamworksSetup.IsBusy)
            {
                WindowStyle.SetBadge(worksBadge, "adding", Tone.Info);
                works.Add(Progress(() => SteamworksSetup.BusyProgress, () => SteamworksSetup.BusyText));
            }
            else if (steamworks == null)
            {
                WindowStyle.SetBadge(worksBadge, "checking", Tone.Muted);
                works.Add(Text("Reading your game's scripts…", "sbu-setup__need-text"));
            }
            else if (steamworks.Sdk.Length > 0)
            {
                WindowStyle.SetBadge(worksBadge, "found", Tone.Success);
                string version = steamworks.Version.Length > 0 ? " " + steamworks.Version : string.Empty;
                works.Add(Check(true, $"Your game has {steamworks.Sdk}{version}."));
                if (steamworks.HasSteamworksNet)
                {
                    works.Add(Text("Once your App ID is in, the Settings tab checks the rest: steam_appid.txt, and what starts Steam when the game starts.",
                        "sbu-setup__note"));
                }
            }
            else
            {
                WindowStyle.SetBadge(worksBadge, "not found", Tone.Warning);
                works.Add(Check(false, "Your game does not have Steamworks yet. It can still be built, uploaded and started from Steam, but it cannot use achievements, the overlay or other Steam features."));
                works.Add(Buttons(WindowStyle.Button("Get Steamworks.NET…", AddSteamworks)));
                works.Add(Text("Steamworks.NET is the free, open-source way most Unity games use Steamworks. Skip this if your game does not need Steam's features, or uses another library.",
                    "sbu-setup__note"));
            }

            body.Add(works);
            body.Add(error);

            // Picks up a finished download, a login made in SteamCMD's window, and the Steamworks check.
            string seen = ConnectState();
            ticker = body.schedule.Execute(() =>
            {
                if (ConnectState() != seen)
                {
                    Show(Page.Connect, true);
                }
            }).Every(1000);

            bool ready = steamCmd.Success && login == SteamCmd.LoginState.Saved;
            problem = () => account.Trim().Length == 0 || SteamCmd.IsValidUsername(account) ? null : "An account name is letters, digits, _ . @ or - only.";
            next = () =>
            {
                SaveAccount();
                Show(joining ? Page.Done : Page.Folder);
            };
            nextButton.text = ready || !SteamCmd.IsSupportedHost ? joining ? "Finish" : "Continue" : "Skip for now";
        }

        private VisualElement LoginPart(SteamCmd.Location steamCmd, SteamCmd.LoginState login)
        {
            VisualElement part = WindowStyle.WithClass(new VisualElement(), "sbu-setup__sub");
            part.Add(Text("Log in to Steam", "sbu-setup__sub-title"));
            part.Add(Text("SteamCMD uploads as a Steam account, so you log in to it once. That happens in SteamCMD's own window: it is Valve's software, " +
                          "so your password and Steam Guard code go straight to Steam. This tool and Unity never see them.",
                "sbu-setup__need-text"));

            TextField field = WindowStyle.WithClass(new TextField("Steam account name") { value = account, isDelayed = false }, "sbu-setup__field");
            field.tooltip = "The account name you log in to Steam with (not your profile name, and not your email).";
            field.RegisterValueChangedCallback(change =>
            {
                account = change.newValue ?? string.Empty;
                typedOnPage = true;
                Revalidate(true);
            });
            part.Add(field);

            if (login == SteamCmd.LoginState.Saved)
            {
                part.Add(Check(true, $"Logged in as {account.Trim()}. Uploads will not ask again."));
            }

            Button loginButton = WindowStyle.Button(login == SteamCmd.LoginState.Saved ? "Log in again…" : "Log in…", () =>
            {
                if (!SteamCmd.IsValidUsername(account))
                {
                    error.text = "Type your Steam account name first.";
                    return;
                }

                SaveAccount();
                bool opened = SteamCmd.OpenLogin(steamCmd, account.Trim(), out string message);
                error.text = opened ? string.Empty : message;
                if (opened)
                {
                    Show(Page.Connect, true);
                }
            }, primary: login != SteamCmd.LoginState.Saved, ghost: login == SteamCmd.LoginState.Saved);
            part.Add(Buttons(loginButton));
            part.Add(Text(login == SteamCmd.LoginState.Saved
                    ? "The account needs permission to upload builds for your game: Edit App Metadata and Publish App Changes, set in Steamworks."
                    : "A window opens, updates SteamCMD first (about 150 MB, once), then asks for the password and Steam Guard code. " +
                      "The account needs permission to upload builds for your game: Edit App Metadata and Publish App Changes, set in Steamworks.",
                "sbu-setup__note"));
            return part;
        }

        /// <summary>Step 2: where builds go, and whether Unity can build at all.</summary>
        private void Folder()
        {
            TextField field = Question("Where should builds go?",
                "Each build gets a folder of its own in here. While an upload runs, a SteamUploaderTemp folder is made here too, and deleted when it is done.",
                outputFolder, value => outputFolder = value);
            body.Add(Buttons(WindowStyle.Button("Browse…", () =>
            {
                string start = SteamBuildConfig.ResolveProjectPath(outputFolder);
                string picked = EditorUtility.OpenFolderPanel("Where builds go", System.IO.Directory.Exists(start) ? start : SteamBuildConfig.ProjectFolder, string.Empty);
                if (!string.IsNullOrEmpty(picked))
                {
                    field.value = picked.Replace('/', System.IO.Path.DirectorySeparatorChar);
                }
            }, ghost: true)));
            string example = SteamBuildConfig.SanitizeFileName($"{PlayerSettings.productName}_v{PlayerSettings.bundleVersion} MAIN", "Build");
            body.Add(Text($"A build's folder is named like: {example}", "sbu-setup__note"));

            // What Unity needs before it can build, as small checks.
            body.Add(Text("Can Unity build your game?", "sbu-setup__subhead--spaced"));
            string module = SteamPlatforms.ModuleProblem(BuildTarget.StandaloneWindows64);
            body.Add(Check(module.Length == 0, module.Length == 0 ? "This Unity can build for Windows." : module));
            string scenes = SteamBuildConfig.SceneListProblem();
            if (scenes.Length == 0)
            {
                EditorBuildSettingsScene[] list = EditorBuildSettings.scenes.Where(scene => scene.enabled && !string.IsNullOrEmpty(scene.path)).ToArray();
                string first = System.IO.Path.GetFileNameWithoutExtension(list[0].path);
                body.Add(Check(true, list.Length == 1 ? $"The game has 1 scene in its Scene List: {first}." : $"The game has {list.Length} scenes in its Scene List, starting with {first}."));
            }
            else
            {
                body.Add(Check(false, scenes));
                body.Add(Buttons(WindowStyle.Button("Open Build Profiles", OpenBuildProfiles, ghost: true)));
            }

            problem = () => SteamSetup.OutputFolderProblem(outputFolder);
            next = () => Show(Page.App);
            nextButton.text = "Continue";
        }

        /// <summary>Step 3: the game on Steam: its App ID and depots, and more apps such as a demo.</summary>
        private void App()
        {
            body.Add(Text("Your game on Steam", "sbu-setup__question"));
            body.Add(Text("These numbers are on the Steamworks site: the App ID is next to your game's name, and the depot IDs are under SteamPipe, Depots. " +
                          "A depot holds the files of one platform.", "sbu-setup__hint"));
            body.Add(Buttons(WindowStyle.Button("Open Steamworks", () => Application.OpenURL(SteamworksUrl), ghost: true)));

            VisualElement main = WindowStyle.WithClass(new VisualElement(), "sbu-setup__block");
            main.Add(FieldRow("Name", appName, value => appName = value, "What the config calls this app. Your game's name is filled in."));
            TextField depotField = null;
            main.Add(FieldRow("App ID", appId, value =>
            {
                appId = value;
                if (!depotTyped)
                {
                    depotId = ParseId(appId) == 0 ? string.Empty : (ParseId(appId) + 1).ToString(CultureInfo.InvariantCulture);
                    depotField?.SetValueWithoutNotify(depotId);
                }
            }, "The number Steamworks gave your game, such as 480."));
            VisualElement depotRow = FieldRow("Windows depot", depotId, value =>
            {
                depotId = value;
                depotTyped = true;
            }, "Usually the App ID + 1, so that is filled in.");
            depotField = depotRow.Q<TextField>();
            main.Add(depotRow);

            for (int i = 0; i < moreDepots.Count; i++)
            {
                DepotEntry entry = moreDepots[i];
                VisualElement row = FieldRow(SteamPlatforms.Name(entry.Platform) + " depot", entry.Id, value => entry.Id = value,
                    $"The {SteamPlatforms.Name(entry.Platform)} depot's ID, from SteamPipe, Depots.");
                row.Add(Remove(() => moreDepots.Remove(entry)));
                main.Add(row);
                string module = SteamPlatforms.TargetFor(entry.Platform) is { } target ? SteamPlatforms.ModuleProblem(target) : string.Empty;
                if (module.Length > 0)
                {
                    main.Add(Text(module + " Its profile starts off until then.", "sbu-setup__row-note"));
                }
                else if (entry.Platform == DepotPlatform.macOS && !SteamCmd.IsMac)
                {
                    main.Add(Text("A macOS build has to be made on a Mac to work. Its profile starts off here; build it on a Mac.", "sbu-setup__row-note"));
                }
            }

            var adds = new List<Button>();
            foreach (DepotPlatform platform in new[] { DepotPlatform.macOS, DepotPlatform.Linux })
            {
                if (moreDepots.All(entry => entry.Platform != platform))
                {
                    adds.Add(WindowStyle.Button($"+ {SteamPlatforms.Name(platform)} depot", () =>
                    {
                        moreDepots.Add(new DepotEntry { Platform = platform, Id = NextFreeId() });
                        Show(Page.App, true);
                    }, ghost: true));
                }
            }

            if (adds.Count > 0)
            {
                main.Add(Buttons(adds.ToArray()));
            }

            body.Add(main);

            foreach (AppEntry entry in moreApps)
            {
                VisualElement block = WindowStyle.WithClass(new VisualElement(), "sbu-setup__block");
                VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-setup__block-head");
                head.Add(Text("Another app", "sbu-setup__sub-title"));
                head.Add(Remove(() => moreApps.Remove(entry)));
                block.Add(head);
                block.Add(FieldRow("Name", entry.Name, value => entry.Name = value, "Such as Demo or Playtest."));
                TextField moreDepot = null;
                block.Add(FieldRow("App ID", entry.AppId, value =>
                {
                    entry.AppId = value;
                    if (!entry.DepotTyped)
                    {
                        entry.DepotId = ParseId(value) == 0 ? string.Empty : (ParseId(value) + 1).ToString(CultureInfo.InvariantCulture);
                        moreDepot?.SetValueWithoutNotify(entry.DepotId);
                    }
                }, "Its own App ID, from Steamworks."));
                VisualElement row = FieldRow("Windows depot", entry.DepotId, value =>
                {
                    entry.DepotId = value;
                    entry.DepotTyped = true;
                }, "Usually its App ID + 1.");
                moreDepot = row.Q<TextField>();
                block.Add(row);
                body.Add(block);
            }

            body.Add(Buttons(WindowStyle.Button("+ Another app (a demo, a playtest)", () =>
            {
                moreApps.Add(new AppEntry { Name = moreApps.Count == 0 ? "Demo" : moreApps.Count == 1 ? "Playtest" : "App " + (moreApps.Count + 2) });
                Show(Page.App, true);
            }, ghost: true)));
            body.Add(Text("A demo or a playtest has an App ID of its own on Steam, so it is another app here.", "sbu-setup__note"));

            VisualElement config = WindowStyle.WithClass(new VisualElement(), "sbu-setup__row");
            config.Add(Text("Config file", "sbu-setup__row-label"));
            config.Add(Text(configPath, "sbu-setup__row-value"));
            Button change = WindowStyle.Button("Change", PickConfigPath, ghost: true);
            change.AddToClassList("sbu-button--small");
            config.Add(change);
            body.Add(config);
            body.Add(Text("The config holds no passwords or account names, so it can be committed and shared.", "sbu-setup__note"));

            error = Text(string.Empty, "sbu-setup__error");
            body.Add(error);
            problem = AppProblem;
            next = () => CreateConfig(false);
            nextButton.text = "Finish setup";
            other = () => CreateConfig(true);
            otherButton.text = "I don't have an App ID yet";
        }

        private void Done()
        {
            if (joining)
            {
                JoinDone();
                return;
            }

            body.Add(Text("You're all set", "sbu-setup__hero"));
            body.Add(Text($"Your settings are saved in {createdPath}. Open {Api.ProductName} and press Build.", "sbu-setup__lead"));

            var config = AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(createdPath);
            SteamApp first = config != null ? config.Apps.FirstOrDefault() : null;
            uint id = first?.AppId ?? 0;

            SteamCmd.Location steamCmd = SteamCmd.Find();
            string user = SteamBuildUserSettings.instance.SteamUsername;
            if (SteamCmd.IsSupportedHost && (!steamCmd.Success || !SteamCmd.IsValidUsername(user) || SteamCmd.SavedLogin(steamCmd, user) != SteamCmd.LoginState.Saved))
            {
                body.Add(Check(false, "Before the first upload: get SteamCMD and log in, on the Settings tab under Steam setup."));
            }

            SteamworksReport steamworks = config != null && SteamworksSetup.Peek(null)?.HasSteamworksNet == true ? SteamworksSetup.Check(config, true) : null;
            if (steamworks is { Problems: > 0 })
            {
                body.Add(Check(false, $"Steamworks in your game: {steamworks.Problems} {(steamworks.Problems == 1 ? "thing" : "things")} to set up, on the Settings tab."));
            }

            body.Add(Text("Once, on the Steamworks site", "sbu-setup__subhead--spaced"));
            Label siteHint = Text("This tool cannot set these for you. Steam needs them before players can run what you upload.", "sbu-setup__hint");
            siteHint.AddToClassList("sbu-setup__hint--gap");
            body.Add(siteHint);
            body.Add(SiteItem("1", "Add a launch option: which file starts your game (Installation, General Installation).",
                id == 0 ? SteamworksUrl : SteamworksPages.LaunchOptions(id)));
            body.Add(SiteItem("2", "Make sure your depots are in your game's store package, so players get them.",
                id == 0 ? SteamworksUrl : SteamworksPages.App(id)));
            body.Add(SiteItem("3", "Publish those changes, on the Publish tab.", id == 0 ? SteamworksUrl : SteamworksPages.App(id)));
            body.Add(SiteItem("4", "After your first upload: set the build live on the default branch.",
                id == 0 ? SteamworksUrl : SteamworksPages.Builds(id)));

            next = () =>
            {
                BuildForSteamWindow.OpenWith(config);
                Close();
            };
            nextButton.text = "Open " + Api.ProductName;
            other = Close;
            otherButton.text = "Close";
        }

        // ---------- the feature sheet ----------

        private VisualElement BuildFeatureSheet()
        {
            VisualElement shade = WindowStyle.WithClass(new VisualElement(), "sbu-setup__overlay");
            VisualElement sheet = WindowStyle.WithClass(new VisualElement(), "sbu-setup__sheet");
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-setup__sheet-head");
            head.Add(Text("Everything it does", "sbu-setup__sheet-title"));
            head.Add(WindowStyle.Button("Close", () => ShowFeatures(false), ghost: true));
            sheet.Add(head);
            var list = WindowStyle.WithClass(new ScrollView(ScrollViewMode.Vertical), "sbu-setup__sheet-scroll");
            foreach ((string group, string[] items) in AllFeatures)
            {
                list.Add(Text(group, "sbu-setup__sheet-group"));
                foreach (string item in items)
                {
                    list.Add(Feature(item));
                }
            }

            list.Add(Text(Api.Disclaimer, "sbu-setup__legal"));
            sheet.Add(list);
            shade.Add(sheet);
            shade.RegisterCallback<PointerDownEvent>(down =>
            {
                if (down.target == shade)
                {
                    ShowFeatures(false);
                }
            });
            shade.style.display = DisplayStyle.None;
            return shade;
        }

        private void ShowFeatures(bool show) => overlay.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;

        // ---------- actions ----------

        private void Next()
        {
            if (nextButton.enabledSelf)
            {
                next?.Invoke();
            }
        }

        private void Back()
        {
            Show(page switch
            {
                Page.Connect => Page.Welcome,
                Page.Folder => Page.Connect,
                Page.App => Page.Folder,
                _ => Page.Welcome
            });
        }

        private void SaveAccount()
        {
            if (SteamCmd.IsValidUsername(account))
            {
                SteamBuildUserSettings.instance.SteamUsername = account.Trim();
            }
        }

        /// <summary>What the Connect page shows, to redraw it when that changes. The saved account, not the one being typed, so typing never redraws.</summary>
        private static string ConnectState()
        {
            SteamCmd.Location steamCmd = SteamCmd.Find();
            string user = SteamBuildUserSettings.instance.SteamUsername;
            string login = steamCmd.Success && SteamCmd.IsValidUsername(user) ? user + SteamCmd.SavedLogin(steamCmd, user) : string.Empty;
            SteamworksReport steamworks = SteamworksSetup.Peek(null);
            return $"{steamCmd.Success}|{SteamCmd.IsBusy}|{login}|{steamworks?.Sdk ?? "?"}|{SteamworksSetup.IsBusy}";
        }

        private string AppProblem()
        {
            if (string.IsNullOrWhiteSpace(appName))
            {
                return "Give the app a name.";
            }

            uint app = ParseId(appId);
            if (appId.Trim().Length == 0)
            {
                return "Type the App ID, or press \"I don't have an App ID yet\".";
            }

            if (app == 0)
            {
                return "An App ID is only digits, such as 480.";
            }

            var ids = new List<uint> { app };
            var depots = new List<(string Name, string Text)> { ("Windows depot", depotId) };
            depots.AddRange(moreDepots.Select(entry => (SteamPlatforms.Name(entry.Platform) + " depot", entry.Id)));
            foreach ((string name, string text) in depots)
            {
                uint depot = ParseId(text);
                if (depot == 0)
                {
                    return $"The {name} ID is only digits.";
                }

                if (ids.Contains(depot))
                {
                    return $"The {name} ID is already used above: each depot has its own ID.";
                }

                ids.Add(depot);
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { appName.Trim() };
            foreach (AppEntry entry in moreApps)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || !names.Add(entry.Name.Trim()))
                {
                    return "Each app needs a name of its own.";
                }

                uint more = ParseId(entry.AppId);
                if (more == 0)
                {
                    return $"{entry.Name.Trim()}'s App ID is only digits.";
                }

                if (ids.Contains(more))
                {
                    return $"{entry.Name.Trim()}'s App ID is already used above.";
                }

                ids.Add(more);
                uint depot = entry.DepotId.Trim().Length == 0 ? more + 1 : ParseId(entry.DepotId);
                if (depot == 0 || ids.Contains(depot))
                {
                    return depot == 0 ? $"{entry.Name.Trim()}'s depot ID is only digits." : $"{entry.Name.Trim()}'s depot ID is already used above.";
                }

                ids.Add(depot);
            }

            return null;
        }

        private string NextFreeId()
        {
            uint app = ParseId(appId);
            if (app == 0)
            {
                return string.Empty;
            }

            uint highest = new[] { app, ParseId(depotId) }.Concat(moreDepots.Select(entry => ParseId(entry.Id))).Max();
            return (highest + 1).ToString(CultureInfo.InvariantCulture);
        }

        private void CreateConfig(bool withoutAppId)
        {
            try
            {
                var answers = new SetupAnswers
                {
                    AppName = string.IsNullOrWhiteSpace(appName) ? SteamSetup.SuggestedAppName : appName.Trim(),
                    AppId = withoutAppId ? 0 : ParseId(appId),
                    DepotId = withoutAppId ? 0 : ParseId(depotId),
                    OutputFolder = outputFolder.Trim(),
                    SteamAccount = account.Trim(),
                    ConfigPath = configPath
                };
                foreach (DepotEntry entry in moreDepots)
                {
                    answers.MoreDepots.Add(new SetupDepot { Platform = entry.Platform, DepotId = withoutAppId ? 0 : ParseId(entry.Id) });
                }

                if (!withoutAppId)
                {
                    foreach (AppEntry entry in moreApps)
                    {
                        answers.MoreApps.Add(new SetupApp { Name = entry.Name.Trim(), AppId = ParseId(entry.AppId), DepotId = ParseId(entry.DepotId) });
                    }
                }

                SteamSetup.CreateConfig(answers, out string path);
                createdPath = path;
                Show(Page.Done);
            }
            catch (Exception exception)
            {
                error.text = "The config could not be made: " + exception.Message;
            }
        }

        private void PickConfigPath()
        {
            string folder = System.IO.Path.GetDirectoryName(configPath)?.Replace('\\', '/') ?? "Assets";
            string picked = EditorUtility.SaveFilePanelInProject("Where to keep the config", System.IO.Path.GetFileNameWithoutExtension(configPath), "asset",
                "The config holds no passwords and no personal settings, so it can be committed.", folder);
            if (!string.IsNullOrEmpty(picked))
            {
                configPath = picked;
                Show(Page.App, true);
            }
        }

        private void DownloadSteamCmd()
        {
            if (!EditorUtility.DisplayDialog("Download SteamCMD",
                    $"Download SteamCMD from Valve ({SteamCmd.DownloadUrl}, about 3 MB) into:\n\n{SteamCmd.ToolFolder}\n\n" +
                    "It updates itself every time it runs; the first time (the login) it downloads about 150 MB more.",
                    "Download", "Cancel"))
            {
                return;
            }

            bool begun = SteamCmd.Install(out string message);
            Show(Page.Connect, true);
            if (!begun)
            {
                error.text = message;
            }
        }

        private void PickSteamCmd()
        {
            string picked = EditorUtility.OpenFolderPanel($"Folder holding {SteamCmd.ExeName} (or the Steamworks SDK's tools/ContentBuilder)", string.Empty, string.Empty);
            if (string.IsNullOrEmpty(picked))
            {
                return;
            }

            bool used = SteamCmd.UseOwn(picked, out string message);
            Show(Page.Connect, true);
            if (!used)
            {
                error.text = message;
            }
        }

        private void AddSteamworks()
        {
            bool begun = SteamworksSetup.Fix(SteamworksSetup.FixInstall, null, out string message);
            Show(Page.Connect, true);
            if (begun)
            {
                EditorUtility.DisplayDialog("Get Steamworks.NET", message, "OK");
            }
            else
            {
                error.text = message;
            }
        }

        private static void OpenBuildProfiles()
        {
#if UNITY_6000_0_OR_NEWER
            EditorApplication.ExecuteMenuItem("File/Build Profiles");
#else
            EditorApplication.ExecuteMenuItem("File/Build Settings...");
#endif
        }

        private void OnSetupFinished(bool ready, string message)
        {
            if (body == null || page != Page.Connect)
            {
                return;
            }

            Show(Page.Connect, true);
            if (!ready)
            {
                error.text = message;
            }
        }

        private void OnKey(KeyDownEvent key)
        {
            if (overlay != null && overlay.resolvedStyle.display == DisplayStyle.Flex)
            {
                if (key.keyCode == KeyCode.Escape)
                {
                    ShowFeatures(false);
                    key.StopPropagation();
                }

                return;
            }

            if (key.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
            {
                Next();
                key.StopPropagation();
            }
        }

        /// <summary>Turns the main button on or off for the page's answers, and says what is wrong once the user has typed something.</summary>
        private void Revalidate(bool typed)
        {
            string wrong = problem?.Invoke();
            nextButton.SetEnabled(wrong == null);
            if (error != null && (typed || wrong == null))
            {
                error.text = typed && wrong != null ? wrong : string.Empty;
            }
        }

        // ---------- building blocks ----------

        private TextField Question(string question, string hint, string value, Action<string> changed)
        {
            body.Add(Text(question, "sbu-setup__question"));
            body.Add(Text(hint, "sbu-setup__hint"));
            TextField field = WindowStyle.WithClass(new TextField { value = value ?? string.Empty }, "sbu-setup__input");
            field.RegisterValueChangedCallback(change =>
            {
                changed(change.newValue ?? string.Empty);
                typedOnPage = true;
                Revalidate(true);
            });
            body.Add(field);
            error = Text(string.Empty, "sbu-setup__error");
            body.Add(error);
            return field;
        }

        /// <summary>A labelled field on the Steam app page.</summary>
        private VisualElement FieldRow(string label, string value, Action<string> changed, string tooltip)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-setup__field-row");
            TextField field = WindowStyle.WithClass(new TextField(label) { value = value ?? string.Empty }, "sbu-setup__field");
            field.tooltip = tooltip;
            field.RegisterValueChangedCallback(change =>
            {
                changed(change.newValue ?? string.Empty);
                typedOnPage = true;
                Revalidate(true);
            });
            row.Add(field);
            return row;
        }

        private Button Remove(Action remove)
        {
            Button button = WindowStyle.Button("×", () =>
            {
                remove();
                Show(page, true);
            }, ghost: true);
            button.AddToClassList("sbu-setup__remove");
            button.tooltip = "Remove";
            return button;
        }

        /// <summary>One thing the tool depends on: a numbered block with what it is and where it stands.</summary>
        private static VisualElement Need(string number, string title, string role, string text, out Label badge)
        {
            VisualElement block = WindowStyle.WithClass(new VisualElement(), "sbu-setup__need");
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-setup__need-head");
            head.Add(WindowStyle.WithClass(new Label(number), "sbu-setup__item-number"));
            VisualElement titles = WindowStyle.WithClass(new VisualElement(), "sbu-setup__need-titles");
            titles.Add(Text(title, "sbu-setup__need-title"));
            titles.Add(Text(role, "sbu-setup__need-role"));
            head.Add(titles);
            badge = WindowStyle.Badge(string.Empty, Tone.Muted);
            head.Add(badge);
            block.Add(head);
            block.Add(Text(text, "sbu-setup__need-text"));
            return block;
        }

        /// <summary>A small line with a tick or a warning sign.</summary>
        private static VisualElement Check(bool ok, string text)
        {
            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-setup__check");
            line.AddToClassList(ok ? "sbu-setup__check--ok" : "sbu-setup__check--warn");
            line.Add(WindowStyle.WithClass(new Label(ok ? "✓" : "!"), "sbu-setup__check-mark"));
            line.Add(Text(text, "sbu-setup__check-text"));
            return line;
        }

        private VisualElement Progress(Func<float> progress, Func<string> text)
        {
            var box = new VisualElement();
            VisualElement meter = WindowStyle.Meter(out VisualElement fill);
            meter.AddToClassList("sbu-setup__meter");
            Label line = Text(text(), "sbu-setup__note");
            box.Add(meter);
            box.Add(line);
            box.schedule.Execute(() =>
            {
                float value = progress();
                WindowStyle.SetMeter(fill, value < 0f ? 1f : value, value < 0f ? Tone.Muted : Tone.Info);
                line.text = value < 0f ? text() : $"{text()}  {Mathf.RoundToInt(value * 100f)}%";
            }).Every(200);
            return box;
        }

        private static VisualElement Feature(string text)
        {
            VisualElement item = WindowStyle.WithClass(new VisualElement(), "sbu-setup__feature");
            item.Add(WindowStyle.WithClass(new VisualElement(), "sbu-setup__feature-dot"));
            item.Add(Text(text, "sbu-setup__item-text"));
            return item;
        }

        private static VisualElement SiteItem(string number, string text, string url)
        {
            VisualElement item = WindowStyle.WithClass(new VisualElement(), "sbu-setup__item");
            item.Add(WindowStyle.WithClass(new Label(number), "sbu-setup__item-number"));
            item.Add(Text(text, "sbu-setup__item-text"));
            Button open = WindowStyle.Button("Open", () => Application.OpenURL(url), ghost: true);
            open.AddToClassList("sbu-button--small");
            open.tooltip = url;
            item.Add(open);
            return item;
        }

        private static Label Text(string text, string className)
        {
            Label label = WindowStyle.WithClass(new Label(text), className);
            label.enableRichText = false;
            return label;
        }

        private static VisualElement Buttons(params Button[] buttons)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-buttons");
            row.AddToClassList("sbu-setup__buttons");
            foreach (Button button in buttons)
            {
                button.EnableInClassList("sbu-setup__first", row.childCount == 0);
                row.Add(button);
            }

            return row;
        }

        private static uint ParseId(string text) =>
            uint.TryParse((text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0;
    }

    /// <summary>
    /// Opens the setup by itself, once per project on each computer: the whole setup the first time the package is
    /// in a project with no config, and only the connection to Steam the first time a project that already has a
    /// config (cloned from a teammate, say) is opened on a computer without SteamCMD or a Steam login.
    /// </summary>
    [InitializeOnLoad]
    internal static class SteamSetupLauncher
    {
        static SteamSetupLauncher()
        {
            if (!Application.isBatchMode)
            {
                EditorApplication.delayCall += Offer;
            }
        }

        private static string OfferedPreference => "SteamBuildUploader.SetupOffered." + PlayerSettings.productGUID;

        private static string JoinOfferedPreference => "SteamBuildUploader.JoinOffered." + PlayerSettings.productGUID;

        private static void Offer()
        {
            // Wait out an import, such as the package's own, so the style sheet and any config are in the asset database.
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += Offer;
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            if (!SteamSetup.HasAnyConfig)
            {
                if (!EditorPrefs.GetBool(OfferedPreference, false))
                {
                    EditorPrefs.SetBool(OfferedPreference, true);
                    SteamSetupWindow.OpenNew();
                }

                return;
            }

            if (!EditorPrefs.GetBool(JoinOfferedPreference, false) && SteamSetupWindow.NeedsConnecting)
            {
                EditorPrefs.SetBool(JoinOfferedPreference, true);
                SteamSetupWindow.Open();
            }
        }
    }
}
