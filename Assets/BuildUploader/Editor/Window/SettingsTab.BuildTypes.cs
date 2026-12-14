using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// The Build types card: where the build types come from (this list, or an enum the game already has), the
    /// generated BuildInfo.cs, and the values each build also writes into the project's own config.
    /// </summary>
    internal sealed partial class SettingsTab
    {
        private const string ListChoice = "This list";
        private const string EnumChoice = "An enum in my project";

        private Label buildInfoBadge;
        private bool buildTypesOpened;

        private VisualElement BuildBuildTypes()
        {
            VisualElement card = Card("Build types",
                "The kinds of build the game tells apart, such as Release, Demo and Playtest. Each profile builds as one; " +
                "the game reads it from BuildInfo.BuildType, or from your own config through the links below.");
            card.AddToClassList("sbu-inspector");

            bool ownEnum = Config.BuildTypeSource == BuildTypeSource.OwnEnum;
            var source = WindowStyle.WithClass(new DropdownField("Build types come from", new List<string> { ListChoice, EnumChoice }, ownEnum ? 1 : 0), "sbu-field");
            source.AddToClassList("sbu-dropdown");
            source.tooltip = "Your own enum keeps the build types where the game already has them, such as an appBuildType in an AppConfig script.";
            source.RegisterValueChangedCallback(change =>
                EditConfig(nameof(SteamBuildConfig.BuildTypeSource), property => property.enumValueIndex = change.newValue == EnumChoice ? 1 : 0));
            card.Add(source);

            if (ownEnum)
            {
                card.Add(EnumPicker());
            }
            else
            {
                // The list starts open: its few names are the point of the card.
                SerializedProperty list = Serialized.FindProperty(nameof(SteamBuildConfig.BuildTypes));
                if (!buildTypesOpened)
                {
                    list.isExpanded = true;
                    buildTypesOpened = true;
                }

                card.Add(Field(list));
            }

            card.Add(BuildInfoSection());
            card.Add(LinksSection());

            var problems = new List<string>(SteamBuildOverrides.LinkProblems(Config));
            if (Config.GenerateBuildInfo || ownEnum)
            {
                problems.AddRange(BuildTypeSetup.Problems(Config));
            }

            foreach (string problem in problems.Distinct())
            {
                card.Add(WindowStyle.Callout(Tone.Warning, "Build types", problem));
            }

            return card;
        }

        /// <summary>The project's enums to pick the build types from, and the values of the one picked.</summary>
        private VisualElement EnumPicker()
        {
            VisualElement section = new();
            List<(string Key, string Display)> enums = BuildTypeSetup.ProjectEnums();
            var choices = enums.Select(each => each.Display).ToList();
            Type current = BuildTypeSetup.FindEnum(Config.BuildTypeEnum);
            string shown = current != null ? current.FullName.Replace('+', '.') : "(pick an enum)";
            if (!choices.Contains(shown))
            {
                choices.Insert(0, shown);
            }

            var picker = WindowStyle.WithClass(new DropdownField("Enum", choices, choices.IndexOf(shown)), "sbu-field");
            picker.AddToClassList("sbu-dropdown");
            picker.tooltip = "Public enums in the game's own scripts. Its values become the build types profiles pick from.";
            picker.RegisterValueChangedCallback(change =>
            {
                int index = enums.FindIndex(each => each.Display == change.newValue);
                if (index >= 0)
                {
                    EditConfig(nameof(SteamBuildConfig.BuildTypeEnum), property => property.stringValue = enums[index].Key);
                }
            });

            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-row");
            picker.AddToClassList("sbu-row__grow");
            line.Add(picker);
            line.Add(Small("Reload", () =>
            {
                BuildTypeSetup.ProjectEnums(true);
                Context.RequestRebuild();
            }, "Look for enums again, after adding one."));
            section.Add(line);

            if (current != null)
            {
                section.Add(Line("Build types", string.Join(", ", Enum.GetNames(current))));
            }

            return section;
        }

        private VisualElement BuildInfoSection()
        {
            VisualElement section = WindowStyle.WithClass(new VisualElement(), "sbu-section-break");
            bool generate = Config.GenerateBuildInfo;
            string state = generate ? BuildTypeSetup.State(Config) : "off";
            buildInfoBadge = WindowStyle.Badge(StateText(state), StateTone(state));

            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-row");
            var toggle = WindowStyle.WithClass(new Toggle("Make BuildInfo.cs") { value = generate }, "sbu-field");
            toggle.AddToClassList("sbu-row__grow");
            toggle.tooltip = $"Write {BuildTypeSetup.ScriptPath} (enum BuildType and class BuildInfo) and stamp every build's values for it. Off when your own config does that job.";
            toggle.RegisterValueChangedCallback(change => EditConfig(nameof(SteamBuildConfig.GenerateBuildInfo), property => property.boolValue = change.newValue));
            head.Add(toggle);
            head.Add(buildInfoBadge);
            if (generate && state.Length > 0)
            {
                head.Add(Small(state == "not made yet" ? "Write it now" : "Update it", WriteBuildInfo,
                    "Writes BuildInfo.cs now; the editor compiles it. A batch also does this before it builds."));
            }

            section.Add(head);
            if (generate)
            {
                var ns = WindowStyle.WithClass(new TextField("Namespace") { isDelayed = true, value = Config.BuildInfoNamespace ?? string.Empty }, "sbu-field");
                ns.tooltip = "Puts BuildType and BuildInfo in a namespace, for a game that already has a type of that name. Empty is the global namespace.";
                ns.RegisterValueChangedCallback(change => EditConfig(nameof(SteamBuildConfig.BuildInfoNamespace), property => property.stringValue = change.newValue.Trim()));
                section.Add(ns);
            }

            var defines = WindowStyle.WithClass(new Toggle("Define BUILD_<TYPE>") { value = Config.BuildTypeDefines }, "sbu-field");
            defines.tooltip = "Builds of each type also get a scripting define (BUILD_DEMO, BUILD_RELEASE…), so #if can leave code out of a build. " +
                              "A profile with a Unity Build Profile gets it in that profile's defines while it builds, which recompiles the editor's scripts.";
            defines.RegisterValueChangedCallback(change => EditConfig(nameof(SteamBuildConfig.BuildTypeDefines), property => property.boolValue = change.newValue));
            section.Add(defines);

            string example = Example();
            if (example.Length > 0)
            {
                section.Add(WindowStyle.WithClass(new TextField { multiline = true, isReadOnly = true, value = example }, "sbu-code"));
            }

            return section;
        }

        /// <summary>A few lines of game code using what this card sets up.</summary>
        private string Example()
        {
            List<string> names = Config.BuildTypeNames();
            string demo = names.Find(name => name.IndexOf("demo", StringComparison.OrdinalIgnoreCase) >= 0) ?? (names.Count > 1 ? names[1] : names.FirstOrDefault());
            if (string.IsNullOrEmpty(demo))
            {
                return string.Empty;
            }

            var lines = new List<string>();
            if (Config.GenerateBuildInfo)
            {
                Type own = Config.BuildTypeSource == BuildTypeSource.OwnEnum ? BuildTypeSetup.FindEnum(Config.BuildTypeEnum) : null;
                string enumName = own != null ? own.Name : "BuildType";
                lines.Add($"// In the game ({BuildTypeSetup.ScriptPath}):");
                lines.Add($"if (BuildInfo.BuildType == {enumName}.{demo}) {{ /* demo only */ }}");
                lines.Add("SteamAPI.RestartAppIfNecessary(new AppId_t(BuildInfo.AppId));");
                lines.Add("Debug.Log($\"{BuildInfo.Version} {BuildInfo.Platform}\");");
            }

            if (Config.BuildTypeDefines)
            {
                lines.Add($"#if {BuildTypeSetup.DefineFor(demo)}");
                lines.Add("    // only in builds of that type");
                lines.Add("#endif");
            }

            return string.Join("\n", lines);
        }

        private VisualElement LinksSection()
        {
            VisualElement section = WindowStyle.WithClass(new VisualElement(), "sbu-section-break");
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-row");
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-row__grow");
            text.Add(WindowStyle.WithClass(new Label("Each build also sets"), "sbu-row__caption"));
            text.Add(WindowStyle.CardMeta(
                "Write a build value into your own config, and put it back after the batch: a field's initialiser in a script " +
                "(drop the script; the editor recompiles) or a property on an asset such as a ScriptableObject (no recompile)."));
            head.Add(text);
            head.Add(Small("Add link", AddLink, "Link a build value to a field or property of your own."));
            section.Add(head);

            SteamBuildProfile sample = Config.Profiles.FirstOrDefault(profile => profile is { Enabled: true }) ?? Config.Profiles.FirstOrDefault(profile => profile != null);
            for (int i = 0; i < Config.BuildValueLinks.Count; i++)
            {
                if (Config.BuildValueLinks[i] != null)
                {
                    section.Add(LinkRow(i, Config.BuildValueLinks[i], sample));
                }
            }

            return section;
        }

        private VisualElement LinkRow(int index, BuildValueLink link, SteamBuildProfile sample)
        {
            string path = $"{nameof(SteamBuildConfig.BuildValueLinks)}.Array.data[{index}]";
            VisualElement wrapper = WindowStyle.WithClass(new VisualElement(), "sbu-link");
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-row");

            var value = WindowStyle.WithClass(new EnumField(link.Value), "sbu-link__value");
            value.AddToClassList("sbu-dropdown");
            value.tooltip = "The build value to write.";
            value.RegisterValueChangedCallback(change => EditConfig(path + "." + nameof(BuildValueLink.Value), property => property.enumValueIndex = (int)(BuildValue)change.newValue));
            row.Add(value);
            row.Add(WindowStyle.WithClass(new Label("→"), "sbu-row__hint"));

            var target = WindowStyle.WithClass(new ObjectField { objectType = typeof(Object), allowSceneObjects = false, value = link.Target }, "sbu-row__grow");
            target.tooltip = "A C# script (its field is rewritten) or an asset such as a ScriptableObject (its property is set).";
            target.RegisterValueChangedCallback(change => EditConfig(path + "." + nameof(BuildValueLink.Target), property => property.objectReferenceValue = change.newValue));
            row.Add(target);

            var member = WindowStyle.WithClass(new TextField { isDelayed = true, value = link.Member ?? string.Empty }, "sbu-row__grow");
            member.tooltip = "The field in the script, such as BuildType, or the property path on the asset, such as settings.buildType.";
            member.RegisterValueChangedCallback(change => EditConfig(path + "." + nameof(BuildValueLink.Member), property => property.stringValue = change.newValue.Trim()));
            row.Add(member);

            Button pick = Small("Pick…", null, "Pick a field of the script or a property of the asset.");
            pick.SetEnabled(link.Target != null);
            pick.clicked += () =>
            {
                var menu = new GenericMenu();
                List<(string Name, string Type)> members = SteamBuildOverrides.Members(link.Target);
                foreach ((string name, string type) in members)
                {
                    menu.AddItem(new GUIContent($"{name.Replace('/', '∕')}  ({type})"), name == link.Member,
                        () => EditConfig(path + "." + nameof(BuildValueLink.Member), property => property.stringValue = name));
                }

                if (members.Count == 0)
                {
                    menu.AddDisabledItem(new GUIContent(link.Target is MonoScript ? "No field with an initialiser" : "No simple property"));
                }

                menu.DropDown(pick.worldBound);
            };
            row.Add(pick);
            row.Add(Small("×", () =>
            {
                Serialized.Update();
                Serialized.FindProperty(nameof(SteamBuildConfig.BuildValueLinks)).DeleteArrayElementAtIndex(index);
                Serialized.ApplyModifiedProperties();
                Context.RequestRebuild();
            }, "Remove this link"));
            wrapper.Add(row);

            string described = SteamBuildOverrides.DescribeLink(Config, sample, link);
            if (described.Length > 0)
            {
                wrapper.Add(WindowStyle.WithClass(new Label(described), "sbu-link__hint"));
            }

            return wrapper;
        }

        private void AddLink()
        {
            Serialized.Update();
            SerializedProperty links = Serialized.FindProperty(nameof(SteamBuildConfig.BuildValueLinks));
            int index = links.arraySize;
            links.arraySize++;
            SerializedProperty added = links.GetArrayElementAtIndex(index);
            added.FindPropertyRelative(nameof(BuildValueLink.Value)).enumValueIndex = (int)BuildValue.BuildType;
            added.FindPropertyRelative(nameof(BuildValueLink.Target)).objectReferenceValue = null;
            added.FindPropertyRelative(nameof(BuildValueLink.Member)).stringValue = string.Empty;
            Serialized.ApplyModifiedProperties();
            Context.RequestRebuild();
        }

        private void WriteBuildInfo()
        {
            bool done = BuildTypeSetup.Generate(Config, out string message);
            Context.Report(message, done ? Tone.Success : Tone.Error);
            Context.RequestRebuild();
        }

        /// <summary>Changes one property of the config, with undo, and lays the page out again.</summary>
        private void EditConfig(string path, Action<SerializedProperty> change)
        {
            Serialized.Update();
            SerializedProperty property = Serialized.FindProperty(path);
            if (property == null)
            {
                return;
            }

            change(property);
            Serialized.ApplyModifiedProperties();
            Context.RequestRebuild();
        }

        private void RefreshBuildInfoBadge()
        {
            if (buildInfoBadge == null || Config == null)
            {
                return;
            }

            string state = Config.GenerateBuildInfo ? BuildTypeSetup.State(Config) : "off";
            WindowStyle.SetBadge(buildInfoBadge, StateText(state), StateTone(state));
        }

        private static string StateText(string state) => state.Length == 0 ? "up to date" : state;

        private static Tone StateTone(string state) => state.Length == 0 ? Tone.Success : state == "off" ? Tone.Muted : Tone.Warning;
    }
}
