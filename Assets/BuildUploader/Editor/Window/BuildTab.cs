using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The batch: the buttons that start and stop it, the version every build is stamped with, where builds go,
    /// and the profiles to build, each opened in place to edit its app, Build Profile, platform, overrides and
    /// its own before and after actions.
    /// </summary>
    internal sealed class BuildTab : BuildForSteamTab
    {
        private const string NoApp = "(none)";

        private readonly HashSet<int> opened = new();
        private readonly List<(Label Name, Label Meta)> rows = new();

        private Label playerVersion;
        private Label productName;
        private Label example;
        private Label progressBadge;
        private Label step;
        private VisualElement progressFill;
        private VisualElement editable;
        private Label profilesMeta;

        public BuildTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Build";

        public override string Badge => SteamBuildRunner.IsRunning ? "building" : null;

        public override void Build(VisualElement page)
        {
            rows.Clear();
            progressBadge = null;
            Serialized.Update();

            if (SteamBuildRunner.IsRunning)
            {
                page.Add(BuildProgress());
            }

            editable = new VisualElement();
            page.Add(editable);

            // The Build button on top builds; here are the profiles it builds, then the details.
            if (string.IsNullOrWhiteSpace(Config.OutputRoot))
            {
                editable.Add(WindowStyle.Callout(Tone.Warning, "No output folder", "Set one under Output below; every build gets a folder in it."));
            }

            editable.Add(BuildProfiles());
            editable.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(BuildVersion());
            right.Add(Fold("build.output", BuildOutput()));
            right.Add(Fold("build.playmode", BuildPlayMode()));
        }

        public override void Refresh()
        {
            playerVersion.text = PlayerSettings.bundleVersion;
            productName.text = PlayerSettings.productName;
            editable.SetEnabled(!SteamBuildRunner.IsRunning);

            int enabled = Config.Profiles.Count(profile => profile is { Enabled: true });
            profilesMeta.text = $"{enabled} of {Config.Profiles.Count} on. The Build button on top builds the ones that are on, each into its own folder.";

            DateTime now = DateTime.Now;
            SteamBuildProfile first = Config.Profiles.FirstOrDefault(profile => profile is { Enabled: true }) ?? Config.Profiles.FirstOrDefault();
            example.text = first != null ? Path.Combine(Fallback(Config.ResolvedOutputRoot, "(no output folder)"), Config.FolderNameFor(first, now)) : "Add a profile below.";
            for (int i = 0; i < rows.Count && i < Config.Profiles.Count; i++)
            {
                SteamBuildProfile profile = Config.Profiles[i];
                rows[i].Name.text = Fallback(profile.Label, "Unnamed");
                rows[i].Meta.text = Describe(profile, now);
            }

            if (progressBadge != null)
            {
                (int done, int count) = SteamBuildRunner.Progress;
                WindowStyle.SetBadge(progressBadge, $"{Math.Min(done + 1, count)} / {count}", Tone.Info);
                WindowStyle.SetMeter(progressFill, count == 0 ? 0f : done / (float)count, Tone.Info);
                step.text = SteamBuildRunner.Step;
            }
        }

        private VisualElement BuildProgress()
        {
            progressBadge = WindowStyle.Badge(string.Empty, Tone.Info);
            VisualElement card = Card("Building", "The editor is busy while a player builds; this page catches up between builds.", progressBadge,
                WindowStyle.Button("Cancel batch", () =>
                {
                    SteamBuildRunner.Cancel();
                    Context.RequestRebuild();
                }));
            card.Add(WindowStyle.Meter(out progressFill));
            card.Add(Line("Step", out step));
            return card;
        }

        private VisualElement BuildVersion()
        {
            VisualElement card = Card("Version", "Written to Player Settings when a batch starts. A Build Profile that sets its own version keeps it.");
            VisualElement versionLine = WindowStyle.WithClass(new VisualElement(), "sbu-line");
            versionLine.Add(WindowStyle.WithClass(new Label("App version"), "sbu-line__label"));
            TextField version = WindowStyle.WithClass(new TextField(), "sbu-field");
            version.AddToClassList("sbu-line__field");
            version.BindProperty(Serialized.FindProperty(nameof(SteamBuildConfig.BundleVersion)));
            version.tooltip = "Empty keeps the Player Settings version.";
            versionLine.Add(version);
            versionLine.Add(LineButtons(
                Small("Apply", ApplyVersion, "Write this version to Player Settings now."),
                Small("From Player Settings", () =>
                {
                    Serialized.FindProperty(nameof(SteamBuildConfig.BundleVersion)).stringValue = PlayerSettings.bundleVersion;
                    Serialized.ApplyModifiedProperties();
                })));
            card.Add(versionLine);
            card.Add(Line("Player Settings", out playerVersion));
            card.Add(Line("Product name", out productName));
            return card;
        }

        /// <summary>
        /// The build type play mode acts as: what BuildInfo.BuildType says in the editor, and the App ID in the
        /// project's steam_appid.txt, so Steam starts as that type's app.
        /// </summary>
        private VisualElement BuildPlayMode()
        {
            List<string> types = Config.BuildTypeNames();
            string current = BuildTypeSetup.PlayModeBuildType(Config);
            SteamApp app = Config.AppForBuildType(current);
            VisualElement card = Card("Play mode",
                "Pressing Play acts as this build type: BuildInfo.BuildType says it, and steam_appid.txt in the project folder holds its app's ID. " +
                "Steam keeps the App ID it started with until Unity restarts.");
            if (types.Count == 0)
            {
                card.Add(WindowStyle.CardMeta("No build types yet: set them up on the Settings tab."));
                return card;
            }

            var picker = WindowStyle.WithClass(new DropdownField("Play mode acts as", types, Math.Max(0, types.IndexOf(current))), "sbu-field");
            picker.AddToClassList("sbu-dropdown");
            picker.tooltip = "The build type the editor plays as. Its app is the app of the first profile with this build type.";
            picker.RegisterValueChangedCallback(change =>
            {
                bool done = BuildTypeSetup.SetPlayMode(Config, change.newValue, out string message);
                Context.Report(message, done ? Tone.Success : Tone.Error);
                Context.RequestRebuild();
            });
            card.Add(picker);
            card.Add(Line("Steam app", app == null ? "none" : $"{app.Name} {app.AppId}"));
            if (!Config.GenerateBuildInfo && Config.BuildTypeSource == BuildTypeSource.List)
            {
                card.Add(WindowStyle.CardMeta("BuildInfo.cs is off, so only steam_appid.txt follows this. Turn it on under Build types on the Settings tab."));
            }

            return card;
        }

        private VisualElement BuildOutput()
        {
            VisualElement card = Card("Output", "Tokens: " + SteamBuildConfig.FolderNameTokens);
            card.AddToClassList("sbu-inspector");
            card.Add(FolderField(nameof(SteamBuildConfig.OutputRoot), "Output folder"));
            card.Add(Field(nameof(SteamBuildConfig.FolderNameTemplate)));
            card.Add(Line("Next build", out example));
            return card;
        }

        private VisualElement BuildProfiles()
        {
            VisualElement card = Card("Profiles", "…", Small("Add profile", AddProfile),
                Small("Build all", () => StartBatch(true), "Turns every profile on and builds them all."));
            profilesMeta = card.Q<Label>(className: "sbu-card__meta");

            SerializedProperty profiles = Serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
            if (profiles.arraySize == 0)
            {
                card.Add(WindowStyle.CardMeta("No profiles yet. Add one for each build a batch makes: a development build, a demo, the release."));
            }

            DateTime now = DateTime.Now;
            List<string> folderNames = Config.Profiles.Where(p => p is { Enabled: true }).Select(p => Config.FolderNameFor(p, now)).ToList();
            for (int i = 0; i < profiles.arraySize; i++)
            {
                card.Add(BuildProfileRow(profiles.GetArrayElementAtIndex(i), i, folderNames));
                if (opened.Contains(i))
                {
                    card.Add(BuildProfileEditor(profiles.GetArrayElementAtIndex(i), i));
                }
            }

            var uploadAfter = WindowStyle.WithClass(new Toggle { text = "Upload the builds when done" }, "sbu-profiles__toggle");
            uploadAfter.BindProperty(Serialized.FindProperty(nameof(SteamBuildConfig.UploadAfterBatch)));
            uploadAfter.tooltip = "After a batch that succeeded, upload its builds: each app's depots go up together as one Steam build.";
            VisualElement footer = WindowStyle.WithClass(new VisualElement(), "sbu-profiles__footer");
            footer.Add(uploadAfter);
            footer.Add(WindowStyle.WithClass(new VisualElement(), "sbu-spacer"));
            footer.Add(Small("Open output folder", OpenOutput));
            card.Add(footer);
            return card;
        }

        private VisualElement BuildProfileRow(SerializedProperty property, int index, List<string> enabledFolderNames)
        {
            SteamBuildProfile profile = Config.Profiles[index];
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
            row.EnableInClassList("sbu-model--disabled", !profile.Enabled);

            Toggle enabled = WindowStyle.WithClass(new Toggle(), "sbu-model__toggle");
            enabled.tooltip = "Built by the Build button on top.";
            enabled.BindProperty(property.FindPropertyRelative(nameof(SteamBuildProfile.Enabled)));
            enabled.RegisterValueChangedCallback(change => row.EnableInClassList("sbu-model--disabled", !change.newValue));
            row.Add(enabled);

            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
            Label name = WindowStyle.WithClass(new Label(), "sbu-model__name");
            Label meta = WindowStyle.WithClass(new Label(), "sbu-model__meta");
            text.Add(name);
            text.Add(meta);
            rows.Add((name, meta));

            VisualElement badges = WindowStyle.WithClass(new VisualElement(), "sbu-model__badges");
            List<string> problems = Config.Problems(profile);
            if (problems.Count > 0)
            {
                badges.Add(WindowStyle.Badge(problems.Count == 1 ? "1 problem" : $"{problems.Count} problems", Tone.Warning, string.Join("\n", problems)));
            }

            List<string> warnings = Config.Warnings(profile);
            if (warnings.Count > 0)
            {
                badges.Add(WindowStyle.Badge("build on a Mac", Tone.Warning, string.Join("\n", warnings)));
            }

            string folder = Config.FolderNameFor(profile, DateTime.Now);
            if (profile.Enabled && enabledFolderNames.Count(other => string.Equals(other, folder, StringComparison.OrdinalIgnoreCase)) > 1)
            {
                badges.Add(WindowStyle.Badge("same folder", Tone.Warning, "Another enabled profile builds into the same folder; add {suffix} or {label} to the folder name."));
            }

            if ((profile.Options & BuildOptions.Development) != 0)
            {
                badges.Add(WindowStyle.Badge("development", Tone.Muted));
            }

            int overrides = profile.SourceOverrides.Count + profile.AssetOverrides.Count;
            if (overrides > 0)
            {
                badges.Add(WindowStyle.Badge(overrides == 1 ? "1 override" : $"{overrides} overrides", Tone.Info,
                    "Values changed in the project while this profile builds, and put back afterwards."));
            }

            int actions = profile.BeforeBuild.Count + profile.AfterBuild.Count;
            if (actions > 0)
            {
                badges.Add(WindowStyle.Badge(actions == 1 ? "1 action" : $"{actions} actions", Tone.Info, "Methods run before or after this build."));
            }

            if (badges.childCount > 0)
            {
                text.Add(badges);
            }

            row.Add(text);

            VisualElement controls = WindowStyle.WithClass(new VisualElement(), "sbu-model__controls");
            controls.Add(Small(opened.Contains(index) ? "Close" : "Edit", () =>
            {
                if (!opened.Remove(index))
                {
                    opened.Add(index);
                }

                Context.RequestRebuild();
            }));
            controls.Add(Small("Build", () => StartOne(profile), "Build only this profile, whether it is on or not."));
            Button up = Small("↑", () => Move(index, index - 1), "Move up");
            up.SetEnabled(index > 0);
            controls.Add(up);
            Button down = Small("↓", () => Move(index, index + 1), "Move down");
            down.SetEnabled(index < Config.Profiles.Count - 1);
            controls.Add(down);
            controls.Add(Small("Duplicate", () => Duplicate(index)));
            controls.Add(Small("×", () => Remove(index), "Remove this profile"));
            row.Add(controls);
            return row;
        }

        private VisualElement BuildProfileEditor(SerializedProperty property, int index)
        {
            VisualElement panel = WindowStyle.WithClass(new VisualElement(), "sbu-subpanel");
            panel.AddToClassList("sbu-inspector");
            panel.Add(Field(property.FindPropertyRelative(nameof(SteamBuildProfile.Label))));
            panel.Add(Field(property.FindPropertyRelative(nameof(SteamBuildProfile.Suffix))));
            panel.Add(BuildTypeField(property.FindPropertyRelative(nameof(SteamBuildProfile.BuildType))));
            panel.Add(AppField(property.FindPropertyRelative(nameof(SteamBuildProfile.App))));
            // What it builds decides its depot and its warnings: lay the page out again when that changes.
            SteamBuildProfile shown = Config.Profiles[index];
            BuildTarget shownTarget = shown.EffectiveTarget;
            void RebuildIfTargetChanged(SerializedPropertyChangeEvent _)
            {
                if (index < Config.Profiles.Count && Config.Profiles[index].EffectiveTarget != shownTarget)
                {
                    Context.RequestRebuild();
                }
            }

#if UNITY_6000_0_OR_NEWER
            PropertyField buildProfile = Field(property.FindPropertyRelative(nameof(SteamBuildProfile.UnityBuildProfile)));
            buildProfile.RegisterValueChangeCallback(RebuildIfTargetChanged);
            panel.Add(buildProfile);
#endif
            PropertyField target = Field(property.FindPropertyRelative(nameof(SteamBuildProfile.Target)));
            target.RegisterValueChangeCallback(RebuildIfTargetChanged);
            panel.Add(target);
            panel.Add(Line("Uploads to", UploadsTo(shown)));
            foreach (string warning in Config.Warnings(shown))
            {
                panel.Add(WindowStyle.Callout(Tone.Warning, "Build the macOS version on a Mac", warning));
            }
            panel.Add(Field(property.FindPropertyRelative(nameof(SteamBuildProfile.Options))));
            panel.Add(Field(property.FindPropertyRelative(nameof(SteamBuildProfile.SourceOverrides))));
            panel.Add(Field(property.FindPropertyRelative(nameof(SteamBuildProfile.AssetOverrides))));
            panel.Add(WindowStyle.CardMeta(
                "Source overrides rewrite a field's initialiser in a script (the value is C#: true, 20, \"text\", Kind.Demo). " +
                "Asset overrides set a serialized property on an asset. Both are put back when the batch ends."));

            SteamBuildProfile profile = Config.Profiles[index];
            string listPath = property.propertyPath + ".";
            panel.Add(new BuildActionList(Serialized, listPath + nameof(SteamBuildProfile.BeforeBuild), "Before this build",
                "After the batch's Before each build actions. Return false to stop the batch.",
                () => Context.SampleContext(BuildActionStage.BeforeBuild, profile), Context.Report, Context.RequestRebuild));
            panel.Add(new BuildActionList(Serialized, listPath + nameof(SteamBuildProfile.AfterBuild), "After this build",
                "Before the batch's After each build actions. Return false to stop the batch.",
                () => Context.SampleContext(BuildActionStage.AfterBuild, profile), Context.Report, Context.RequestRebuild));
            return panel;
        }

        /// <summary>The profile's build type, picked from the build types on the Settings tab.</summary>
        private VisualElement BuildTypeField(SerializedProperty property)
        {
            List<string> choices = Config.BuildTypeNames();
            string current = property.stringValue;
            string match = choices.Find(name => string.Equals(name, current, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                choices.Insert(0, string.IsNullOrEmpty(current) ? NoApp : current);
            }

            DropdownField field = WindowStyle.WithClass(new DropdownField("Build Type", choices, Math.Max(0, choices.IndexOf(match ?? Fallback(current, NoApp)))), "sbu-dropdown");
#if UNITY_2022_1_OR_NEWER
            field.AddToClassList(BaseField<string>.alignedFieldUssClassName);
#endif
            field.tooltip = "What this build is: the game reads it from BuildInfo.BuildType. The build types are on the Settings tab.";
            string path = property.propertyPath;
            field.RegisterValueChangedCallback(change =>
            {
                Serialized.Update();
                Serialized.FindProperty(path).stringValue = change.newValue == NoApp ? string.Empty : change.newValue;
                Serialized.ApplyModifiedProperties();
                Context.RequestRebuild();
            });
            return field;
        }

        /// <summary>Where a profile's builds go: its app and the depot of the platform it builds.</summary>
        private string UploadsTo(SteamBuildProfile profile)
        {
            SteamDepot depot = Config.DepotFor(profile, out SteamApp app);
            if (app == null)
            {
                return "no app picked";
            }

            string platform = SteamPlatforms.Name(profile.Platform);
            return depot == null
                ? $"{app.Name} {app.AppId}, but it has no {Fallback(platform, profile.PlatformDisplay)} depot: add one on the Settings tab"
                : $"{app.Name} {app.AppId}  ·  {platform} depot {app.ResolveDepotId(depot)}";
        }

        /// <summary>The profile's app, picked from the apps on the Settings tab.</summary>
        private VisualElement AppField(SerializedProperty property)
        {
            List<string> choices = Config.Apps.Where(app => app != null).Select(app => app.Name).ToList();
            string current = property.stringValue;
            if (!choices.Contains(current))
            {
                choices.Insert(0, string.IsNullOrEmpty(current) ? NoApp : current);
            }

            DropdownField field = WindowStyle.WithClass(new DropdownField("Steam App", choices, Math.Max(0, choices.IndexOf(Fallback(current, NoApp)))), "sbu-dropdown");
#if UNITY_2022_1_OR_NEWER
            field.AddToClassList(BaseField<string>.alignedFieldUssClassName);
#endif
            field.tooltip = "The app and depot this build uploads to. Apps are listed on the Settings tab.";
            field.RegisterValueChangedCallback(change =>
            {
                property.stringValue = change.newValue == NoApp ? string.Empty : change.newValue;
                Serialized.ApplyModifiedProperties();
                Context.RequestRebuild();
            });
            return field;
        }

        /// <summary>A path field with a folder picker; a folder inside the project is kept relative, so the config travels.</summary>
        private VisualElement FolderField(string property, string title)
        {
            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-line");
            PropertyField field = Field(property);
            field.AddToClassList("sbu-line__field");
            line.Add(field);
            line.Add(LineButtons(Small("Browse…", () =>
            {
                SerializedProperty path = Serialized.FindProperty(property);
                string picked = EditorUtility.OpenFolderPanel(title, SteamBuildConfig.ResolveProjectPath(path.stringValue), string.Empty);
                if (string.IsNullOrEmpty(picked))
                {
                    return;
                }

                path.stringValue = SteamBuildConfig.ToProjectRelative(picked);
                Serialized.ApplyModifiedProperties();
            })));
            return line;
        }

        private void AddProfile()
        {
            SerializedProperty profiles = Serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
            int index = profiles.arraySize;
            profiles.arraySize++;
            SerializedProperty added = profiles.GetArrayElementAtIndex(index);
            added.FindPropertyRelative(nameof(SteamBuildProfile.Label)).stringValue = "New profile";
            added.FindPropertyRelative(nameof(SteamBuildProfile.Enabled)).boolValue = true;
            if (index == 0)
            {
                List<string> types = Config.BuildTypeNames();
                added.FindPropertyRelative(nameof(SteamBuildProfile.BuildType)).stringValue =
                    types.Find(name => string.Equals(name, "Dev", StringComparison.OrdinalIgnoreCase)) ?? types.FirstOrDefault() ?? string.Empty;
                added.FindPropertyRelative(nameof(SteamBuildProfile.Suffix)).stringValue = "DEV";
                added.FindPropertyRelative(nameof(SteamBuildProfile.App)).stringValue = Config.Apps.Count > 0 ? Config.Apps[0].Name : string.Empty;
                added.FindPropertyRelative(nameof(SteamBuildProfile.Target)).intValue = (int)BuildTarget.StandaloneWindows64;
            }

            Serialized.ApplyModifiedProperties();
            opened.Add(index);
            Context.RequestRebuild();
        }

        private void Duplicate(int index)
        {
            SerializedProperty profiles = Serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
            profiles.InsertArrayElementAtIndex(index);
            SerializedProperty copy = profiles.GetArrayElementAtIndex(index + 1);
            copy.FindPropertyRelative(nameof(SteamBuildProfile.Label)).stringValue += " copy";
            Serialized.ApplyModifiedProperties();
            opened.Clear();
            opened.Add(index + 1);
            Context.RequestRebuild();
        }

        private void Move(int from, int to)
        {
            Serialized.FindProperty(nameof(SteamBuildConfig.Profiles)).MoveArrayElement(from, to);
            Serialized.ApplyModifiedProperties();
            bool wasOpen = opened.Remove(from);
            bool otherOpen = opened.Remove(to);
            if (wasOpen)
            {
                opened.Add(to);
            }

            if (otherOpen)
            {
                opened.Add(from);
            }

            Context.RequestRebuild();
        }

        private void Remove(int index)
        {
            string label = Config.Profiles[index].Label;
            if (!EditorUtility.DisplayDialog("Remove profile", $"Remove the profile \"{label}\"? Undo brings it back.", "Remove", "Cancel"))
            {
                return;
            }

            Serialized.FindProperty(nameof(SteamBuildConfig.Profiles)).DeleteArrayElementAtIndex(index);
            Serialized.ApplyModifiedProperties();
            opened.Clear();
            Context.Report($"Removed the profile {label}", Tone.Muted);
            Context.RequestRebuild();
        }

        private void ApplyVersion()
        {
            string version = Config.VersionOrPlayerSettings;
            PlayerSettings.bundleVersion = version;
            Context.Report($"Player Settings version set to {version}", Tone.Success);
        }

        private void StartBatch(bool all)
        {
            if (all)
            {
                SerializedProperty profiles = Serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
                for (int i = 0; i < profiles.arraySize; i++)
                {
                    profiles.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(SteamBuildProfile.Enabled)).boolValue = true;
                }

                Serialized.ApplyModifiedProperties();
            }

            Start(Config.Profiles.Where(profile => profile is { Enabled: true }).ToList());
        }

        private void StartOne(SteamBuildProfile profile) => Start(new List<SteamBuildProfile> { profile });

        private void Start(List<SteamBuildProfile> queued) => Context.StartBuild(queued);

        private void OpenOutput()
        {
            string root = Config.ResolvedOutputRoot;
            if (root.Length == 0)
            {
                Context.Report("No output folder is set", Tone.Warning);
                return;
            }

            Directory.CreateDirectory(root);
            EditorUtility.RevealInFinder(root);
        }

        private string Describe(SteamBuildProfile profile, DateTime now)
        {
            SteamDepot depot = Config.DepotFor(profile, out SteamApp app);
            string appText = app == null ? "no app" : $"{app.Name} {app.AppId}";
            string platform = Fallback(SteamPlatforms.Name(profile.Platform), profile.PlatformDisplay);
            string depotText = depot == null ? $"{platform}, no depot" : $"{platform} depot {app.ResolveDepotId(depot)}";
            string type = Config.BuildTypeOf(profile);
            return $"{Config.FolderNameFor(profile, now)}  ·  {Fallback(type, "no build type")}  ·  {appText}  ·  {depotText}";
        }
    }
}
