using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The Upload tab's way out of a Steam build that would miss a platform: pick a version of the missing depot
    /// that Steam already holds, download it, and send it again with the build picked.
    /// </summary>
    internal sealed partial class UploadTab
    {
        /// <summary>The missing depot whose list of Steam versions is open; 0 when none is.</summary>
        private uint pickerDepot;

        /// <summary>The version ticked in the list, by manifest ID.</summary>
        private string pickedManifest = string.Empty;

        /// <summary>A manifest ID typed in instead of ticking one.</summary>
        private string pastedManifest = string.Empty;

        private bool deleteAfterUpload;
        private Label downloadProgress;

        public override void Refresh()
        {
            if (downloadProgress != null && SteamDepotDownload.LastResult is { State: DepotDownloadState.Downloading } now)
            {
                downloadProgress.text = string.IsNullOrEmpty(now.Progress) ? "SteamCMD is starting." : now.Progress;
            }
        }

        /// <summary>
        /// The branch this upload is set live on, typed here for this upload alone: it starts as the app's own and
        /// never changes the config.
        /// </summary>
        private VisualElement SetLiveField(SteamUploadService.Preview preview)
        {
            SteamUploadService.AppUpload app = preview.Apps.FirstOrDefault();
            string own = preview.App?.SetLiveBranch?.Trim() ?? string.Empty;
            string now = Context.UploadBranch ?? app?.SetLive ?? own;
            VisualElement holder = new VisualElement();
            var field = WindowStyle.WithClass(new TextField("Set live on") { value = now, isDelayed = true }, "sbu-field");
            field.tooltip = "The beta branch this upload goes live on once it has gone up. For this upload only: the app's own branch on the Settings tab is not changed. " +
                            "Empty sets nothing live. Steam only lets the default branch be set live on the Steamworks site.";
            field.RegisterValueChangedCallback(change =>
            {
                string typed = (change.newValue ?? string.Empty).Trim();
                Context.UploadBranch = typed == own ? null : typed;
                Context.InvalidatePreview();
                Context.RequestRebuild();
            });
            holder.Add(field);

            string ownText = own.Length > 0 ? $"\"{own}\"" : "none";
            string problem = SteamBuildConfig.BranchProblem(now);
            holder.Add(WindowStyle.CardMeta(problem.Length > 0 ? problem
                : Context.UploadBranch != null
                ? $"For this upload only; the app's own branch on the Settings tab stays {ownText}. " + (now.Length > 0
                    ? $"Steam sets the build live on {now} and keeps the depots {now} has that this upload lacks."
                    : "Nothing is set live: the build waits on the Steamworks Builds page.")
                : now.Length > 0
                    ? $"The app's own branch. Steam sets the build live on {now} and keeps the depots {now} has that this upload lacks. Type another branch to change it for this upload only."
                    : "Empty: the upload sets nothing live; you set it live on the Steamworks Builds page. Type a beta branch to have that done with the upload. Either way Steam keeps the depots that branch has and this upload lacks."));
            return holder;
        }

        /// <summary>One line on a missing depot for the depots list.</summary>
        private static string MissingLine(SteamUploadService.MissingDepot missing, string release)
        {
            switch (missing.Outcome)
            {
                case SteamUploadService.MissingOutcome.Kept:
                    return $"No build of {release} for it: Steam keeps the version {missing.Branch} has now";
                case SteamUploadService.MissingOutcome.Lost:
                    return $"No build of {release} for it, and {missing.Branch} has none either: {missing.PlatformName} players on {missing.Branch} would get no files";
                case SteamUploadService.MissingOutcome.Unknown:
                    return $"No build of {release} for it: kept only if {missing.Branch}'s build holds it, which the tool cannot see";
                default:
                    return $"No build of {release} for it: kept when this is set live on a branch whose build has it";
            }
        }

        private VisualElement MissingCallout(SteamUploadService.MissingDepot missing)
        {
            string name = missing.PlatformName;
            Button fromSteam = Small(pickerDepot == missing.DepotId ? "Close the list" : "Get it from Steam…", () => TogglePicker(missing),
                "Lists the versions of this depot on Steam, downloads the one you pick and sends it with this build as one Steam build.");
            Button builds = Small("Steamworks builds page", () => Application.OpenURL(SteamworksPages.Builds(missing.AppId)),
                "Every build of the app, and which one each branch has.");
            SteamDepotListing listing = SteamDepotVersions.Get(missing.AppId);
            bool canAsk = listing.State is SteamDepotListing.ListingState.None or SteamDepotListing.ListingState.Failed;
            Button ask = Small(listing.State == SteamDepotListing.ListingState.Fetching ? "Asking Steam…" : "Ask Steam", () =>
            {
                AskSteam(missing.AppId);
                Context.RequestRebuild();
            }, "Asks Steam which build each branch has now, with the saved login. Takes 10 to 60 seconds.");
            ask.SetEnabled(canAsk);

            VisualElement callout;
            switch (missing.Outcome)
            {
                case SteamUploadService.MissingOutcome.Kept:
                    callout = WindowStyle.Callout(Tone.Info, $"Steam keeps {name} from {missing.Branch}", missing.Warning, missing.Advice);
                    break;
                case SteamUploadService.MissingOutcome.Lost:
                    callout = WindowStyle.Callout(Tone.Warning, $"{name} players on {missing.Branch} would get no files", missing.Warning, missing.Advice);
                    callout.Add(Buttons(fromSteam, builds));
                    break;
                case SteamUploadService.MissingOutcome.Unknown:
                    callout = WindowStyle.Callout(Tone.Warning, $"{name}: kept only if {missing.Branch} has it", missing.Warning, missing.Advice);
                    callout.Add(canAsk || listing.State == SteamDepotListing.ListingState.Fetching ? Buttons(ask, builds, fromSteam) : Buttons(builds, fromSteam));
                    break;
                default:
                    callout = WindowStyle.Callout(Tone.Info, $"{name} is not in this upload", missing.Warning, missing.Advice);
                    var buttons = new List<Button>();
                    foreach (string branch in listing.Branches.Where(branch => !SteamBuildConfig.IsDefaultBranch(branch) &&
                                 SteamDepotVersions.Holds(missing.AppId, branch, missing.DepotId, out _) == BranchDepot.Held).Take(3))
                    {
                        buttons.Add(Small($"Set live on {branch}: keeps {name}", () =>
                        {
                            Context.UploadBranch = branch;
                            Context.InvalidatePreview();
                            Context.RequestRebuild();
                        }, $"Sets this upload live on {branch}, for this upload only. Steam keeps the {name} depot {branch} has now."));
                    }

                    if (canAsk || listing.State == SteamDepotListing.ListingState.Fetching)
                    {
                        buttons.Add(ask);
                    }

                    buttons.Add(fromSteam);
                    callout.Add(Buttons(buttons.ToArray()));
                    break;
            }

            return callout;
        }

        private void TogglePicker(SteamUploadService.MissingDepot missing)
        {
            pickerDepot = pickerDepot == missing.DepotId ? 0 : missing.DepotId;
            pickedManifest = string.Empty;
            pastedManifest = string.Empty;
            if (pickerDepot != 0 && SteamDepotVersions.Get(missing.AppId).State == SteamDepotListing.ListingState.None)
            {
                AskSteam(missing.AppId);
            }

            Context.RequestRebuild();
        }

        private void AskSteam(uint appId)
        {
            if (!SteamDepotVersions.Refresh(appId, out string message))
            {
                Context.Report(message, Tone.Error);
            }
        }

        /// <summary>The versions of a missing depot on Steam, to pick one and download it.</summary>
        private VisualElement BuildPicker(SteamUploadService.Preview preview, SteamUploadService.MissingDepot missing)
        {
            downloadProgress = null;
            VisualElement panel = WindowStyle.WithClass(new VisualElement(), "sbu-picker");
            if (SteamDepotDownload.IsDownloading)
            {
                DepotDownloadResult now = SteamDepotDownload.LastResult;
                panel.Add(WindowStyle.Callout(Tone.Info, "Downloading from Steam", now?.Message ?? "SteamCMD is downloading in its own window."));
                panel.Add(Line("SteamCMD", out downloadProgress, string.IsNullOrEmpty(now?.Progress) ? "SteamCMD is starting." : now.Progress));
                panel.Add(Buttons(Small("Cancel the download", () =>
                {
                    bool cancelled = SteamDepotDownload.Cancel(out string message);
                    Context.Report(message, cancelled ? Tone.Info : Tone.Error);
                    Context.RequestRebuild();
                }, "Ends SteamCMD. What it had fetched stays in its folder, so the same download picks up from there.")));
                return panel;
            }

            SteamDepotListing listing = SteamDepotVersions.Get(missing.AppId);
            List<SteamDepotVersion> versions = listing.Of(missing.DepotId).ToList();
            panel.Add(WindowStyle.CardMeta(
                $"Versions of depot {missing.DepotId} ({missing.PlatformName}) that Steam holds. The one you pick is downloaded with SteamCMD and goes up again, unchanged, " +
                "with this build: Steam already has its files, so that adds next to nothing to the upload."));

            if (listing.State == SteamDepotListing.ListingState.Fetching)
            {
                panel.Add(WindowStyle.Callout(Tone.Info, "Asking Steam", listing.Message));
            }
            else if (listing.State == SteamDepotListing.ListingState.Failed)
            {
                panel.Add(WindowStyle.Callout(Tone.Error, "Steam did not answer", listing.Message, "A manifest ID from the Steamworks Builds page still works below."));
            }
            else if (listing.State == SteamDepotListing.ListingState.Ready && versions.Count == 0)
            {
                panel.Add(WindowStyle.Callout(Tone.Info, "Nothing listed for this depot",
                    $"No branch of app {missing.AppId} holds depot {missing.DepotId} yet. If an older Steam build has it, paste that depot's manifest ID from the Steamworks Builds page below."));
            }

            foreach (SteamDepotVersion version in versions)
            {
                panel.Add(VersionRow(version));
            }

            var pasted = WindowStyle.WithClass(new TextField("Or a manifest ID") { value = pastedManifest, isDelayed = true }, "sbu-field");
            pasted.tooltip = "The depot's manifest ID from the Steamworks Builds page: open a build there, and copy the number next to this depot.";
            pasted.RegisterValueChangedCallback(change =>
            {
                pastedManifest = (change.newValue ?? string.Empty).Trim();
                if (pastedManifest.Length > 0)
                {
                    pickedManifest = string.Empty;
                }

                Context.RequestRebuild();
            });
            panel.Add(pasted);
            if (pastedManifest.Length > 0 && !SteamDepotVersions.IsId(pastedManifest))
            {
                panel.Add(WindowStyle.Callout(Tone.Warning, "Not a manifest ID", "A manifest ID is digits only, such as 1234567890123456789."));
            }

            var delete = WindowStyle.WithClass(new Toggle("Delete it after the upload") { value = deleteAfterUpload }, "sbu-field");
            delete.tooltip = "On: the downloaded folder is deleted once the upload has gone up. Off: it stays in the builds folder, and the next download of the same version is instant.";
            delete.RegisterValueChangedCallback(change => deleteAfterUpload = change.newValue);
            panel.Add(delete);

            string manifest = pickedManifest.Length > 0 ? pickedManifest : pastedManifest;
            SteamDepotVersion picked = versions.Find(version => version.ManifestId == manifest);
            Button download = WindowStyle.Button(picked != null && picked.Bytes > 0 ? $"Download ({ByteSize.FormatDecimal(picked.Bytes)} on disk)" : "Download",
                () => StartDownload(preview, missing, manifest, picked), primary: true);
            download.SetEnabled(SteamDepotVersions.IsId(manifest));
            download.tooltip = "Opens SteamCMD in its own window to download this depot version with the saved login.";
            panel.Add(Buttons(
                download,
                Small(listing.State == SteamDepotListing.ListingState.Fetching ? "Asking…" : "Ask Steam again", () =>
                {
                    AskSteam(missing.AppId);
                    Context.RequestRebuild();
                }, "Asks Steam again which builds its branches hold."),
                Small("Steamworks builds page", () => Application.OpenURL(SteamworksPages.Builds(missing.AppId)),
                    "Every build of the app, with each depot's manifest ID.")));

            // What the list holds: Steam's own words when a history source answered, otherwise how to get more.
            ISteamBuildHistory history = SteamDepotVersions.History;
            string footer = history != null && !history.IsReady(out _)
                ? "Listed: the build each branch holds now. For the app's last 10 builds too, save a Steamworks Web API key under Settings > Steam build history (optional)."
                : listing.State == SteamDepotListing.ListingState.Ready ? "Listed: " + listing.Message : string.Empty;
            if (footer.Length > 0)
            {
                panel.Add(WindowStyle.CardMeta(footer));
            }

            return panel;
        }

        private VisualElement VersionRow(SteamDepotVersion version)
        {
            bool on = pickedManifest == version.ManifestId;
            SteamBuildInfo have = SteamDepotDownload.FindDownloaded(Config, version.AppId, version.DepotId, version.ManifestId, Context.Builds);
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-model");
            row.AddToClassList("sbu-model--version");
            var tick = WindowStyle.WithClass(new Toggle { value = on, tooltip = "Download this version." }, "sbu-model__toggle");
            tick.RegisterValueChangedCallback(change =>
            {
                pickedManifest = change.newValue ? version.ManifestId : string.Empty;
                if (change.newValue)
                {
                    pastedManifest = string.Empty;
                }

                Context.RequestRebuild();
            });
            row.Add(tick);

            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-model__text");
            string where = version.Branches.Count > 0 ? "Live on " + version.BranchesText : "Not live on a branch";
            text.Add(WindowStyle.WithClass(new Label(version.BuildId.Length > 0 ? $"{where}  ·  Steam build {version.BuildId}" : where), "sbu-model__name"));
            var facts = new List<string>();
            if (version.Description.Length > 0)
            {
                facts.Add(version.Description);
            }

            if (version.AtDisplay.Length > 0)
            {
                facts.Add(version.AtDisplay);
            }

            if (version.Bytes > 0)
            {
                facts.Add(version.DownloadBytes > 0
                    ? $"{ByteSize.FormatDecimal(version.Bytes)} on disk, {ByteSize.FormatDecimal(version.DownloadBytes)} to download"
                    : $"{ByteSize.FormatDecimal(version.Bytes)} on disk");
            }

            facts.Add("manifest " + version.ManifestId);
            if (have != null)
            {
                facts.Add("already downloaded: " + have.FolderName);
            }

            Label meta = WindowStyle.WithClass(new Label(string.Join("  ·  ", facts)), "sbu-model__meta");
            Selectable(meta);
            text.Add(meta);
            row.Add(text);
            return row;
        }

        private void StartDownload(SteamUploadService.Preview preview, SteamUploadService.MissingDepot missing, string manifest, SteamDepotVersion picked)
        {
            SteamBuildInfo build = preview.Build;
            var request = new DepotDownloadRequest
            {
                AppId = missing.AppId,
                DepotId = missing.DepotId,
                ManifestId = manifest,
                BuildId = picked?.BuildId ?? string.Empty,
                Branch = picked == null ? string.Empty : string.Join(", ", picked.Branches),
                Description = picked?.Description ?? string.Empty,
                Bytes = picked?.Bytes ?? 0,
                PairVersion = build.FromSteam ? build.Manifest.PairVersion : build.Version,
                PairBuildType = build.FromSteam ? build.Manifest.PairBuildType : build.BuildType,
                DeleteAfterUpload = deleteAfterUpload
            };

            bool end = false;
            SteamCmd.Location steamCmd = SteamCmd.Find();
            if (steamCmd.Success && SteamCmd.IsRunning(steamCmd.SteamCmdPath) && !SteamUploadWatcher.IsWatching && !SteamDepotVersions.IsFetching)
            {
                if (!EditorUtility.DisplayDialog("Download from Steam",
                        "SteamCMD is already running, most likely an earlier login or download that is still going or got stuck.\n\nEnd it and download?",
                        "End it and download", "Cancel"))
                {
                    return;
                }

                end = true;
            }

            bool started = SteamDepotDownload.Start(Config, request, out string message, end);
            Context.Report(message, started ? Tone.Success : Tone.Error);
            if (started)
            {
                pickedManifest = string.Empty;
                pastedManifest = string.Empty;
                if (!SteamDepotDownload.IsDownloading)
                {
                    // It was here already: nothing to wait for.
                    pickerDepot = 0;
                    Context.RefreshBuilds();
                }
            }

            Context.RequestRebuild();
        }
    }
}
