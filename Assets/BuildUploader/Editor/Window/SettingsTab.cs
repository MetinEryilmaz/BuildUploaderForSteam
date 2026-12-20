using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// Setting up uploads on this machine (SteamCMD, the Steam account, a saved login) and the shared config:
    /// the Steam apps, how uploads are staged, what never ships and what happens to every build.
    /// </summary>
    internal sealed partial class SettingsTab : BuildForSteamTab
    {
        private Label setupBadge;
        private Label steamCmdBadge;
        private Label steamCmdStatus;
        private Label steamCmdFolder;
        private Label busyText;
        private Label accountBadge;
        private Label loginBadge;
        private Label loginStatus;
        private Button setupButton;
        private Button useOwnButton;
        private Button useBuiltInButton;
        private Button shareButton;
        private Button unshareButton;
        private Button loginButton;
        private VisualElement busyPanel;
        private VisualElement busyFill;
        private Label steamworksBadge;
        private VisualElement steamworksList;
        private VisualElement steamworksBusy;
        private VisualElement steamworksFill;
        private Label steamworksBusyText;
        private SteamworksReport shownSteamworks;
        private bool shownSteamworksBusy;

        public SettingsTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Settings";

        public override string Badge => SteamCmd.Find().Success && SteamCmd.IsValidUsername(SteamBuildUserSettings.instance.SteamUsername) ? null : "setup";

        public override void Build(VisualElement page)
        {
            Serialized.Update();
            // What every project needs first; the rest opens when wanted.
            page.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(BuildSetup());
            right.Add(BuildApps());
            page.Add(Columns(out VisualElement moreLeft, out VisualElement moreRight));
            moreLeft.Add(Fold("settings.steamworks", BuildSteamworks()));
            moreLeft.Add(Fold("settings.buildtypes", BuildBuildTypes()));
            moreRight.Add(Fold("settings.uploads", BuildUpload()));
            moreRight.Add(Fold("settings.shipping", BuildShipping()));
            moreRight.Add(Fold("settings.everybuild", BuildEveryBuild()));
            page.Add(Fold("settings.agents", BuildAgents()));
            // Only there when the tool has a build history source (the Steamworks Web API add-on).
            VisualElement history = SteamDepotVersions.History?.SettingsCard((message, good) => Context.Report(message, good ? Tone.Success : Tone.Error));
            if (history != null)
            {
                page.Add(Fold("settings.history", history));
            }

            page.Add(Buttons(
                WindowStyle.Button("Select config asset", () =>
                {
                    Selection.activeObject = Config;
                    EditorGUIUtility.PingObject(Config);
                }, ghost: true),
                WindowStyle.Button("Reset apps and profiles…", ResetDefaults, ghost: true)));
            page.Add(WindowStyle.CardMeta($"{Api.ProductName} {Api.Version}"));
            page.Add(WindowStyle.CardMeta(Api.Disclaimer));
        }

        public override void Refresh()
        {
            RefreshBuildInfoBadge();
            SteamBuildUserSettings settings = SteamBuildUserSettings.instance;
            SteamCmd.Location steamCmd = SteamCmd.Find();
            bool busy = SteamCmd.IsBusy;
            bool account = SteamCmd.IsValidUsername(settings.SteamUsername);
            SteamCmd.LoginState login = steamCmd.Success ? SteamCmd.SavedLogin(steamCmd, settings.SteamUsername) : SteamCmd.LoginState.Unknown;

            Step(steamCmdBadge, steamCmd.Success);
            steamCmdStatus.text = steamCmd.Installed ? SteamCmd.Describe(steamCmd) : steamCmd.Message;
            steamCmdFolder.text = steamCmd.Folder;
            Step(accountBadge, account);
            Step(loginBadge, login == SteamCmd.LoginState.Saved);
            loginStatus.text = !steamCmd.Success ? "Set up SteamCMD first."
                : !account ? "Set the Steam account first."
                : login == SteamCmd.LoginState.Saved ? $"SteamCMD keeps a login for {settings.SteamUsername}; uploads will not ask for the password."
                : login == SteamCmd.LoginState.NotSaved ? "No saved login. Log in once; SteamCMD asks for the password and Steam Guard code in its own window." + SteamCmd.LoginClearedHint
                : "Could not tell whether a login is saved.";

            bool ready = steamCmd.Success && account;
            WindowStyle.SetBadge(setupBadge, ready ? login == SteamCmd.LoginState.Saved ? "ready" : "log in once" : "setup needed",
                ready ? login == SteamCmd.LoginState.Saved ? Tone.Success : Tone.Info : Tone.Warning);

            // Once installed there is nothing more to do here: SteamCMD updates itself every time it runs.
            setupButton.style.display = steamCmd.BuiltIn && !steamCmd.Installed ? DisplayStyle.Flex : DisplayStyle.None;
            setupButton.SetEnabled(SteamCmd.IsSupportedHost && !busy);
            setupButton.text = busy ? "Downloading…" : "Install SteamCMD";
            setupButton.tooltip = $"Downloads SteamCMD from Valve ({SteamCmd.DownloadUrl}) into {SteamCmd.ToolFolder}.";
            useOwnButton.style.display = steamCmd.BuiltIn ? DisplayStyle.Flex : DisplayStyle.None;
            useBuiltInButton.style.display = steamCmd.BuiltIn ? DisplayStyle.None : DisplayStyle.Flex;
            shareButton.style.display = steamCmd.BuiltIn && !steamCmd.Shared && SteamCmd.IsSupportedHost ? DisplayStyle.Flex : DisplayStyle.None;
            unshareButton.style.display = steamCmd.Shared ? DisplayStyle.Flex : DisplayStyle.None;
            shareButton.SetEnabled(!busy);
            unshareButton.SetEnabled(!busy);
            loginButton.SetEnabled(steamCmd.Success && account && !busy);

            busyPanel.style.display = busy ? DisplayStyle.Flex : DisplayStyle.None;
            float progress = SteamCmd.BusyProgress;
            WindowStyle.SetMeter(busyFill, progress < 0f ? 1f : progress, progress < 0f ? Tone.Muted : Tone.Info);
            busyText.text = SteamCmd.BusyText;
            RefreshSteamworks();
        }

        private VisualElement BuildSetup()
        {
            SteamBuildUserSettings settings = SteamBuildUserSettings.instance;
            setupBadge = WindowStyle.Badge(string.Empty, Tone.Muted);
            VisualElement card = Card("Steam setup on this machine",
                "Kept for you only, in UserSettings/SteamBuildUploader.asset, never in the shared config. " +
                "Your password is only ever typed into SteamCMD's own window, which keeps its own login token.", setupBadge);

            // 1. SteamCMD
            card.Add(StepHead("1", "SteamCMD", out steamCmdBadge));
            card.Add(Line("Status", out steamCmdStatus));
            VisualElement folderLine = Line("Folder", out steamCmdFolder);
            folderLine.Add(LineButtons(Small("Show", () =>
            {
                string folder = SteamCmd.Find().Folder;
                if (Directory.Exists(folder))
                {
                    EditorUtility.RevealInFinder(folder);
                }
            })));
            card.Add(folderLine);
            setupButton = WindowStyle.Button("Install SteamCMD", InstallSteamCmd, primary: true);
            useOwnButton = Small("Use your own SteamCMD…", PickFolder,
                "Use a SteamCMD you already have, such as the Steamworks SDK's tools/ContentBuilder, instead of the tool's own.");
            useBuiltInButton = Small("Use the tool's own", () =>
            {
                SteamBuildUserSettings.instance.SteamCmdFolder = string.Empty;
                Context.InvalidatePreview();
                Context.Report("Using the tool's own SteamCMD", Tone.Success);
            }, "Go back to the SteamCMD the tool keeps in its own folder.");
            shareButton = Small("Share with my other projects…", ShareSteamCmd,
                $"Keep SteamCMD and its login in {SteamCmd.SharedFolder}, for every Unity project on this machine, so you log in once.");
            unshareButton = Small("Stop sharing", () =>
            {
                bool done = SteamCmd.SetShared(false, out string message);
                Context.InvalidatePreview();
                Context.Report(message, done ? Tone.Info : Tone.Error);
                Context.RequestRebuild();
            }, "Every project goes back to its own SteamCMD. The shared one stays where it is, with its login.");
            card.Add(Buttons(setupButton, useOwnButton, useBuiltInButton, shareButton, unshareButton));
            busyPanel = new VisualElement();
            busyPanel.Add(WindowStyle.Meter(out busyFill));
            busyPanel.Add(Line("Working", out busyText));
            card.Add(busyPanel);
            card.Add(WindowStyle.CardMeta(
                (SteamCmd.Shared
                    ? $"SteamCMD is shared: every Unity project on this machine uses the one in {SteamCmd.SharedFolder}, with one login, unless a project picks its own. "
                    : $"The tool keeps SteamCMD in its own {SteamCmd.BuiltInFolderName} folder: Unity does not import it, nothing of it goes into your game, " +
                      "and a .gitignore there keeps it and its saved login out of version control. Each project has its own and logs in once; share it to log in once for all of them. ") +
                "SteamCMD updates itself whenever it runs." +
                (SteamCmd.IsMac ? " On macOS it runs in Terminal and keeps its login in ~/Library/Application Support/Steam, which it shares with the Steam app." : string.Empty)));
            if (!SteamCmd.IsSupportedHost)
            {
                card.Add(WindowStyle.Callout(Tone.Info, "Uploading needs Windows or macOS", SteamCmd.UnsupportedHostMessage));
            }

            // 2. Account
            card.Add(StepHead("2", "Steam account", out accountBadge));
            var username = WindowStyle.WithClass(new TextField("Account name") { value = settings.SteamUsername, isDelayed = true }, "sbu-field");
            username.tooltip = "The Steam account that uploads: it needs the Edit App Metadata and Publish App Changes permissions on the app.";
            username.RegisterValueChangedCallback(change =>
            {
                SteamBuildUserSettings.instance.SteamUsername = change.newValue;
                Context.InvalidatePreview();
            });
            card.Add(username);
            card.Add(WindowStyle.CardMeta((settings.SteamUsernameFromMachine ? "Filled in from your other projects on this machine. " : string.Empty) +
                                          "Valve suggests a separate build account with only the upload permissions, and Steam Guard on."));

            // 3. Login
            card.Add(StepHead("3", "Log in once", out loginBadge));
            card.Add(Line("Login", out loginStatus));
            loginButton = WindowStyle.Button("Log in…", Login);
            loginButton.tooltip = "Opens SteamCMD in its own window to log in. Type the password and Steam Guard code there.";
            card.Add(Buttons(loginButton));
            return card;
        }

        private VisualElement BuildSteamworks()
        {
            steamworksBadge = WindowStyle.Badge(string.Empty, Tone.Muted);
            Button recheck = Small("Check again", () =>
            {
                SteamworksSetup.Recheck();
                RefreshSteamworks();
            }, "Read the project's scripts, scenes and steam_appid.txt again.");
            VisualElement card = Card("Steamworks in the game",
                "What the game needs to use Steam through Steamworks.NET: the SDK, the App ID, and something that starts Steam. " +
                "Building and uploading work without any of it.", steamworksBadge, recheck);
            steamworksList = new VisualElement();
            card.Add(steamworksList);
            steamworksBusy = new VisualElement();
            steamworksBusy.Add(WindowStyle.Meter(out steamworksFill));
            steamworksBusy.Add(Line("Working", out steamworksBusyText));
            card.Add(steamworksBusy);
            shownSteamworks = null;
            return card;
        }

        /// <summary>Redraws the checks only when they ran again or a download started or ended: they are not cheap to lay out.</summary>
        private void RefreshSteamworks()
        {
            // The scripts are read on a worker thread; until the first check is done there is nothing to show.
            SteamworksReport report = SteamworksSetup.Peek(Config);
            bool busy = SteamworksSetup.IsBusy;
            steamworksBusy.style.display = busy ? DisplayStyle.Flex : DisplayStyle.None;
            float progress = SteamworksSetup.BusyProgress;
            WindowStyle.SetMeter(steamworksFill, progress < 0f ? 1f : progress, progress < 0f ? Tone.Muted : Tone.Info);
            steamworksBusyText.text = SteamworksSetup.BusyText;
            if (ReferenceEquals(report, shownSteamworks) && busy == shownSteamworksBusy)
            {
                return;
            }

            shownSteamworks = report;
            shownSteamworksBusy = busy;
            if (report == null)
            {
                WindowStyle.SetBadge(steamworksBadge, "checking", Tone.Muted);
                steamworksList.Clear();
                steamworksList.Add(WindowStyle.WithClass(new Label("Reading the project's scripts…"), "sbu-steamworks__text"));
                return;
            }

            int problems = report.Problems;
            if (busy)
            {
                WindowStyle.SetBadge(steamworksBadge, "working", Tone.Info);
            }
            else if (!report.HasSteamworksNet)
            {
                WindowStyle.SetBadge(steamworksBadge, report.Sdk.Length > 0 ? report.Sdk : "not used", report.Sdk.Length > 0 ? Tone.Info : Tone.Muted);
            }
            else
            {
                WindowStyle.SetBadge(steamworksBadge, problems > 0 ? $"{problems} to fix" : "ready", problems > 0 ? Tone.Warning : Tone.Success);
            }

            steamworksList.Clear();
            foreach (SteamworksItem item in report.Items)
            {
                VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-actions__head");
                head.Add(WindowStyle.WithClass(new Label(item.Title), "sbu-actions__title"));
                head.Add(item.State switch
                {
                    SteamworksState.Ok => WindowStyle.Badge("ok", Tone.Success),
                    SteamworksState.Problem => WindowStyle.Badge("to fix", Tone.Warning),
                    _ => WindowStyle.Badge("note", Tone.Info)
                });
                steamworksList.Add(head);
                Label text = WindowStyle.WithClass(new Label(item.Message), "sbu-steamworks__text");
                Selectable(text);
                steamworksList.Add(text);
                if (item.Fix.Length > 0)
                {
                    SteamworksItem fix = item;
                    Button button = item.State == SteamworksState.Problem
                        ? WindowStyle.Button(item.FixLabel, () => RunSteamworksFix(fix), primary: true)
                        : Small(item.FixLabel, () => RunSteamworksFix(fix));
                    button.SetEnabled(!busy);
                    steamworksList.Add(Buttons(button));
                }
            }
        }

        private void RunSteamworksFix(SteamworksItem item)
        {
            SteamworksReport report = SteamworksSetup.Peek(Config) ?? SteamworksSetup.Check(Config);
            string ask = item.Fix switch
            {
                SteamworksSetup.FixInstall => null,
                SteamworksSetup.FixGetSteamManager =>
                    "Download SteamManager.cs (public domain, by the author of Steamworks.NET) from GitHub into " +
                    $"{SteamworksSetup.SteamManagerPath}{(report.AppId > 0 ? $", with RestartAppIfNecessary set to {report.AppId}" : string.Empty)}?",
                SteamworksSetup.FixRestartAppId =>
                    "Change these calls to SteamAPI.RestartAppIfNecessary:\n\n" +
                    string.Join("\n", SteamworksSetup.RestartEdits(report).Select(edit => $"{edit.Path}: {edit.From} → (AppId_t){report.AppId}")) +
                    "\n\nA player who starts the game outside Steam is then sent through Steam. While you test, the steam_appid.txt the tool writes into each build stops that.",
                SteamworksSetup.FixAddToScene =>
                    $"Add a SteamManager object to {SteamworksSetup.FirstBuildScene()}, the first scene of the build, and save the scene?",
                _ => null
            };

            if (ask != null && !EditorUtility.DisplayDialog("Steamworks in the game", ask, "Go ahead", "Cancel"))
            {
                return;
            }

            bool done = SteamworksSetup.Fix(item.Fix, Config, out string message);
            Context.Report(message, done ? Tone.Success : Tone.Error);
            RefreshSteamworks();
        }

        private VisualElement BuildUpload()
        {
            VisualElement card = Card("Uploads",
                $"An upload is staged in a {SteamUploadService.StagingFolderName} folder made next to the build's folder, and deleted when SteamCMD is done.");
            card.AddToClassList("sbu-inspector");
            card.Add(Field(nameof(SteamBuildConfig.UploadAfterBatch)));
            card.Add(Field(nameof(SteamBuildConfig.PreviewUploads)));
            return card;
        }

        private VisualElement BuildShipping()
        {
            VisualElement card = Card("What ships",
                $"Folders named with a marker are never copied or uploaded; \"{SteamBuildInfo.MetaFolderName}\", where the manifest and report live, never is. " +
                "Exclusions are copied but left out by Steam.");
            card.AddToClassList("sbu-inspector");
            card.Add(Field(nameof(SteamBuildConfig.SkipFolderMarkers)));
            card.Add(Field(nameof(SteamBuildConfig.DepotFileExclusions)));
            return card;
        }

        private VisualElement BuildEveryBuild()
        {
            VisualElement card = Card("Every build", "Done after each build of a batch, and when the batch ends. Methods to call go on the Actions tab.");
            card.AddToClassList("sbu-inspector");
            card.Add(Field(nameof(SteamBuildConfig.WriteSteamAppIdFile)));
            card.Add(Field(nameof(SteamBuildConfig.CopyIntoBuild)));
#if UNITY_6000_0_OR_NEWER
            card.Add(Field(nameof(SteamBuildConfig.RestoreBuildProfile)));
#endif
            return card;
        }

        private VisualElement BuildAgents()
        {
            VisualElement card = Card("Scripts and AI agents",
                "Everything this window does is also on BuildUploader.Api, made to be called from a build script, a CI job or an AI agent " +
                "driving the editor: every call returns JSON and none opens a dialog. Api.Help() describes them all.");
            card.Add(Buttons(
                Small("Copy agent guide", () =>
                {
                    EditorGUIUtility.systemCopyBuffer = Api.Help();
                    Context.Report("Copied the agent guide (Api.Help()) to the clipboard", Tone.Success);
                }, "Copies a description of the API and the usual workflow, to paste into an agent's instructions."),
                Small("Copy status JSON", () =>
                {
                    EditorGUIUtility.systemCopyBuffer = Api.Status();
                    Context.Report("Copied Api.Status() to the clipboard", Tone.Success);
                })));

            List<SkillInstaller.Skill> skills = SkillInstaller.List();
            if (skills.Count > 0)
            {
                int current = skills.Count(skill => skill.UpToDate);
                int old = skills.Count(skill => skill.Installed && !skill.UpToDate);
                card.Add(Line("Claude Code skills", out _,
                    current == skills.Count ? $"All {skills.Count} are in {SkillInstaller.DefaultFolder}."
                    : old > 0 ? $"{current} of {skills.Count} are current in {SkillInstaller.DefaultFolder}; {old} are from an older version."
                    : current == 0 ? $"Not in this project yet ({skills.Count} skills)."
                    : $"{current} of {skills.Count} are in {SkillInstaller.DefaultFolder}."));
                card.Add(Buttons(
                    Small(current == skills.Count ? "Skills installed" : old > 0 ? "Update the skills" : "Install Claude Code skills", () =>
                    {
                        bool done = SkillInstaller.Install(null, true, out string message, out _);
                        Context.Report(message, done ? Tone.Success : Tone.Error);
                        Context.RequestRebuild();
                    }, $"Copies {skills.Count} skill folders into {SkillInstaller.DefaultFolder} in the project folder: {string.Join(", ", skills.Select(skill => skill.Name))}. " +
                       "A skill tells an AI agent when to use the tool and which calls to make."),
                    Small("Show the skills", () => EditorUtility.RevealInFinder(Directory.Exists(SkillInstaller.TargetFolder()) && current + old > 0
                        ? SkillInstaller.TargetFolder()
                        : SkillInstaller.SourceFolder))));
                card.Add(WindowStyle.CardMeta(
                    "Skills are plain text files: one per task (set up, build, upload, send a missing platform's depot again, reports, delete builds, build types). " +
                    "Installing writes them next to your project's Assets folder, not into it, so nothing of them goes into a build. Commit them to share them with your team."));
            }

            return card;
        }

        private static VisualElement StepHead(string number, string title, out Label badge)
        {
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-actions__head");
            head.Add(WindowStyle.WithClass(new Label($"{number}.  {title}"), "sbu-actions__title"));
            badge = WindowStyle.Badge(string.Empty, Tone.Muted);
            head.Add(badge);
            return head;
        }

        private static void Step(Label badge, bool done) => WindowStyle.SetBadge(badge, done ? "done" : "to do", done ? Tone.Success : Tone.Warning);

        private void InstallSteamCmd()
        {
            if (!EditorUtility.DisplayDialog("Install SteamCMD",
                    $"Download SteamCMD from Valve ({SteamCmd.DownloadUrl}, about 3 MB) into:\n\n{SteamCmd.ToolFolder}\n\n" +
                    "SteamCMD updates itself every time it runs; its first run (the login) downloads about 150 MB more. " +
                    (SteamCmd.Shared ? "It is outside every project, shared by all of them." : "Unity does not import it and git leaves it out."),
                    "Download", "Cancel"))
            {
                return;
            }

            bool started = SteamCmd.Install(out string message);
            Context.Report(message, started ? Tone.Info : Tone.Error);
        }

        private void ShareSteamCmd()
        {
            bool hasOwn = File.Exists(Path.Combine(SteamCmd.BuiltInFolder, SteamCmd.ExeName));
            bool hasShared = File.Exists(Path.Combine(SteamCmd.SharedFolder, SteamCmd.ExeName));
            string what = hasShared ? "A shared SteamCMD is already there; this project will use it, with its login."
                : hasOwn ? "This project's SteamCMD, with its saved login, moves there."
                : "Install SteamCMD afterwards to put it there.";
            if (!EditorUtility.DisplayDialog("Share SteamCMD",
                    $"Keep SteamCMD for every Unity project on this machine in:\n\n{SteamCmd.SharedFolder}\n\n{what}\n\n" +
                    "Every project with Build Uploader for Steam then uses it, and you log in once, unless a project picks its own SteamCMD. " +
                    "Stop sharing on the Settings tab of any project.",
                    "Share", "Cancel"))
            {
                return;
            }

            bool done = SteamCmd.SetShared(true, out string message);
            Context.InvalidatePreview();
            Context.Report(message, done ? Tone.Success : Tone.Error);
            Context.RequestRebuild();
        }

        private void Login()
        {
            bool opened = SteamCmd.OpenLogin(SteamCmd.Find(), SteamBuildUserSettings.instance.SteamUsername, out string message);
            Context.Report(message, opened ? Tone.Info : Tone.Error);
        }

        private void PickFolder()
        {
            string picked = EditorUtility.OpenFolderPanel($"Folder holding {SteamCmd.ExeName} (or the Steamworks SDK's tools/ContentBuilder)", string.Empty, string.Empty);
            if (string.IsNullOrEmpty(picked))
            {
                return;
            }

            bool used = SteamCmd.UseOwn(picked, out string message);
            if (used)
            {
                Context.InvalidatePreview();
            }

            Context.Report(message, used ? Tone.Success : Tone.Error);
        }

        private void ResetDefaults()
        {
            if (!EditorUtility.DisplayDialog("Reset config", "Replace the apps and profiles with the defaults? Undo brings them back.", "Reset", "Cancel"))
            {
                return;
            }

            Undo.RecordObject(Config, "Reset Build Uploader for Steam config");
            Config.ResetToDefaults();
            EditorUtility.SetDirty(Config);
            Serialized.Update();
            Context.Report("Apps and profiles reset to the defaults", Tone.Muted);
            Context.RequestRebuild();
        }
    }
}
