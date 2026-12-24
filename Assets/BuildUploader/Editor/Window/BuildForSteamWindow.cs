using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// Building a game for Steam and uploading it: a batch of profiles built one after another, the actions run
    /// around it, the finished builds, an upload preview of the one picked and its size report, one tab each.
    /// Every project-specific value lives in a <see cref="SteamBuildConfig"/> asset picked in the header, so the
    /// window itself knows nothing about a game. The layout follows the window's shape: tabs on top or down the
    /// side, one column or two. Scripts and agents drive the same tool through <see cref="Api"/>.
    /// </summary>
    public sealed class BuildForSteamWindow : EditorWindow
    {
        private const long RefreshMilliseconds = 250;
        private const float NarrowWidth = 560f;
        private const float WideContentWidth = 940f;
        private const float LandscapeMinWidth = 760f;
        private const float LandscapeAspect = 1.45f;
        private const float ShortHeight = 460f;
        private const float SideNavWidth = 148f;

        [SerializeField] private int selected;

        private BuildForSteamContext context;
        private BuildForSteamTab[] tabs;
        private BuildForSteamTab shown;

        private Label subtitle;
        private ObjectField configField;
        private VisualElement tabBar;
        private ScrollView page;
        private Label statusTime;
        private Label status;

        // The bar on top: the two things most visits are for, and what to do next.
        private VisualElement quick;
        private Button quickBuild;
        private Label quickBuildTitle;
        private Label quickBuildMeta;
        private Button quickBuildMore;
        private Button quickUpload;
        private Button quickUploadMore;
        private Label quickUploadMeta;

        /// <summary>The build Upload to Steam opens, picked from its menu; empty is the newest. A new batch goes back to the newest.</summary>
        private string uploadPick = string.Empty;
        private Label quickStatus;
        private Button quickFix;
        private Action quickFixAction;
        private double quickCheckedAt = -100d;
        // Not kept over a script reload: the rebuilt window has none of the layout classes, so the layout must be applied again.
        [NonSerialized] private string layout = string.Empty;

        private static string ConfigPreference => "SteamBuildUploader.ConfigGuid." + PlayerSettings.productGUID;

        [MenuItem("Tools/Build Uploader for Steam", priority = 2000)]
        public static void Open()
        {
            GetWindow<BuildForSteamWindow>().Show();
        }

        /// <summary>The window's config, as found when it opens: the one used last in this project, or the only one there is.</summary>
        internal static SteamBuildConfig FindConfig()
        {
            string remembered = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(ConfigPreference, string.Empty));
            var config = string.IsNullOrEmpty(remembered) ? null : AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(remembered);
            if (config != null)
            {
                return config;
            }

            string first = AssetDatabase.FindAssets("t:" + nameof(SteamBuildConfig)).FirstOrDefault();
            return first == null ? null : AssetDatabase.LoadAssetAtPath<SteamBuildConfig>(AssetDatabase.GUIDToAssetPath(first));
        }

        /// <summary>Opens the window on a config, at the Build tab.</summary>
        internal static void OpenWith(SteamBuildConfig config)
        {
            Remember(config);
            var window = GetWindow<BuildForSteamWindow>();
            window.selected = 0;
            window.Show();
            window.Focus();
            // A window that was already open shows the config now; a new one finds it when it builds its UI.
            if (window.configField != null && config != null)
            {
                window.configField.SetValueWithoutNotify(config);
                window.UseConfig(config);
            }
        }

        internal static void Remember(SteamBuildConfig config)
        {
            if (config != null)
            {
                EditorPrefs.SetString(ConfigPreference, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(config)));
            }
        }

        private void OnEnable()
        {
            // Set here, not only when opened from the menu: a window restored from a saved layout keeps whatever title it was saved with.
            titleContent = new GUIContent(Api.ProductName, Icons.Small);
            minSize = new Vector2(360f, 320f);
            SteamBuildRunner.StatusChanged += OnRunnerStatus;
            SteamBuildRunner.BatchFinished += OnBatchFinished;
            SteamUploadWatcher.Finished += OnUploadFinished;
            SteamDepotDownload.Finished += OnDownloadFinished;
            SteamDepotVersions.Changed += OnSteamListing;
            SteamCmd.SetupFinished += OnSetupFinished;
            SteamworksSetup.Finished += OnSetupFinished;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            SteamBuildRunner.StatusChanged -= OnRunnerStatus;
            SteamBuildRunner.BatchFinished -= OnBatchFinished;
            SteamUploadWatcher.Finished -= OnUploadFinished;
            SteamDepotDownload.Finished -= OnDownloadFinished;
            SteamDepotVersions.Changed -= OnSteamListing;
            SteamCmd.SetupFinished -= OnSetupFinished;
            SteamworksSetup.Finished -= OnSetupFinished;
            Undo.undoRedoPerformed -= OnUndoRedo;
        }

        private void CreateGUI()
        {
            context = new BuildForSteamContext();
            context.Reported += ShowStatus;
            context.RebuildRequested += Rebuild;
            context.Navigated += Navigate;
            tabs = new BuildForSteamTab[]
            {
                new BuildTab(context),
                new BuildsTab(context),
                new UploadTab(context),
                new ReportTab(context),
                new ActionsTab(context),
                new SettingsTab(context)
            };
            selected = Mathf.Clamp(selected, 0, tabs.Length - 1);

            VisualElement root = rootVisualElement;
            WindowStyle.Apply(root);
            root.Add(WindowStyle.Header("Build Uploader for Steam", out subtitle, out VisualElement actions));

            configField = WindowStyle.WithClass(new ObjectField { objectType = typeof(SteamBuildConfig), allowSceneObjects = false }, "sbu-header__field");
            configField.tooltip = "The config this window builds with. A project can keep several, such as one per store setup.";
            configField.RegisterValueChangedCallback(change => UseConfig(change.newValue as SteamBuildConfig));
            actions.Add(configField);
            VisualElement buttons = WindowStyle.WithClass(new VisualElement(), "sbu-header__buttons");
            Button newButton = WindowStyle.Button("New…", SteamSetupWindow.OpenNew, ghost: true);
            newButton.tooltip = "Make another config with the setup's questions.";
            buttons.Add(newButton);
            buttons.Add(WindowStyle.Button("Refresh", () =>
            {
                context.RefreshBuilds();
                Rebuild();
            }, ghost: true));
            actions.Add(buttons);

            root.Add(BuildQuickBar());

            VisualElement body = WindowStyle.WithClass(new VisualElement(), "sbu-body");
            tabBar = WindowStyle.TabBar();
            body.Add(tabBar);
            page = WindowStyle.WithClass(new ScrollView(ScrollViewMode.Vertical), "sbu-page");
            page.contentContainer.AddToClassList("sbu-content");
            body.Add(page);
            root.Add(body);

            VisualElement footer = WindowStyle.WithClass(new VisualElement(), "sbu-status");
            statusTime = WindowStyle.Badge("idle", Tone.Muted);
            status = WindowStyle.WithClass(new Label(SteamBuildRunner.IsRunning ? SteamBuildRunner.Step : "Nothing done yet."), "sbu-status__text");
            footer.Add(statusTime);
            footer.Add(status);
            root.Add(footer);

            root.RegisterCallback<GeometryChangedEvent>(change => ApplyLayout(change.newRect.size));
            configField.SetValueWithoutNotify(FindConfig());
            UseConfig(configField.value as SteamBuildConfig);
            root.schedule.Execute(Tick).Every(RefreshMilliseconds);
        }

        /// <summary>
        /// Fits the layout to the window: tabs down the side when it is much wider than tall, two columns when
        /// the page has room, captions over values when it is narrow, a slimmer header when it is short.
        /// </summary>
        private void ApplyLayout(Vector2 size)
        {
            if (size.x <= 0f || size.y <= 0f)
            {
                return;
            }

            bool landscape = size.x >= LandscapeMinWidth && size.x >= size.y * LandscapeAspect;
            float contentWidth = size.x - (landscape ? SideNavWidth : 0f);
            bool narrow = size.x < NarrowWidth;
            bool wide = contentWidth >= WideContentWidth;
            bool isShort = size.y < ShortHeight;

            string next = $"{landscape}{narrow}{wide}{isShort}";
            if (next == layout)
            {
                return;
            }

            layout = next;
            VisualElement root = rootVisualElement;
            root.EnableInClassList("sbu-landscape", landscape);
            root.EnableInClassList("sbu-narrow", narrow);
            root.EnableInClassList("sbu-wide", wide);
            root.EnableInClassList("sbu-short", isShort);
        }

        private void UseConfig(SteamBuildConfig config)
        {
            Remember(config);
            if (config != null && config.MoveMachineSettings(SteamBuildUserSettings.instance))
            {
                EditorUtility.SetDirty(config);
                AssetDatabase.SaveAssets();
                ShowStatus("Moved the SteamCMD folder and Steam account out of the shared config, into your user settings", Tone.Info);
            }

            if (config != null && (config.Upgrade() | config.TakeUnsavedUpgrade()))
            {
                EditorUtility.SetDirty(config);
                AssetDatabase.SaveAssets();
                ShowStatus("Config updated for this version: each app now lists its depots by platform, and each profile has a build type", Tone.Info);
            }

            context.SetConfig(config);
            Rebuild();
        }

        private void Tick()
        {
            if (context == null)
            {
                return;
            }

            // The asset was deleted under the window.
            if (!context.HasConfig && !ReferenceEquals(context.Config, null))
            {
                configField.SetValueWithoutNotify(null);
                UseConfig(null);
                return;
            }

            UpdateSubtitle();
            UpdateQuickBar(false);
            shown?.Refresh();
        }

        private void Rebuild()
        {
            if (page == null)
            {
                return;
            }

            float scroll = page.scrollOffset.y;
            BuildTabs();
            UpdateSubtitle();
            UpdateQuickBar(true);
            page.Clear();
            shown = null;

            if (!context.HasConfig)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "No config picked",
                    "A config holds the project's output folder, Steam apps, build profiles and build actions. It is an asset, so it can be shared through version control.",
                    "Set up asks a few questions, one at a time, and makes one. Or pick one in the header."));
                VisualElement buttons = WindowStyle.WithClass(new VisualElement(), "sbu-buttons");
                buttons.Add(WindowStyle.Button("Set up…", SteamSetupWindow.OpenNew, primary: true));
                buttons.Add(WindowStyle.Button("Blank config…", CreateConfig, ghost: true));
                page.Add(buttons);
                return;
            }

            BuildForSteamTab tab = tabs[selected];
            tab.Build(page);
            tab.Refresh();
            shown = tab;
            page.schedule.Execute(() => page.scrollOffset = new Vector2(0f, scroll));
        }

        private VisualElement BuildQuickBar()
        {
            quick = WindowStyle.WithClass(new VisualElement(), "sbu-quick");
            quickBuild = BigButton(QuickBuild, true, out quickBuildTitle, out quickBuildMeta);
            quickUpload = BigButton(QuickUpload, false, out Label uploadTitle, out quickUploadMeta);
            uploadTitle.text = "Upload to Steam";
            quick.Add(Split(quickBuild, ShowBuildMenu, "Pick which profiles to build", out quickBuildMore));
            quick.Add(Split(quickUpload, ShowUploadMenu, "Pick which build to upload", out quickUploadMore));
            VisualElement state = WindowStyle.WithClass(new VisualElement(), "sbu-quick__state");
            quickStatus = WindowStyle.WithClass(new Label(), "sbu-quick__status");
            quickFix = WindowStyle.Button(string.Empty, () => quickFixAction?.Invoke());
            quickFix.AddToClassList("sbu-button--small");
            state.Add(quickStatus);
            state.Add(quickFix);
            quick.Add(state);
            return quick;
        }

        /// <summary>A big button with a small ▾ beside it that opens its menu.</summary>
        private static VisualElement Split(Button main, Action<Button> menu, string tooltip, out Button more)
        {
            VisualElement split = WindowStyle.WithClass(new VisualElement(), "sbu-quick__split");
            split.Add(main);
            Button arrow = null;
            arrow = WindowStyle.Button("▾", () => menu(arrow), main.ClassListContains("sbu-button--primary"));
            arrow.AddToClassList("sbu-quick__more");
            arrow.tooltip = tooltip;
            split.Add(arrow);
            more = arrow;
            return split;
        }

        private static Button BigButton(Action click, bool primary, out Label title, out Label meta)
        {
            Button button = WindowStyle.Button(string.Empty, click, primary);
            button.AddToClassList("sbu-quick__button");
            title = WindowStyle.WithClass(new Label(), "sbu-quick__title");
            meta = WindowStyle.WithClass(new Label(), "sbu-quick__meta");
            button.Add(title);
            button.Add(meta);
            return button;
        }

        /// <summary>Brings the bar on top up to date; what to do next is worked out every two seconds, or now when <paramref name="now"/>.</summary>
        private void UpdateQuickBar(bool now)
        {
            if (quick == null)
            {
                return;
            }

            quick.style.display = context.HasConfig ? DisplayStyle.Flex : DisplayStyle.None;
            if (!context.HasConfig)
            {
                return;
            }

            SteamBuildConfig config = context.Config;
            List<SteamBuildProfile> on = config.Profiles.Where(profile => profile is { Enabled: true }).ToList();
            bool running = SteamBuildRunner.IsRunning;
            if (running)
            {
                (int done, int count) = SteamBuildRunner.Progress;
                quickBuildTitle.text = "Stop building";
                quickBuildMeta.text = $"Building {Math.Min(done + 1, count)} of {count}";
                quickBuild.tooltip = "Stops the batch and puts the project back.";
                quickBuild.SetEnabled(true);
            }
            else
            {
                quickBuildTitle.text = "Build";
                quickBuildMeta.text = on.Count == 0 ? "No profile is on" : $"v{config.VersionOrPlayerSettings}  ·  {string.Join(", ", on.Select(profile => profile.Label))}";
                quickBuild.tooltip = "Builds every profile that is on, each into its own folder.";
                quickBuild.SetEnabled(on.Count > 0);
            }

            SteamBuildInfo newest = context.NewestBuild;
            SteamBuildInfo target = UploadTarget();
            quickUploadMeta.text = target == null ? "No build yet" : ReferenceEquals(target, newest) && uploadPick.Length == 0 ? "Newest: " + target.FolderName : target.FolderName;
            quickUpload.tooltip = target == null ? "Build first." : $"Opens {target.FolderName} on the Upload tab: check what goes to Steam, then press Upload. Pick another build with ▾.";
            quickUpload.SetEnabled(target != null && !running);
            quickUploadMore.SetEnabled(!running);
            quickBuildMore.SetEnabled(!running);

            double time = EditorApplication.timeSinceStartup;
            if (!now && time - quickCheckedAt < 2d && !running)
            {
                return;
            }

            quickCheckedAt = time;
            (string text, Tone tone, string fix, Action action) = NextStep(config, on, newest, running);
            quickStatus.text = text;
            foreach (Tone each in Enum.GetValues(typeof(Tone)))
            {
                quickStatus.EnableInClassList("sbu-quick__status--" + each.ToString().ToLowerInvariant(), each == tone);
            }

            quickFix.text = fix ?? string.Empty;
            quickFixAction = action;
            quickFix.style.display = action != null ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>The one thing to do next, most important first.</summary>
        private (string Text, Tone Tone, string Fix, Action Action) NextStep(SteamBuildConfig config, List<SteamBuildProfile> on, SteamBuildInfo newest, bool running)
        {
            if (running)
            {
                return (SteamBuildRunner.Step, Tone.Info, null, null);
            }

            if (on.Count == 0)
            {
                return ("No profile is on: tick one on the Build tab.", Tone.Warning, "Build tab", () => context.Open("Build"));
            }

            if (string.IsNullOrWhiteSpace(config.OutputRoot))
            {
                return ("Pick where builds go, on the Build tab.", Tone.Warning, "Build tab", () => context.Open("Build"));
            }

            foreach (SteamBuildProfile profile in on)
            {
                List<string> problems = config.Problems(profile);
                if (problems.Count > 0)
                {
                    return ($"{profile.Label}: {problems[0]}", Tone.Warning, "Show", () => context.Open("Build"));
                }
            }

            if (SteamCmd.IsSupportedHost)
            {
                SteamCmd.Location steamCmd = SteamCmd.Find();
                string user = SteamBuildUserSettings.instance.SteamUsername;
                if (!steamCmd.Success)
                {
                    return ("To upload, get SteamCMD first.", Tone.Info, "Set up", () => context.Open("Settings"));
                }

                if (!SteamCmd.IsValidUsername(user) || SteamCmd.SavedLogin(steamCmd, user) != SteamCmd.LoginState.Saved)
                {
                    return ("To upload, log in to Steam once.", Tone.Info, "Log in", () => context.Open("Settings"));
                }
            }

            return newest == null ? ("Ready to build.", Tone.Success, null, null) : ("Ready to build and upload.", Tone.Success, null, null);
        }

        private void QuickBuild()
        {
            if (SteamBuildRunner.IsRunning)
            {
                SteamBuildRunner.Cancel();
                Rebuild();
                return;
            }

            context.StartBuild(context.Config.Profiles.Where(profile => profile is { Enabled: true }).ToList());
        }

        private void QuickUpload()
        {
            SteamBuildInfo target = UploadTarget();
            if (target == null)
            {
                return;
            }

            context.Select(target);
            context.Open("Upload");
        }

        /// <summary>The build Upload to Steam opens: the one picked from its menu while it still exists, otherwise the newest.</summary>
        private SteamBuildInfo UploadTarget()
        {
            if (uploadPick.Length > 0)
            {
                SteamBuildInfo picked = context.Builds.FirstOrDefault(build => build is { IsValid: true } && string.Equals(build.FullPath, uploadPick, StringComparison.OrdinalIgnoreCase));
                if (picked != null)
                {
                    return picked;
                }
            }

            return context.NewestBuild;
        }

        /// <summary>Which profiles Build builds (the same ticks as the Build tab), or one profile on its own.</summary>
        private void ShowBuildMenu(Button anchor)
        {
            if (!context.HasConfig)
            {
                return;
            }

            var menu = new GenericMenu();
            List<SteamBuildProfile> profiles = context.Config.Profiles;
            menu.AddDisabledItem(new GUIContent("Build builds the ticked profiles"));
            for (int i = 0; i < profiles.Count; i++)
            {
                SteamBuildProfile profile = profiles[i];
                if (profile == null)
                {
                    continue;
                }

                int index = i;
                menu.AddItem(new GUIContent(MenuText($"{profile.Label}   ({profile.PlatformDisplay})")), profile.Enabled, () => SetProfileOn(index, !profile.Enabled));
            }

            menu.AddSeparator(string.Empty);
            foreach (SteamBuildProfile profile in profiles.Where(each => each != null))
            {
                SteamBuildProfile one = profile;
                menu.AddItem(new GUIContent("Build only one/" + MenuText(profile.Label)), false, () => context.StartBuild(new List<SteamBuildProfile> { one }));
            }

            menu.AddItem(new GUIContent("Edit the profiles on the Build tab"), false, () => context.Open("Build"));
            menu.DropDown(anchor.worldBound);
        }

        private void SetProfileOn(int index, bool on)
        {
            SerializedObject serialized = context.Serialized;
            serialized.Update();
            SerializedProperty profiles = serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
            if (index < 0 || index >= profiles.arraySize)
            {
                return;
            }

            profiles.GetArrayElementAtIndex(index).FindPropertyRelative(nameof(SteamBuildProfile.Enabled)).boolValue = on;
            serialized.ApplyModifiedProperties();
            Rebuild();
        }

        /// <summary>Which build Upload to Steam opens: the newest, or one picked from the latest builds.</summary>
        private void ShowUploadMenu(Button anchor)
        {
            var menu = new GenericMenu();
            SteamBuildInfo newest = context.NewestBuild;
            menu.AddItem(new GUIContent(newest == null ? "The newest build" : MenuText("The newest build: " + newest.FolderName)), uploadPick.Length == 0, () =>
            {
                uploadPick = string.Empty;
                UpdateQuickBar(true);
            });
            menu.AddSeparator(string.Empty);
            List<SteamBuildInfo> builds = context.Builds.Where(build => build is { IsValid: true }).OrderByDescending(build => build.CreatedAt).Take(20).ToList();
            if (builds.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("No builds yet"));
            }

            foreach (SteamBuildInfo build in builds)
            {
                SteamBuildInfo each = build;
                bool picked = uploadPick.Length > 0 && string.Equals(build.FullPath, uploadPick, StringComparison.OrdinalIgnoreCase);
                menu.AddItem(new GUIContent(MenuText($"{build.FolderName}   ·   {build.CreatedAt.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}")), picked, () =>
                {
                    uploadPick = each.FullPath;
                    UpdateQuickBar(true);
                });
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("All builds on the Builds tab"), false, () => context.Open("Builds"));
            menu.DropDown(anchor.worldBound);
        }

        /// <summary>A menu line as typed: a slash would open a submenu.</summary>
        private static string MenuText(string text) => (text ?? string.Empty).Replace('/', '\u2215');

        private void BuildTabs()
        {
            tabBar.Clear();
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                string badge = context.HasConfig ? tabs[i].Badge : null;
                tabBar.Add(WindowStyle.Tab(tabs[i].Title, i == selected, () =>
                {
                    if (selected != index)
                    {
                        selected = index;
                        page.scrollOffset = Vector2.zero;
                        Rebuild();
                    }
                }, badge != null ? WindowStyle.Badge(badge, Tone.Muted) : null));
            }
        }

        private void Navigate(string title)
        {
            int index = Array.FindIndex(tabs, tab => tab.Opens(title));
            if (index >= 0 && index != selected)
            {
                selected = index;
                page.scrollOffset = Vector2.zero;
            }

            Rebuild();
        }

        private void UpdateSubtitle()
        {
            if (!context.HasConfig)
            {
                subtitle.text = "No config  ·  pick or make one to start";
                return;
            }

            if (SteamBuildRunner.IsRunning)
            {
                (int done, int count) = SteamBuildRunner.Progress;
                subtitle.text = $"Building {Math.Min(done + 1, count)} of {count}  ·  {SteamBuildRunner.Step}";
                return;
            }

            SteamBuildConfig config = context.Config;
            int enabled = config.Profiles.Count(profile => profile is { Enabled: true });
            subtitle.text = $"{config.name}  ·  v{config.VersionOrPlayerSettings}  ·  {enabled} of {config.Profiles.Count} profiles on  ·  {context.Builds.Count} builds";
        }

        private void OnRunnerStatus(string message)
        {
            if (status != null)
            {
                bool failed = message.StartsWith("Build failed", StringComparison.Ordinal) || message.StartsWith("Batch stopped", StringComparison.Ordinal) ||
                              message.StartsWith("Build stopped", StringComparison.Ordinal) || message.StartsWith("Batch not started", StringComparison.Ordinal);
                ShowStatus(message, failed ? Tone.Error : Tone.Info);
            }
        }

        private void OnBatchFinished()
        {
            if (context == null)
            {
                return;
            }

            uploadPick = string.Empty;
            context.RefreshBuilds();
            Rebuild();
        }

        private void OnUploadFinished(string message, bool uploaded)
        {
            ShowStatus(message, uploaded ? Tone.Success : Tone.Error);
            if (uploaded && context != null)
            {
                // A download marked for it was deleted with the upload.
                context.RefreshBuilds();
                Rebuild();
            }
        }

        /// <summary>A depot version from Steam is in the builds folder, or its download failed or was cancelled.</summary>
        private void OnDownloadFinished(string message, bool downloaded)
        {
            ShowStatus(message, downloaded ? Tone.Success : Tone.Error);
            if (context == null)
            {
                return;
            }

            context.RefreshBuilds();
            Rebuild();
        }

        /// <summary>Steam answered, or did not, which versions of an app's depots it holds.</summary>
        private void OnSteamListing(uint appId)
        {
            if (context != null)
            {
                context.SteamAnswered(appId);
                Rebuild();
            }
        }

        private void OnSetupFinished(bool ready, string message)
        {
            ShowStatus(message, ready ? Tone.Success : Tone.Error);
            Rebuild();
        }

        private void OnUndoRedo()
        {
            if (context is { HasConfig: true })
            {
                context.Serialized.Update();
                Rebuild();
            }
        }

        private void ShowStatus(string message, Tone tone)
        {
            if (status == null)
            {
                return;
            }

            WindowStyle.SetBadge(statusTime, DateTime.Now.ToString("HH:mm:ss"), tone);
            status.text = message;
            status.tooltip = message;
        }

        private void CreateConfig()
        {
            string path = EditorUtility.SaveFilePanelInProject("New Build Uploader for Steam config", "SteamBuildConfig", "asset",
                "Where to keep the config. It holds no secrets and no machine paths, so it can be committed.");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var config = CreateInstance<SteamBuildConfig>();
            config.ResetToDefaults();
            config.BundleVersion = PlayerSettings.bundleVersion;
            AssetDatabase.CreateAsset(config, path);
            AssetDatabase.SaveAssets();
            configField.SetValueWithoutNotify(config);
            UseConfig(config);
            selected = Array.FindIndex(tabs, tab => tab is SettingsTab);
            Rebuild();
            ShowStatus($"Made {path}; set its Steam app and SteamCMD here", Tone.Success);
        }
    }
}
