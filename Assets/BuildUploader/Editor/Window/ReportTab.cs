using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The Reports tab: one build's size, or two builds compared, switched at the top of the page. One build,
    /// picked at the top: a summary first (what it uploads, its key numbers, and what it is made of), then the
    /// details (its largest files, player data, source assets and what is left out). Two builds are drawn by
    /// <see cref="CompareTab"/>. Open("Report") shows one build, Open("Compare") the comparison.
    /// </summary>
    internal sealed class ReportTab : BuildForSteamTab
    {
        private const int ListedFiles = 15;
        private const int ListedAssets = 40;
        private const string ComparingKey = "SteamBuildUploader.ReportsCompare";

        private readonly CompareTab compare;
        private string filter = string.Empty;

        public ReportTab(BuildForSteamContext context) : base(context)
        {
            compare = new CompareTab(context);
        }

        public override string Title => "Reports";

        /// <summary>Whether the page compares two builds rather than showing one; kept for the editor session.</summary>
        private static bool Comparing
        {
            get => SessionState.GetBool(ComparingKey, false);
            set => SessionState.SetBool(ComparingKey, value);
        }

        public override bool Opens(string title)
        {
            switch (title)
            {
                case "Report":
                    Comparing = false;
                    return true;
                case "Compare":
                    Comparing = true;
                    return true;
                default:
                    return title == Title;
            }
        }

        public override void Build(VisualElement page)
        {
            if (!Context.Listed.Any())
            {
                page.Add(WindowStyle.Callout(Tone.Info, "No builds yet", "A build made from the Build tab gets a size report, shown here. Two builds can be compared."));
                page.Add(Buttons(WindowStyle.Button("Go to Build", () => Context.Open("Build"))));
                return;
            }

            page.Add(Switch());
            if (Comparing)
            {
                compare.Build(page);
                return;
            }

            BuildOne(page);
        }

        public override void Refresh()
        {
            if (Comparing)
            {
                compare.Refresh();
            }
        }

        /// <summary>One build or two: the two halves of the page, side by side at its top.</summary>
        private VisualElement Switch()
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-segments");
            row.Add(Segment("One build", "One build's size: what it uploads and what takes the space.", false));
            row.Add(Segment("Compare two", "Two builds side by side: which is bigger, and what grew, shrank, came or went.", true));
            return row;
        }

        private Button Segment(string text, string tooltip, bool comparing)
        {
            Button button = WindowStyle.WithClass(new Button(() =>
            {
                if (Comparing != comparing)
                {
                    Comparing = comparing;
                    Context.RequestRebuild();
                }
            }) { text = text, tooltip = tooltip }, "sbu-segment");
            button.EnableInClassList("sbu-segment--active", Comparing == comparing);
            return button;
        }

        private void BuildOne(VisualElement page)
        {
            if (Context.Selected == null)
            {
                Context.Select(Context.Listed.First());
            }

            SteamBuildInfo build = Context.Selected;
            page.Add(Picker(build));
            Context.LoadReports();
            BuildSizeReportData report = Context.SizeReport;

            page.Add(Summary(build, report));
            if (!report.HasPackedAssets)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "Folder sizes only",
                    "Source-asset sizes come from Unity's build report, which is saved with builds made by the batch."));
            }

            page.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(LargestFiles(report));
            right.Add(report.Packs.Count > 0 ? PlayerData(report) : GroupsCard(report));
            if (report.HasPackedAssets)
            {
                page.Add(SourceAssets(report));
            }

            if (report.Excluded.Count > 0)
            {
                VisualElement excluded = Card("Not uploaded", $"{report.Excluded.Count} files, {ByteSize.Format(report.ExcludedBytes)}: left out by What ships on the Settings tab.");
                foreach (BuildSizeReportEntry entry in report.Excluded.Take(15))
                {
                    excluded.Add(SizeLine(entry.Reason.Length > 0 ? $"{entry.Path}  ({entry.Reason})" : entry.Path, ByteSize.Format(entry.Bytes)));
                }

                if (report.Excluded.Count > 15)
                {
                    excluded.Add(WindowStyle.CardMeta($"+ {report.Excluded.Count - 15} more in the report file"));
                }

                page.Add(excluded);
            }
        }

        /// <summary>Which build the page shows, and what can be done with it.</summary>
        private VisualElement Picker(SteamBuildInfo build)
        {
            VisualElement bar = ActionBar();
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-picker");
            row.Add(WindowStyle.WithClass(new Label("Build"), "sbu-picker__label"));
            DropdownField picker = BuildPicker(build.FullPath, picked =>
            {
                Context.Select(picked);
                Context.RequestRebuild();
            });
            picker.tooltip = "The build this page shows: the builds, then the kept reports of deleted builds.";
            row.Add(picker);
            bar.Add(row);

            bar.Add(Buttons(
                WindowStyle.Button("Compare with the build before it", () => Context.CompareWithPrevious(build), primary: true),
                Small("Open report file", () => EditorUtility.RevealInFinder(BuildSizeReport.ReportPath(build.FullPath))),
                Small("Reload", () =>
                {
                    Context.LoadReports(true);
                    Context.RequestRebuild();
                })));
            return bar;
        }

        /// <summary>The build at a glance: what it uploads in large type, its key numbers in tiles, and what it is made of.</summary>
        private static VisualElement Summary(SteamBuildInfo build, BuildSizeReportData report)
        {
            VisualElement card = WindowStyle.WithClass(WindowStyle.Card(), "sbu-hero");
            VisualElement top = WindowStyle.WithClass(new VisualElement(), "sbu-hero__top");
            VisualElement identity = WindowStyle.WithClass(new VisualElement(), "sbu-hero__identity");
            identity.Add(WindowStyle.WithClass(new Label(build.FolderName), "sbu-hero__name"));
            identity.Add(Tags(build));
            top.Add(identity);

            VisualElement figure = WindowStyle.WithClass(new VisualElement(), "sbu-hero__figure");
            figure.Add(WindowStyle.WithClass(new Label(ByteSize.FormatBinary(report.UploadBytes)), "sbu-hero__big"));
            figure.Add(WindowStyle.WithClass(new Label($"uploaded  ·  {ByteSize.FormatDecimal(report.UploadBytes)} as Steam counts it"), "sbu-hero__sub"));
            top.Add(figure);
            card.Add(top);

            VisualElement tiles = WindowStyle.WithClass(new VisualElement(), "sbu-tiles");
            tiles.Add(Tile("Files uploaded", SizeVisuals.Count(report.Files.Count), null));
            tiles.Add(Tile("Left out", ByteSize.FormatBinary(report.ExcludedBytes), $"{report.Excluded.Count} files never uploaded"));
            if (report.Packs.Count > 0)
            {
                long packs = BuildSizeCompare.Total(report.Packs);
                tiles.Add(Tile("Player data", ByteSize.FormatBinary(packs), SizeVisuals.Percent(packs, report.UploadBytes) + " of the upload"));
            }

            tiles.Add(Tile("Source assets", report.HasPackedAssets ? SizeVisuals.Count(report.Packed.Count) : "–", report.HasPackedAssets ? "packed into the build" : "not saved"));
            string time = SummaryLine(report, "Build time");
            if (time.Length > 0)
            {
                tiles.Add(Tile("Build time", time, null));
            }

            card.Add(tiles);

            List<SizeCategory> groups = BuildSizeCategories.ByFileGroup(report.Files);
            card.Add(SizeVisuals.Section("What the upload is made of"));
            card.Add(SizeVisuals.StackedBar(groups, report.UploadBytes));
            card.Add(SizeVisuals.Legend(groups, report.UploadBytes, "files"));
            if (report.HasPackedAssets)
            {
                List<SizeCategory> types = BuildSizeCategories.ByAssetType(report.Packed);
                long total = types.Sum(type => type.Bytes);
                card.Add(SizeVisuals.Section("Source assets by type"));
                card.Add(SizeVisuals.StackedBar(types, total));
                card.Add(SizeVisuals.Legend(types, total, "assets"));
            }

            card.Add(WindowStyle.WithClass(WindowStyle.CardMeta(ByteSize.UnitNote), "sbu-hero__note"));
            return card;
        }

        private static VisualElement Tags(SteamBuildInfo build)
        {
            VisualElement tags = WindowStyle.WithClass(new VisualElement(), "sbu-hero__tags");
            if (!string.IsNullOrEmpty(build.Manifest.Version))
            {
                tags.Add(WindowStyle.Badge(build.VersionDisplay, Tone.Info));
            }

            if (!string.IsNullOrEmpty(build.Manifest.Label))
            {
                tags.Add(WindowStyle.Badge(build.Manifest.Label, Tone.Muted));
            }

            if (!string.IsNullOrEmpty(build.Manifest.Target))
            {
                tags.Add(WindowStyle.Badge(build.Manifest.Target, Tone.Muted));
            }

            if (build.Manifest.Development)
            {
                tags.Add(WindowStyle.Badge("development", Tone.Warning));
            }

            if (build.IsReportOnly)
            {
                tags.Add(WindowStyle.Badge("report only, build deleted", Tone.Warning));
            }

            tags.Add(WindowStyle.Badge("built " + build.CreatedAtDisplay, Tone.Muted));
            return tags;
        }

        private static VisualElement Tile(string caption, string value, string note)
        {
            VisualElement tile = WindowStyle.WithClass(new VisualElement(), "sbu-tile");
            tile.Add(WindowStyle.WithClass(new Label(value), "sbu-tile__value"));
            tile.Add(WindowStyle.WithClass(new Label(caption), "sbu-tile__label"));
            if (!string.IsNullOrEmpty(note))
            {
                tile.Add(WindowStyle.WithClass(new Label(note), "sbu-tile__note"));
            }

            return tile;
        }

        /// <summary>A line of the report's summary, such as "Build time"; empty when the report has none.</summary>
        internal static string SummaryLine(BuildSizeReportData report, string name)
        {
            string prefix = name + ": ";
            foreach (string line in report.SummaryText.Split('\n'))
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return line.Substring(prefix.Length).Trim();
                }
            }

            return string.Empty;
        }

        private static VisualElement LargestFiles(BuildSizeReportData report)
        {
            VisualElement card = Card("Largest build files", $"Coloured by group. Share of the {ByteSize.FormatBinary(report.UploadBytes)} upload on the right.");
            AddRanked(card, report.Files, ListedFiles, report.UploadBytes, entry => BuildSizeCategories.FileGroup(entry.Path));
            return card;
        }

        private static VisualElement PlayerData(BuildSizeReportData report)
        {
            VisualElement card = Card("Player data files", "Unity's packed data files, which hold the game's assets.");
            AddRanked(card, report.Packs, ListedFiles, report.UploadBytes, _ => BuildSizeCategories.GameContent);
            return card;
        }

        private static VisualElement GroupsCard(BuildSizeReportData report)
        {
            VisualElement card = Card("Build files by group", null);
            List<SizeCategory> groups = BuildSizeCategories.ByFileGroup(report.Files);
            long largest = groups.Count > 0 ? groups[0].Bytes : 0;
            foreach (SizeCategory group in groups)
            {
                card.Add(SizeVisuals.BarRow(group.Name, ByteSize.FormatBinary(group.Bytes), largest > 0 ? (float)group.Bytes / largest : 0f,
                    SizeVisuals.CategoryColor(group.Name), SizeVisuals.Percent(group.Bytes, report.UploadBytes)));
            }

            return card;
        }

        private VisualElement SourceAssets(BuildSizeReportData report)
        {
            VisualElement card = Card("Largest source assets", "Project assets by the space they take in the build, coloured by type.");
            var search = WindowStyle.WithClass(new ToolbarSearchField { value = filter }, "sbu-card__search");
            card.Add(search);
            var list = new VisualElement();
            card.Add(list);
            long total = BuildSizeCompare.Total(report.Packed);

            void Fill()
            {
                list.Clear();
                List<BuildSizeReportEntry> shown = filter.Length == 0
                    ? report.Packed
                    : report.Packed.FindAll(entry => entry.Path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                if (filter.Length > 0)
                {
                    list.Add(WindowStyle.CardMeta($"{shown.Count} match, {ByteSize.Format(BuildSizeCompare.Total(shown))}"));
                }

                AddRanked(list, shown, ListedAssets, total, entry => BuildSizeCategories.AssetType(entry.Path));
            }

            search.RegisterValueChangedCallback(change =>
            {
                filter = change.newValue ?? string.Empty;
                Fill();
            });
            Fill();
            return card;
        }

        /// <summary>The largest entries as bars, the longest being the largest, each in its category's colour.</summary>
        private static void AddRanked(VisualElement parent, List<BuildSizeReportEntry> entries, int limit, long whole, Func<BuildSizeReportEntry, string> category)
        {
            if (entries.Count == 0)
            {
                parent.Add(WindowStyle.CardMeta("Nothing here."));
                return;
            }

            long largest = entries.Max(entry => entry.Bytes);
            foreach (BuildSizeReportEntry entry in entries.Take(limit))
            {
                string kind = category(entry);
                parent.Add(SizeVisuals.BarRow(entry.Path, ByteSize.FormatBinary(entry.Bytes), largest > 0 ? (float)entry.Bytes / largest : 0f,
                    SizeVisuals.CategoryColor(kind), SizeVisuals.Percent(entry.Bytes, whole), $"{kind}: {ByteSize.Format(entry.Bytes)}"));
            }

            if (entries.Count > limit)
            {
                parent.Add(WindowStyle.CardMeta($"+ {entries.Count - limit} more in the report file"));
            }
        }
    }
}
