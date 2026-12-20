using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The builds in the output folder, newest or highest version first: each can be revealed, measured,
    /// uploaded or deleted. A folder counts as a build when the batch wrote its manifest into it. Below them,
    /// folded away, the deleted builds whose report was kept.
    /// </summary>
    internal sealed class BuildsTab : BuildForSteamTab
    {
        private static readonly List<string> SortChoices = new() { "Newest first", "Highest version" };
        private const string KeptOpenKey = "SteamBuildUploader.KeptReportsOpen";

        private VisualElement list;
        private VisualElement keptList;

        public BuildsTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Builds";

        public override string Badge => Context.Builds.Count > 0 ? Context.Builds.Count.ToString() : null;

        public override void Build(VisualElement page)
        {
            string root = Config.ResolvedOutputRoot;
            SteamCmd.Location steamCmd = SteamCmd.Find();

            VisualElement card = WindowStyle.Card();
            DropdownField sort = WindowStyle.WithClass(new DropdownField(SortChoices, (int)Context.Sort), "sbu-dropdown");
            sort.RegisterValueChangedCallback(change =>
            {
                Context.Sort = (SteamBuildInfo.SortMode)SortChoices.IndexOf(change.newValue);
                Context.RefreshBuilds();
                Context.RequestRebuild();
            });

            card.Add(CardHead("Completed builds", $"{Context.Builds.Count} in {(root.Length == 0 ? "no output folder" : root)}",
                sort,
                Small("Refresh", () =>
                {
                    Context.RefreshBuilds();
                    Context.RequestRebuild();
                }),
                Small("Open folder", () => EditorUtility.RevealInFinder(root)),
                SteamworksBuildsButton()));

            if (root.Length == 0)
            {
                card.Add(WindowStyle.Callout(Tone.Info, "No output folder", "Set one on the Build tab to list the builds in it."));
            }
            else if (!steamCmd.Success)
            {
                card.Add(WindowStyle.Callout(Tone.Warning, "Uploads are off", steamCmd.Message, "Set SteamCMD up on the Settings tab."));
            }

            list = new VisualElement();
            if (Context.Builds.Count == 0)
            {
                list.Add(WindowStyle.CardMeta("No builds yet. A build made from the Build tab shows up here."));
            }

            foreach (SteamBuildInfo build in Context.Builds)
            {
                list.Add(BuildRow(build, steamCmd.Success));
            }

            card.Add(list);
            page.Add(card);
            if (Context.KeptReports.Count > 0)
            {
                page.Add(KeptReportsCard());
            }
        }

        public override void Refresh()
        {
            list?.SetEnabled(!SteamBuildRunner.IsRunning);
            keptList?.SetEnabled(!SteamBuildRunner.IsRunning);
        }

        /// <summary>
        /// Opens the app's Builds page on Steamworks, where uploads are listed and set live. With more than one app
        /// (a demo, a playtest) it asks which.
        /// </summary>
        private Button SteamworksBuildsButton()
        {
            List<SteamApp> apps = Config.Apps.Where(app => app != null && app.AppId > 0).ToList();
            Button button = null;
            button = Small(apps.Count > 1 ? "Steamworks builds ▾" : "Steamworks builds", () =>
                {
                    if (apps.Count == 1)
                    {
                        Application.OpenURL(SteamworksPages.Builds(apps[0].AppId));
                        return;
                    }

                    var menu = new GenericMenu();
                    foreach (SteamApp app in apps)
                    {
                        uint id = app.AppId;
                        menu.AddItem(new GUIContent($"{app.Name.Replace('/', '∕')}  ({id})"), false, () => Application.OpenURL(SteamworksPages.Builds(id)));
                    }

                    menu.DropDown(button.worldBound);
                },
                apps.Count == 0
                    ? "Type the App ID on the Settings tab first."
                    : "Opens the Builds page on Steamworks: every upload, and setting one live on a branch.");
            button.SetEnabled(apps.Count > 0);
            return button;
        }

        /// <summary>The deleted builds whose report was kept, in a list that folds away.</summary>
        private VisualElement KeptReportsCard()
        {
            long bytes = 0;
            foreach (SteamBuildInfo kept in Context.KeptReports)
            {
                string path = BuildSizeReport.ReportPath(kept.FullPath);
                bytes += File.Exists(path) ? new FileInfo(path).Length : 0;
            }

            VisualElement card = WindowStyle.Card();
            var foldout = new Foldout
            {
                text = $"Kept reports  ({Context.KeptReports.Count}, {ByteSize.Format(bytes)})",
                value = SessionState.GetBool(KeptOpenKey, false)
            };
            foldout.AddToClassList("sbu-kept");
            foldout.RegisterValueChangedCallback(change =>
            {
                if (change.target == foldout)
                {
                    SessionState.SetBool(KeptOpenKey, change.newValue);
                }
            });

            foldout.Add(WindowStyle.CardMeta("Builds deleted with Delete, keep report. Only their size report is left, to compare other builds with on the Reports tab."));
            keptList = new VisualElement();
            foreach (SteamBuildInfo kept in Context.KeptReports)
            {
                keptList.Add(KeptRow(kept));
            }

            foldout.Add(keptList);
            card.Add(foldout);
            return card;
        }

        private VisualElement KeptRow(SteamBuildInfo build)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
            text.Add(WindowStyle.WithClass(new Label(build.FolderName), "sbu-model__name"));

            SteamBuildManifest manifest = build.Manifest;
            string uploaded = BuildSizeReport.SummaryValue(build.FullPath, "Upload size");
            string reportPath = BuildSizeReport.ReportPath(build.FullPath);
            string report = File.Exists(reportPath) ? ByteSize.Format(new FileInfo(reportPath).Length) : "missing";
            text.Add(WindowStyle.WithClass(new Label(
                    $"built {build.CreatedAtDisplay}  ·  {manifest.Label} ({manifest.Suffix})  ·  {build.VersionDisplay}" +
                    (uploaded.Length > 0 ? $"  ·  was {uploaded}" : string.Empty) +
                    (manifest.ReportKeptAt.Length > 0 ? $"  ·  deleted {build.ReportKeptAtDisplay}" : string.Empty) +
                    $"  ·  report {report}"),
                "sbu-model__meta"));

            if (Context.Selected != null && Context.Selected.FullPath == build.FullPath)
            {
                VisualElement badges = WindowStyle.WithClass(new VisualElement(), "sbu-model__badges");
                badges.Add(WindowStyle.Badge("picked", Tone.Info, "Shown on the Reports tab."));
                text.Add(badges);
            }

            row.Add(text);
            VisualElement controls = WindowStyle.WithClass(new VisualElement(), "sbu-model__controls");
            controls.Add(Small("Show", () => Reveal(build)));
            controls.Add(Small("Report", () =>
            {
                Context.Select(build);
                Context.Open("Report");
            }, "What the build weighed. Compare, on the Reports tab, puts it beside another build."));
            controls.Add(Small("Delete…", () => Delete(build)));
            row.Add(controls);
            return row;
        }

        private void Delete(SteamBuildInfo build)
        {
            if (SteamUploadService.TryDelete(build, out string message, rules: new SteamUploadRules(Config)))
            {
                if (Context.Selected?.FullPath == build.FullPath)
                {
                    Context.Select(null);
                }

                Context.RefreshBuilds();
                Context.Report(message, Tone.Success);
                Context.RequestRebuild();
            }
            else if (message.Length > 0)
            {
                Context.Report(message, Tone.Error);
            }
        }

        private VisualElement BuildRow(SteamBuildInfo build, bool canUpload)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
            text.Add(WindowStyle.WithClass(new Label(build.FolderName), "sbu-model__name"));

            SteamBuildManifest manifest = build.Manifest;
            string app = build.IsValid ? $"app {build.AppId} · depot {build.DepotId}" : "no app";
            string type = build.BuildType.Length > 0 ? $"  ·  {build.BuildType}" : string.Empty;
            string goesWith = string.IsNullOrEmpty(manifest.PairVersion) ? string.Empty : $"  ·  goes up with v{manifest.PairVersion} {manifest.PairBuildType}".TrimEnd();
            text.Add(WindowStyle.WithClass(new Label(build.FromSteam
                    ? $"downloaded {build.CreatedAtDisplay}  ·  {build.SteamOrigin}{goesWith}  ·  {app}  ·  {Fallback(build.Platform, manifest.Target)}"
                    : $"{build.CreatedAtDisplay}  ·  {manifest.Label} ({manifest.Suffix}){type}  ·  {build.VersionDisplay}  ·  {app}  ·  {Fallback(build.Platform, manifest.Target)}"),
                "sbu-model__meta"));

            VisualElement badges = WindowStyle.WithClass(new VisualElement(), "sbu-model__badges");
            if (build.FromSteam)
            {
                badges.Add(WindowStyle.Badge(manifest.DeleteAfterUpload ? "from Steam · deleted after upload" : "from Steam", Tone.Info,
                    "A depot version downloaded from Steam, not a build made here. It goes up again, unchanged, with another platform's build so the Steam build holds every platform."));
            }

            if (!build.IsValid)
            {
                badges.Add(WindowStyle.Badge("cannot upload", Tone.Error, build.ValidationMessage));
            }

            if (Context.Selected != null && Context.Selected.FullPath == build.FullPath)
            {
                badges.Add(WindowStyle.Badge("picked", Tone.Info, "Shown on the Upload and Reports tabs."));
            }

            if (badges.childCount > 0)
            {
                text.Add(badges);
            }

            row.Add(text);

            VisualElement controls = WindowStyle.WithClass(new VisualElement(), "sbu-model__controls");
            controls.Add(Small("Show", () => Reveal(build)));
            controls.Add(Small("Report", () =>
            {
                Context.Select(build);
                Context.Open("Report");
            }, "What the build weighs: its files, player data and source assets."));

            Button upload = Small("Upload…", () =>
            {
                Context.Select(build);
                Context.Open("Upload");
            }, "Review what goes to Steam, then upload.");
            upload.SetEnabled(build.IsValid && canUpload);
            controls.Add(upload);

            controls.Add(Small("Delete…", () => Delete(build), "Delete the build, or all of it but its size report."));
            row.Add(controls);
            return row;
        }

        private void Reveal(SteamBuildInfo build)
        {
            if (Directory.Exists(build.FullPath))
            {
                EditorUtility.RevealInFinder(build.FullPath);
            }
            else
            {
                Context.Report("The folder is gone: " + build.FullPath, Tone.Warning);
            }
        }
    }
}
