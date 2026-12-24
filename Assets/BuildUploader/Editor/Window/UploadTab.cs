using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// Everything an upload of the picked build will do, laid out before it is done: the app and depot, the
    /// SteamCMD folders, the two scripts written for SteamCMD, and the files that go up or stay behind.
    /// </summary>
    internal sealed partial class UploadTab : BuildForSteamTab
    {
        private const int ShownWarnings = 6;
        private const int OpenedFolderLimit = 400;

        public UploadTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Upload";

        public override string Badge => SteamUploadWatcher.IsWatching ? "uploading" : SteamDepotDownload.IsDownloading ? "downloading" : null;

        public override void Build(VisualElement page)
        {
            if (Context.Selected == null)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "No build picked", "Pick Upload… on a build on the Builds tab to see what goes to Steam."));
                page.Add(Buttons(WindowStyle.Button("Go to Builds", () => Context.Open("Builds"))));
                return;
            }

            SteamUploadService.Preview preview = Context.Preview();
            SteamBuildInfo build = preview.Build;

            page.Add(BuildTop(preview));
            if (!preview.CanUpload)
            {
                VisualElement blocker = WindowStyle.Callout(Tone.Error, "This upload cannot start yet", preview.Blocker);
                if (!preview.SteamCmdLocation.Success || !preview.HasUsername)
                {
                    blocker.Add(Buttons(Small("Set up on the Settings tab", () => Context.Open("Settings"))));
                }

                page.Add(blocker);
            }

            foreach (SteamUploadService.MissingDepot missing in preview.MissingDepots)
            {
                page.Add(MissingCallout(missing));
            }

            HashSet<string> shown = new(preview.MissingDepots.Select(missing => missing.Note));
            foreach (string note in preview.Notes.Distinct().Where(note => !shown.Contains(note)))
            {
                VisualElement callout = WindowStyle.Callout(Tone.Warning, "Worth a look", note);
                if (preview.ShipsSteamAppId && note.StartsWith("steam_appid.txt", System.StringComparison.Ordinal))
                {
                    callout.Add(Buttons(Small("Leave it out of every upload", LeaveOutSteamAppId,
                        "Adds steam_appid.txt to the depot exclusions: it stays in the build folder, Steam leaves it out.")));
                }

                page.Add(callout);
            }

            foreach (string info in preview.Infos.Distinct().Where(info => !shown.Contains(info)))
            {
                page.Add(WindowStyle.Callout(Tone.Info, "From Steam", info));
            }

            if (build.IsValid && preview.App == null)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "App not in the config",
                    $"No app on the Settings tab has the ID {build.AppId}, so no branch comes from there: only one typed under \"Set live on\" is set live. The build still uploads to the app and depot it was made for."));
            }

            page.Add(BuildTogether(preview));
            page.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(Fold("upload.build", BuildBuild(build)));
            left.Add(Fold("upload.steam", BuildSteam(preview)));
            right.Add(Fold("upload.scripts", BuildScripts(preview)));
            foreach (SteamUploadService.DepotUpload depot in preview.Depots)
            {
                page.Add(Fold("upload.files", BuildFiles(depot, preview.Depots.Count() > 1)));
            }
        }

        private VisualElement BuildTop(SteamUploadService.Preview preview)
        {
            SteamBuildInfo build = preview.Build;
            Button upload = WindowStyle.Button(Config.PreviewUploads ? "Upload as preview" : "Upload", () => Upload(preview), primary: true);
            upload.AddToClassList("sbu-button--big");
            upload.SetEnabled(preview.CanUpload && !SteamBuildRunner.IsRunning && !SteamDepotDownload.IsDownloading);
            upload.tooltip = SteamDepotDownload.IsDownloading ? "A depot is being downloaded from Steam; upload once it is here."
                : preview.CanUpload ? "Stage the files below and open SteamCMD to upload them." : preview.Blocker;

            int depots = preview.Depots.Count();
            VisualElement card = Card(build.FolderName,
                "Upload sends this build to Steam through SteamCMD, in its own window. " +
                (depots > 1 ? $"Its {depots} depots go up as one Steam build. " : string.Empty) +
                $"The files are staged in a {SteamUploadService.StagingFolderName} folder next to the build, deleted when SteamCMD is done.",
                Small("Rescan", () =>
                {
                    Context.Preview(true);
                    Context.RequestRebuild();
                }), upload);

            var description = WindowStyle.WithClass(new TextField("Description") { value = preview.Description, isDelayed = true }, "sbu-field");
            description.tooltip = "Shown next to the build on the Steamworks builds page. Empty uses the folder name, or the version and build type when several depots go up.";
            description.RegisterValueChangedCallback(change =>
            {
                Context.UploadDescription = change.newValue;
                Context.InvalidatePreview();
                Context.RequestRebuild();
            });
            card.Add(description);
            card.Add(SetLiveField(preview));

            var previewOnly = WindowStyle.WithClass(new Toggle("Preview only") { tooltip = "SteamCMD checks and reports the build without sending it." }, "sbu-field");
            previewOnly.BindProperty(Serialized.FindProperty(nameof(SteamBuildConfig.PreviewUploads)));
            previewOnly.RegisterValueChangedCallback(change =>
            {
                if (change.previousValue != change.newValue)
                {
                    Context.InvalidatePreview();
                    Context.RequestRebuild();
                }
            });
            card.Add(previewOnly);

            if (preview.App != null && preview.App.AppId > 0)
            {
                card.Add(Buttons(Small("Steamworks builds page", () => Application.OpenURL(SteamworksPages.Builds(preview.App.AppId)),
                    "Where an upload shows up, and where it is set live on the default branch.")));
            }

            return card;
        }

        /// <summary>
        /// The depots of the picked build's app: the picked build, the other platforms' builds of the same release
        /// (ticked to go up with it), and the depots nothing goes to.
        /// </summary>
        private VisualElement BuildTogether(SteamUploadService.Preview preview)
        {
            List<SteamBuildInfo> companions = Context.Companions();
            SteamUploadService.AppUpload app = preview.Apps.FirstOrDefault();
            string release = $"{preview.Build.VersionDisplay} {preview.Build.BuildType}".Trim();
            VisualElement card = Card("Depots in this upload",
                companions.Count == 0
                    ? $"The other platforms' builds of {release} for this app go up with it as one Steam build; there are none."
                    : $"The other platforms' builds of {release} for this app go up with it as one Steam build. Untick one to leave it out.");

            card.Add(DepotRow(null, preview.Build, true));
            foreach (SteamBuildInfo companion in companions)
            {
                card.Add(DepotRow(companion, companion, !Context.UploadSkipped.Contains(Path.GetFullPath(companion.FullPath))));
            }

            if (app != null)
            {
                foreach (SteamUploadService.MissingDepot missing in app.MissingDepots)
                {
                    VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
                    row.EnableInClassList("sbu-model--missing", !missing.Kept);
                    var tick = WindowStyle.WithClass(new Toggle { value = false, tooltip = "No build to send to this depot." }, "sbu-model__toggle");
                    tick.SetEnabled(false);
                    row.Add(tick);
                    VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
                    text.Add(WindowStyle.WithClass(new Label($"{missing.PlatformName} · depot {missing.DepotId}"), "sbu-model__name"));
                    text.Add(WindowStyle.WithClass(new Label(MissingLine(missing, release)), "sbu-model__meta"));
                    row.Add(text);
                    VisualElement controls = WindowStyle.WithClass(new VisualElement(), "sbu-model__controls");
                    controls.Add(Small(pickerDepot == missing.DepotId ? "Close" : "Get it from Steam…", () => TogglePicker(missing),
                        "Download a version of this depot that Steam already has, and send it again with this build, so the Steam build holds every platform."));
                    row.Add(controls);
                    card.Add(row);
                    if (pickerDepot == missing.DepotId)
                    {
                        card.Add(BuildPicker(preview, missing));
                    }
                }
            }

            return card;
        }

        /// <summary>A build in the depots list: with a tick box when it is a companion that can be left out.</summary>
        private VisualElement DepotRow(SteamBuildInfo toggled, SteamBuildInfo build, bool on)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
            row.EnableInClassList("sbu-model--disabled", !on);
            var tick = WindowStyle.WithClass(new Toggle { value = on }, "sbu-model__toggle");
            tick.tooltip = toggled == null ? "The build picked always goes up." : "Send this build with the one picked.";
            if (toggled == null)
            {
                tick.RegisterValueChangedCallback(_ => tick.SetValueWithoutNotify(true));
            }
            else
            {
                tick.RegisterValueChangedCallback(change =>
                {
                    string key = Path.GetFullPath(toggled.FullPath);
                    if (change.newValue)
                    {
                        Context.UploadSkipped.Remove(key);
                    }
                    else
                    {
                        Context.UploadSkipped.Add(key);
                    }

                    Context.Preview(true);
                    Context.RequestRebuild();
                });
            }

            row.Add(tick);
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
            text.Add(WindowStyle.WithClass(new Label($"{Fallback(build.Platform, build.Manifest.Target)} · depot {build.DepotId}"), "sbu-model__name"));
            text.Add(WindowStyle.WithClass(new Label(build.FromSteam
                ? $"{build.FolderName}  ·  {build.SteamOrigin}, downloaded {build.CreatedAtDisplay}{(build.Manifest.DeleteAfterUpload ? "  ·  deleted after the upload" : string.Empty)}"
                : $"{build.FolderName}  ·  built {build.CreatedAtDisplay}"), "sbu-model__meta"));
            row.Add(text);
            return row;
        }

        private static VisualElement BuildBuild(SteamBuildInfo build)
        {
            SteamBuildManifest manifest = build.Manifest;
            VisualElement card = Card("Build", null, manifest.Development ? WindowStyle.Badge("development", Tone.Warning) : null);
            card.Add(PathLine("Folder", build.FullPath));
            card.Add(Line("Built", build.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss")));
            card.Add(Line("Profile", $"{manifest.Label} ({manifest.Suffix})"));
            card.Add(Line("Build type", Fallback(build.BuildType, "–")));
            card.Add(Line("Version", build.VersionDisplay));
            card.Add(Line("Platform", $"{Fallback(build.Platform, manifest.Target)}  ·  {manifest.Executable}"));
            card.Add(Line("Steam app", build.IsValid ? $"{manifest.AppName} {build.AppId}" : null));
            card.Add(Line("Depot", build.IsValid ? build.DepotId.ToString() : null));
            return card;
        }

        private VisualElement BuildSteam(SteamUploadService.Preview preview)
        {
            SteamCmd.Location steamCmd = preview.SteamCmdLocation;
            var rules = new SteamUploadRules(Config);
            SteamUploadService.AppUpload first = preview.Apps.FirstOrDefault();
            string branch = first == null || first.SetLive.Length == 0 ? "nothing set live"
                : first.SetLiveForThisUpload ? first.SetLive + " (this upload only)" : first.SetLive;

            VisualElement card = Card("Steam", null, WindowStyle.Badge(steamCmd.Success ? "ready" : "not ready", steamCmd.Success ? Tone.Success : Tone.Error));
            card.Add(PathLine("SteamCMD", steamCmd.Folder));
            card.Add(PathLine("Staging folder", preview.StagingFolder));
            card.Add(Line("Staging", "Made when the upload starts, deleted for good when SteamCMD is done. The upload's logs are kept with each build."));
            card.Add(Line("Account", preview.HasUsername ? preview.SteamUsername.Trim() : "not set"));
            card.Add(Line("Arguments", preview.SteamCmdArguments));
            card.Add(Line("Preview only", preview.PreviewOnly ? "yes: checked and reported, nothing sent" : "no"));
            card.Add(Line("Set live", branch));
            card.Add(Line("Left out by Steam", string.Join(", ", rules.Exclusions)));
            card.Add(Line("Skipped folders", string.Join(", ", rules.SkipMarkers)));
            return card;
        }

        private static VisualElement BuildScripts(SteamUploadService.Preview preview)
        {
            VisualElement card = Card("Scripts", "Written into the staging folder's scripts folder when the upload starts.");
            foreach (SteamUploadService.AppUpload app in preview.Apps)
            {
                card.Add(PathLine("App build", app.AppVdfPath));
                card.Add(Code(app.AppVdf));
                foreach (SteamUploadService.DepotUpload depot in app.Depots)
                {
                    card.Add(PathLine($"Depot build ({Fallback(depot.Platform, "depot")})", depot.DepotVdfPath));
                    card.Add(Code(depot.DepotVdf));
                }
            }

            return card;
        }

        private static VisualElement BuildFiles(SteamUploadService.DepotUpload depot, bool several)
        {
            string summary = depot.Root == null
                ? "The build folder could not be scanned."
                : $"{depot.UploadFileCount} files in {depot.UploadDirectoryCount} folders, {ByteSize.Format(depot.UploadBytes)}. {ByteSize.UnitNote}";
            string title = several ? $"Files that go up: {Fallback(depot.Platform, "depot")} · depot {depot.DepotId}" : "Files that go up";
            VisualElement card = Card(title, summary);

            foreach (string warning in depot.Warnings.Take(ShownWarnings))
            {
                card.Add(WindowStyle.Callout(Tone.Warning, "Not read", warning));
            }

            if (depot.Warnings.Count > ShownWarnings)
            {
                card.Add(WindowStyle.CardMeta($"+ {depot.Warnings.Count - ShownWarnings} more the scan could not read"));
            }

            var leftOut = new Foldout { text = $"Left out: {depot.LeftOutFileCount} files, {ByteSize.Format(depot.LeftOutBytes)}", value = false };
            if (depot.LeftOut.Count == 0)
            {
                leftOut.Add(WindowStyle.CardMeta("Nothing is left out."));
            }

            foreach (SteamUploadService.LeftOut entry in depot.LeftOut)
            {
                string how = entry.Copied ? "copied, skipped by Steam" : "not copied";
                leftOut.Add(SizeLine($"{entry.RelativePath}  ({entry.Reason}, {how})", $"{entry.FileCount} files, {ByteSize.Format(entry.Bytes)}"));
            }

            card.Add(leftOut);
            if (depot.Root != null)
            {
                VisualElement tree = WindowStyle.WithClass(new VisualElement(), "sbu-tree");
                AddChildren(tree, depot.Root, !several && depot.UploadFileCount <= OpenedFolderLimit);
                card.Add(tree);
            }

            return card;
        }

        /// <summary>A folder's children as foldouts; a closed folder's children are only made when it is first opened.</summary>
        private static void AddChildren(VisualElement parent, SteamUploadService.ContentNode node, bool openFolders)
        {
            foreach (SteamUploadService.ContentNode child in node.Children)
            {
                if (!child.IsDirectory)
                {
                    VisualElement file = WindowStyle.WithClass(new VisualElement(), "sbu-tree__file");
                    file.Add(WindowStyle.WithClass(new Label(child.Name), "sbu-tree__name"));
                    file.Add(WindowStyle.WithClass(new Label(ByteSize.Format(child.Bytes)), "sbu-tree__size"));
                    parent.Add(file);
                    continue;
                }

                var folder = new Foldout { text = $"{child.Name}   ({child.FileCount} files, {ByteSize.Format(child.Bytes)})", value = false };
                bool filled = false;
                void Fill()
                {
                    if (!filled)
                    {
                        filled = true;
                        AddChildren(folder, child, false);
                    }
                }

                folder.RegisterValueChangedCallback(change =>
                {
                    if (change.target == folder && change.newValue)
                    {
                        Fill();
                    }
                });
                if (openFolders)
                {
                    Fill();
                    folder.SetValueWithoutNotify(true);
                }

                parent.Add(folder);
            }
        }

        private static TextField Code(string text)
        {
            return WindowStyle.WithClass(new TextField { multiline = true, isReadOnly = true, value = text ?? string.Empty }, "sbu-code");
        }

        private void LeaveOutSteamAppId()
        {
            SerializedProperty exclusions = Serialized.FindProperty(nameof(SteamBuildConfig.DepotFileExclusions));
            exclusions.arraySize++;
            exclusions.GetArrayElementAtIndex(exclusions.arraySize - 1).stringValue = "steam_appid.txt";
            Serialized.ApplyModifiedProperties();
            Context.Preview(true);
            Context.Report("steam_appid.txt is now left out of uploads; it stays in the build folders", Tone.Success);
            Context.RequestRebuild();
        }

        private void Upload(SteamUploadService.Preview preview)
        {
            // Asked only when the upload itself sets a branch live that lacks the depot, or may lack it. A depot Steam
            // keeps needs no question, and neither does an upload that sets nothing live: Steamworks shows its own
            // preview when a person sets that one live.
            List<SteamUploadService.MissingDepot> missing = preview.AtRiskDepots.ToList();
            if (missing.Count > 0 && !Config.PreviewUploads && !EditorUtility.DisplayDialog("Upload without every platform?",
                    string.Join("\n\n", missing.Select(each => each.Warning)), "Upload anyway", "Cancel"))
            {
                Context.Report("Upload not started", Tone.Info);
                return;
            }

            bool uploaded = SteamUploadService.TryUpload(preview.Builds.ToList(), Config, Context.UploadDescription, out string message, setLive: Context.UploadSetLive());
            Context.Report(message, uploaded ? Tone.Success : Tone.Error);
            Context.RequestRebuild();
        }
    }
}
