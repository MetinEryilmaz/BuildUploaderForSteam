using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>The Steam apps card: each app with its App ID, its depots by platform and the branch uploads are set live on.</summary>
    internal sealed partial class SettingsTab
    {
        private VisualElement BuildApps()
        {
            VisualElement card = Card("Steam apps",
                "The game, its demo, a playtest: each is an app with its own App ID. An app has a depot per platform; " +
                "a profile uploads to the depot of the platform it builds, and an upload sends every platform of a version as one Steam build.",
                Small("Add app", AddApp, "A demo or playtest has an App ID of its own: add it as another app."),
                Small("All apps", () => Application.OpenURL(SteamworksPages.AllApps), "Opens the list of all your apps on the Steamworks site, with their App IDs."));

            SerializedProperty apps = Serialized.FindProperty(nameof(SteamBuildConfig.Apps));
            if (apps.arraySize == 0)
            {
                card.Add(WindowStyle.CardMeta("No apps yet. Add the game's app with its App ID from Steamworks."));
            }

            for (int i = 0; i < apps.arraySize; i++)
            {
                if (i < Config.Apps.Count && Config.Apps[i] != null)
                {
                    card.Add(AppPanel(apps.GetArrayElementAtIndex(i), i));
                }
            }

            return card;
        }

        private VisualElement AppPanel(SerializedProperty property, int index)
        {
            SteamApp app = Config.Apps[index];
            VisualElement panel = WindowStyle.WithClass(new VisualElement(), "sbu-app");
            panel.AddToClassList("sbu-inspector");

            string path = property.propertyPath;
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-row");
            var name = WindowStyle.WithClass(new TextField("Name") { isDelayed = true, value = app.Name }, "sbu-field");
            name.AddToClassList("sbu-row__grow");
            name.tooltip = "What profiles pick the app by. Renaming it renames it in the profiles too.";
            name.RegisterValueChangedCallback(change => RenameApp(path, change.previousValue, change.newValue));
            head.Add(name);
            head.Add(Small("×", () => RemoveApp(index), "Remove this app"));
            panel.Add(head);

            panel.Add(IdField("App ID", path + "." + nameof(SteamApp.AppId), app.AppId, "The app's ID on Steamworks; a demo or playtest has its own."));
            if (app.AppId > 0)
            {
                // The app's pages on Steamworks, for what this tool cannot set: shown once the App ID is in.
                uint id = app.AppId;
                VisualElement links = Buttons(
                    Small("Depots", () => Application.OpenURL(SteamworksPages.Depots(id)),
                        "SteamPipe > Depots on Steamworks: the app's depot IDs and which platform each is for."),
                    Small("Launch options", () => Application.OpenURL(SteamworksPages.LaunchOptions(id)),
                        "Installation > General on Steamworks: which file starts the game (the .exe on Windows), for each platform."),
                    Small("Builds", () => Application.OpenURL(SteamworksPages.Builds(id)),
                        "SteamPipe > Builds on Steamworks: the uploads, and setting one live on a branch."),
                    Small("App page", () => Application.OpenURL(SteamworksPages.App(id)),
                        "The app's page on Steamworks, with the Publish tab."));
                links.AddToClassList("sbu-app__links");
                panel.Add(links);
            }

            var branch = WindowStyle.WithClass(new TextField("Set live branch") { isDelayed = true, value = app.SetLiveBranch ?? string.Empty }, "sbu-field");
            branch.tooltip = property.FindPropertyRelative(nameof(SteamApp.SetLiveBranch)).tooltip;
            branch.RegisterValueChangedCallback(change => EditConfig(path + "." + nameof(SteamApp.SetLiveBranch), field => field.stringValue = change.newValue.Trim()));
            panel.Add(branch);

            panel.Add(WindowStyle.WithClass(new Label("Depots"), "sbu-row__caption"));
            panel.Add(WindowStyle.WithClass(new Label("Each platform's depot ID, from Steamworks (SteamPipe > Depots). 0 is App ID + 1."), "sbu-row__note"));

            SerializedProperty depots = property.FindPropertyRelative(nameof(SteamApp.Depots));
            for (int d = 0; d < depots.arraySize; d++)
            {
                panel.Add(DepotRow(depots, d, app));
            }

            panel.Add(Buttons(Small("Add depot", () => AddDepot(depots, app), "Another platform: macOS, Linux, or one depot for any platform.")));
            foreach (string problem in SteamBuildConfig.AppProblems(app))
            {
                panel.Add(WindowStyle.Callout(Tone.Warning, app.Name, problem));
            }

            return panel;
        }

        private VisualElement DepotRow(SerializedProperty depots, int index, SteamApp app)
        {
            string path = depots.GetArrayElementAtIndex(index).propertyPath;
            SteamDepot value = index < app.Depots.Count ? app.Depots[index] : null;
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-row");
            row.AddToClassList("sbu-depot");

            var platform = WindowStyle.WithClass(new EnumField(value?.Platform ?? DepotPlatform.Windows), "sbu-depot__platform");
            platform.AddToClassList("sbu-dropdown");
            platform.tooltip = "Builds for this platform upload to this depot. Any platform takes the platforms no other depot has.";
            platform.RegisterValueChangedCallback(change =>
                EditConfig(path + "." + nameof(SteamDepot.Platform), field => field.enumValueIndex = (int)(DepotPlatform)change.newValue));
            row.Add(platform);

            LongField id = IdField(null, path + "." + nameof(SteamDepot.DepotId), value?.DepotId ?? 0, "The depot's ID. 0 uses App ID + 1, the first depot Steam makes for an app.");
            id.AddToClassList("sbu-row__grow");
            row.Add(id);

            uint resolved = app.ResolveDepotId(value);
            row.Add(WindowStyle.WithClass(new Label(value != null && value.DepotId == 0 && resolved != 0 ? $"= {resolved}" : string.Empty), "sbu-depot__hint"));
            row.Add(Small("×", () =>
            {
                depots.DeleteArrayElementAtIndex(index);
                Serialized.ApplyModifiedProperties();
                Context.RequestRebuild();
            }, "Remove this depot"));
            return row;
        }

        /// <summary>An ID field for a uint, written to the config when Enter is pressed or the field is left.</summary>
        private LongField IdField(string label, string path, uint value, string tooltip)
        {
            var field = WindowStyle.WithClass(new LongField(label) { isDelayed = true, tooltip = tooltip, value = value }, "sbu-field");
            field.RegisterValueChangedCallback(change =>
            {
                long id = Math.Max(0, Math.Min(uint.MaxValue, change.newValue));
                EditConfig(path, property => property.longValue = id);
            });
            return field;
        }

        private void AddApp()
        {
            SerializedProperty apps = Serialized.FindProperty(nameof(SteamBuildConfig.Apps));
            int index = apps.arraySize;
            apps.arraySize++;
            SerializedProperty added = apps.GetArrayElementAtIndex(index);
            string name = index == 0 ? "Main" : "Demo";
            for (int n = 2; Config.FindApp(name) != null; n++)
            {
                name = index == 0 ? $"Main {n}" : $"Demo {n}";
            }

            added.FindPropertyRelative(nameof(SteamApp.Name)).stringValue = name;
            added.FindPropertyRelative(nameof(SteamApp.AppId)).longValue = 0;
            added.FindPropertyRelative(nameof(SteamApp.SetLiveBranch)).stringValue = string.Empty;
            SerializedProperty depots = added.FindPropertyRelative(nameof(SteamApp.Depots));
            depots.arraySize = 1;
            depots.GetArrayElementAtIndex(0).FindPropertyRelative(nameof(SteamDepot.Platform)).enumValueIndex = (int)DepotPlatform.Windows;
            depots.GetArrayElementAtIndex(0).FindPropertyRelative(nameof(SteamDepot.DepotId)).longValue = 0;
            Serialized.ApplyModifiedProperties();
            Context.RequestRebuild();
        }

        private void AddDepot(SerializedProperty depots, SteamApp app)
        {
            DepotPlatform next = new[] { DepotPlatform.Windows, DepotPlatform.macOS, DepotPlatform.Linux }
                .FirstOrDefault(platform => app.Depots.All(depot => depot == null || depot.Platform != platform));
            uint highest = app.Depots.Where(depot => depot != null).Select(app.ResolveDepotId).DefaultIfEmpty(app.AppId).Max();
            int index = depots.arraySize;
            depots.arraySize++;
            SerializedProperty added = depots.GetArrayElementAtIndex(index);
            added.FindPropertyRelative(nameof(SteamDepot.Platform)).enumValueIndex = (int)next;
            added.FindPropertyRelative(nameof(SteamDepot.DepotId)).longValue = highest > 0 ? highest + 1 : 0;
            Serialized.ApplyModifiedProperties();
            Context.Report($"Added a {SteamPlatforms.Name(next)} depot as {highest + 1}: check its ID against Steamworks (SteamPipe > Depots)", Tone.Info);
            Context.RequestRebuild();
        }

        private void RemoveApp(int index)
        {
            SteamApp app = Config.Apps[index];
            int using_ = Config.Profiles.Count(profile => profile != null && string.Equals(profile.App, app.Name, StringComparison.OrdinalIgnoreCase));
            string question = using_ > 0
                ? $"Remove the Steam app \"{app.Name}\"? {using_} profile(s) upload to it and will need another app. Undo brings it back."
                : $"Remove the Steam app \"{app.Name}\"? Undo brings it back.";
            if (!EditorUtility.DisplayDialog("Remove Steam app", question, "Remove", "Cancel"))
            {
                return;
            }

            Serialized.FindProperty(nameof(SteamBuildConfig.Apps)).DeleteArrayElementAtIndex(index);
            Serialized.ApplyModifiedProperties();
            Context.RequestRebuild();
        }

        /// <summary>Profiles pick an app by name, so renaming one renames it in the profiles that use it.</summary>
        private void RenameApp(string path, string from, string to)
        {
            to = (to ?? string.Empty).Trim();
            if (string.Equals(from, to, StringComparison.Ordinal))
            {
                return;
            }

            Serialized.Update();
            Serialized.FindProperty(path + "." + nameof(SteamApp.Name)).stringValue = to;
            SerializedProperty profiles = Serialized.FindProperty(nameof(SteamBuildConfig.Profiles));
            int renamed = 0;
            for (int i = 0; i < profiles.arraySize; i++)
            {
                SerializedProperty app = profiles.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(SteamBuildProfile.App));
                if (!string.IsNullOrWhiteSpace(from) && string.Equals(app.stringValue, from, StringComparison.OrdinalIgnoreCase))
                {
                    app.stringValue = to;
                    renamed++;
                }
            }

            Serialized.ApplyModifiedProperties();
            if (renamed > 0)
            {
                Context.Report($"Renamed the app in {renamed} profile(s) too", Tone.Muted);
            }

            Context.RequestRebuild();
        }
    }
}
