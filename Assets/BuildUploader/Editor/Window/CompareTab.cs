using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// Two builds side by side, laid out like a hardware comparison: pick them at the top and press Compare.
    /// The summary comes first (the two builds facing each other, which is bigger and by how much, where each
    /// is heavier, and their specs as paired bars), then the details (sizes by group and type, and every
    /// file and asset that changed). Left is drawn in blue, right in orange; a plus means left is bigger.
    /// </summary>
    internal sealed class CompareTab : BuildForSteamTab
    {
        private const int ListedChanges = 20;
        private const int ListedDifferences = 5;

        /// <summary>Size differences smaller than this are left out of Key differences: they are noise there.</summary>
        private const long SmallestDifference = 1024;

        /// <summary>The change filter's choices; after "All" they follow <see cref="SizeChangeKind"/>.</summary>
        private static readonly string[] KindNames = { "All", "Grown", "Shrunk", "Added", "Removed" };

        private static readonly Color GrowColor = new(0.94f, 0.71f, 0.35f);
        private static readonly Color ShrinkColor = new(0.44f, 0.81f, 0.53f);

        private readonly List<Action> changeLists = new();
        private int changeKind;
        private string filter = string.Empty;

        public CompareTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Compare";

        public override void Build(VisualElement page)
        {
            changeLists.Clear();
            if (Context.Listed.Count() < 2)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "Two builds needed",
                    "Compare puts two builds side by side: builds in the output folder, or kept reports of deleted ones. There is " +
                    (Context.Listed.Any() ? "only one so far." : "none yet.")));
                return;
            }

            Context.DefaultComparePair();
            page.Add(Pickers());

            BuildComparison comparison = Context.Comparison;
            if (comparison == null)
            {
                page.Add(WindowStyle.Callout(Tone.Info, "Pick two builds and press Compare",
                    "The left build is measured against the right one: a plus means the left one is bigger."));
                return;
            }

            if (!SamePath(comparison.Left.FullPath, Context.CompareLeft) || !SamePath(comparison.Right.FullPath, Context.CompareRight))
            {
                page.Add(WindowStyle.Callout(Tone.Info, "Showing the last comparison", "Press Compare to see the builds picked above."));
            }

            page.Add(Versus(comparison));
            page.Add(Differences(comparison));
            page.Add(Specs(comparison));
            page.Add(Breakdown(comparison));
            page.Add(Changes(comparison));
        }

        // ---------- pickers ----------

        private VisualElement Pickers()
        {
            VisualElement bar = ActionBar();
            VisualElement pair = WindowStyle.WithClass(new VisualElement(), "sbu-pair");
            pair.Add(PickerSide("Left", SizeVisuals.LeftColor, Context.CompareLeft, picked => Context.CompareLeft = picked.FullPath));
            Button swap = Small("Swap", () =>
            {
                (Context.CompareLeft, Context.CompareRight) = (Context.CompareRight, Context.CompareLeft);
                RunComparison();
            }, "Swap the two builds and compare them again.");
            swap.AddToClassList("sbu-pair__swap");
            pair.Add(swap);
            pair.Add(PickerSide("Right", SizeVisuals.RightColor, Context.CompareRight, picked => Context.CompareRight = picked.FullPath));
            Button compare = WindowStyle.Button("Compare", RunComparison, primary: true);
            compare.AddToClassList("sbu-pair__go");
            pair.Add(compare);
            bar.Add(pair);
            return bar;
        }

        private VisualElement PickerSide(string caption, Color color, string current, Action<SteamBuildInfo> picked)
        {
            VisualElement side = WindowStyle.WithClass(new VisualElement(), "sbu-pair__side");
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-pair__head");
            head.Add(SizeVisuals.Swatch(color));
            head.Add(WindowStyle.WithClass(new Label(caption), "sbu-pair__caption"));
            side.Add(head);
            side.Add(BuildPicker(current, build =>
            {
                picked(build);
                Context.RequestRebuild();
            }));
            return side;
        }

        private void RunComparison()
        {
            if (!Context.RunComparison(out string problem))
            {
                Context.Report(problem, Tone.Warning);
            }

            Context.RequestRebuild();
        }

        // ---------- summary ----------

        /// <summary>The two builds facing each other, with the verdict under them.</summary>
        private static VisualElement Versus(BuildComparison comparison)
        {
            VisualElement card = WindowStyle.WithClass(WindowStyle.Card(), "sbu-hero");
            VisualElement versus = WindowStyle.WithClass(new VisualElement(), "sbu-vs");
            versus.Add(VersusSide(comparison.Left, comparison.LeftReport, "sbu-vs__side--left"));
            VisualElement badge = WindowStyle.WithClass(new VisualElement(), "sbu-vs__badge");
            badge.Add(WindowStyle.WithClass(new Label("VS"), "sbu-vs__badge-text"));
            versus.Add(badge);
            versus.Add(VersusSide(comparison.Right, comparison.RightReport, "sbu-vs__side--right"));
            card.Add(versus);

            long left = comparison.LeftReport.UploadBytes;
            long right = comparison.RightReport.UploadBytes;
            (string leftName, string rightName) = Names(comparison);
            long delta = left - right;
            string verdict = delta == 0
                ? "Both upload the same size."
                : $"{leftName} uploads {ByteSize.FormatBinary(Math.Abs(delta))} {(delta > 0 ? "more" : "less")} than {rightName}";
            VisualElement banner = WindowStyle.WithClass(new VisualElement(), "sbu-verdict");
            banner.EnableInClassList("sbu-verdict--grew", delta > 0);
            banner.EnableInClassList("sbu-verdict--shrank", delta < 0);
            banner.Add(WindowStyle.WithClass(new Label(verdict), "sbu-verdict__text"));
            if (delta != 0)
            {
                banner.Add(WindowStyle.Badge(SizeVisuals.DeltaPercent(left, right), delta > 0 ? Tone.Warning : Tone.Success));
            }

            card.Add(banner);
            return card;
        }

        private static VisualElement VersusSide(SteamBuildInfo build, BuildSizeReportData report, string sideClass)
        {
            VisualElement side = WindowStyle.WithClass(new VisualElement(), "sbu-vs__side");
            side.AddToClassList(sideClass);
            side.Add(WindowStyle.WithClass(new Label(build.FolderName), "sbu-vs__name"));
            side.Add(WindowStyle.WithClass(new Label(Describe(build)), "sbu-vs__meta"));
            side.Add(WindowStyle.WithClass(new Label(ByteSize.FormatBinary(report.UploadBytes)), "sbu-vs__big"));
            side.Add(WindowStyle.WithClass(new Label($"uploaded  ·  {ByteSize.FormatDecimal(report.UploadBytes)} as Steam counts it"), "sbu-vs__sub"));
            string assets = report.HasPackedAssets ? $"  ·  {SizeVisuals.Count(report.Packed.Count)} source assets" : string.Empty;
            side.Add(WindowStyle.WithClass(new Label($"{SizeVisuals.Count(report.Files.Count)} files{assets}"), "sbu-vs__sub"));
            return side;
        }

        /// <summary>Where each build is heavier, biggest first, like "why is this one better" on a comparison site.</summary>
        private static VisualElement Differences(BuildComparison comparison)
        {
            (string leftName, string rightName) = Names(comparison);
            var items = new List<(string Name, long Delta, string Text)>();
            if (comparison.HasAssets)
            {
                foreach ((string name, long a, long b) in BuildSizeCategories.Pair(comparison.LeftTypes, comparison.RightTypes, BuildSizeCategories.AssetTypes))
                {
                    items.Add((name, a - b, null));
                }
            }

            foreach ((string name, long a, long b) in BuildSizeCategories.Pair(comparison.LeftGroups, comparison.RightGroups, BuildSizeCategories.FileGroups))
            {
                // With source assets listed, game content is told by their types instead.
                if (!comparison.HasAssets || name != BuildSizeCategories.GameContent)
                {
                    items.Add((name, a - b, null));
                }
            }

            int files = comparison.LeftReport.Files.Count - comparison.RightReport.Files.Count;
            if (files != 0)
            {
                items.Add(("Files", files, $"{SizeVisuals.Count(Math.Abs(files))} more files"));
            }

            if (comparison.HasAssets)
            {
                int assets = comparison.LeftReport.Packed.Count - comparison.RightReport.Packed.Count;
                if (assets != 0)
                {
                    items.Add(("Source assets", assets, $"{SizeVisuals.Count(Math.Abs(assets))} more source assets"));
                }
            }

            VisualElement card = Card("Key differences", "Where each build is heavier than the other.");
            VisualElement columns = WindowStyle.WithClass(new VisualElement(), "sbu-diffs");
            columns.Add(DifferenceSide($"Heavier in {leftName}", SizeVisuals.LeftColor, items.Where(item => item.Delta > 0)));
            columns.Add(DifferenceSide($"Heavier in {rightName}", SizeVisuals.RightColor, items.Where(item => item.Delta < 0)));
            card.Add(columns);
            return card;
        }

        private static VisualElement DifferenceSide(string title, Color color, IEnumerable<(string Name, long Delta, string Text)> items)
        {
            VisualElement side = WindowStyle.WithClass(new VisualElement(), "sbu-diffs__side");
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-diffs__head");
            head.Add(SizeVisuals.Swatch(color));
            head.Add(WindowStyle.WithClass(new Label(title), "sbu-diffs__title"));
            side.Add(head);

            // Sizes first, largest first; the counts after them.
            List<(string Name, long Delta, string Text)> shown = items
                .Where(item => item.Text != null || Math.Abs(item.Delta) >= SmallestDifference)
                .OrderBy(item => item.Text != null)
                .ThenByDescending(item => Math.Abs(item.Delta))
                .Take(ListedDifferences)
                .ToList();
            if (shown.Count == 0)
            {
                side.Add(WindowStyle.CardMeta("Nothing: it is not heavier anywhere."));
                return side;
            }

            foreach ((string name, long delta, string text) in shown)
            {
                VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-diff");
                VisualElement mark = WindowStyle.WithClass(new VisualElement(), "sbu-diff__mark");
                mark.style.backgroundColor = text == null ? SizeVisuals.CategoryColor(name) : color;
                row.Add(mark);
                row.Add(WindowStyle.WithClass(new Label(text ?? name), "sbu-diff__text"));
                if (text == null)
                {
                    row.Add(WindowStyle.WithClass(new Label("+" + ByteSize.FormatBinary(Math.Abs(delta))), "sbu-diff__value"));
                }

                side.Add(row);
            }

            return side;
        }

        /// <summary>The builds' key numbers as paired bars, then their details as a spec sheet.</summary>
        private static VisualElement Specs(BuildComparison comparison)
        {
            BuildSizeReportData left = comparison.LeftReport;
            BuildSizeReportData right = comparison.RightReport;
            VisualElement card = Card("Specs", "Each bar is measured against the larger of the two. The chip says how much more or less the left build has.");
            card.Add(Legend(comparison));
            card.Add(SizeVisuals.TwinRow("Upload size", left.UploadBytes, right.UploadBytes, ByteSize.FormatBinary, ByteSize.FormatBinarySigned,
                $"{ByteSize.Format(left.UploadBytes)} against {ByteSize.Format(right.UploadBytes)}"));
            if (left.Packs.Count > 0 || right.Packs.Count > 0)
            {
                card.Add(SizeVisuals.TwinRow("Player data", BuildSizeCompare.Total(left.Packs), BuildSizeCompare.Total(right.Packs),
                    ByteSize.FormatBinary, ByteSize.FormatBinarySigned));
            }

            card.Add(SizeVisuals.TwinRow("Files uploaded", left.Files.Count, right.Files.Count, SizeVisuals.Count, SizeVisuals.CountSigned));
            if (comparison.HasAssets)
            {
                card.Add(SizeVisuals.TwinRow("Source assets", left.Packed.Count, right.Packed.Count, SizeVisuals.Count, SizeVisuals.CountSigned));
            }

            card.Add(SizeVisuals.TwinRow("Left out", left.ExcludedBytes, right.ExcludedBytes, ByteSize.FormatBinary, ByteSize.FormatBinarySigned,
                "Files in the build folder that are never uploaded."));

            card.Add(SizeVisuals.Section("Details"));
            SteamBuildInfo a = comparison.Left;
            SteamBuildInfo b = comparison.Right;
            card.Add(SpecRow("Version", a.VersionDisplay, b.VersionDisplay));
            card.Add(SpecRow("Profile", Fallback(a.Manifest.Label), Fallback(b.Manifest.Label)));
            card.Add(SpecRow("Platform", Fallback(a.Manifest.Target), Fallback(b.Manifest.Target)));
            card.Add(SpecRow("Development", a.Manifest.Development ? "yes" : "no", b.Manifest.Development ? "yes" : "no"));
            card.Add(SpecRow("Steam app", a.AppId == 0 ? "–" : a.AppId.ToString(), b.AppId == 0 ? "–" : b.AppId.ToString()));
            card.Add(SpecRow("Build time", Fallback(ReportTab.SummaryLine(left, "Build time")), Fallback(ReportTab.SummaryLine(right, "Build time"))));
            card.Add(SpecRow("Built", a.CreatedAtDisplay, b.CreatedAtDisplay,
                a.CreatedAt == b.CreatedAt ? "same time" : a.CreatedAt > b.CreatedAt ? "left is newer" : "left is older"));
            card.Add(SpecRow("Build folder", a.IsReportOnly ? "deleted, report kept" : "on disk", b.IsReportOnly ? "deleted, report kept" : "on disk"));
            return card;
        }

        private static VisualElement Legend(BuildComparison comparison)
        {
            VisualElement legend = WindowStyle.WithClass(new VisualElement(), "sbu-pair-legend");
            foreach ((SteamBuildInfo build, Color color) in new[] { (comparison.Left, SizeVisuals.LeftColor), (comparison.Right, SizeVisuals.RightColor) })
            {
                VisualElement item = WindowStyle.WithClass(new VisualElement(), "sbu-pair-legend__item");
                item.Add(SizeVisuals.Swatch(color));
                item.Add(WindowStyle.WithClass(new Label(build.FolderName), "sbu-pair-legend__name"));
                legend.Add(item);
            }

            return legend;
        }

        private static VisualElement SpecRow(string name, string left, string right, string note = null)
        {
            bool same = string.Equals(left, right, StringComparison.Ordinal);
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-spec");
            row.Add(WindowStyle.WithClass(new Label(name), "sbu-spec__name"));
            Label a = WindowStyle.WithClass(new Label(left), "sbu-spec__value");
            Label b = WindowStyle.WithClass(new Label(right), "sbu-spec__value");
            a.AddToClassList("sbu-spec__value--left");
            b.AddToClassList("sbu-spec__value--right");
            row.Add(a);
            row.Add(b);
            VisualElement end = WindowStyle.WithClass(new VisualElement(), "sbu-spec__end");
            end.Add(WindowStyle.Badge(note ?? (same ? "same" : "differs"), same && note == null ? Tone.Muted : Tone.Info));
            row.Add(end);
            return row;
        }

        // ---------- details ----------

        /// <summary>Both builds' sizes by group of build files and by type of source asset, as paired bars.</summary>
        private static VisualElement Breakdown(BuildComparison comparison)
        {
            VisualElement card = Card("Breakdown", "What each build is made of, group by group.");
            card.Add(Legend(comparison));
            card.Add(SizeVisuals.Section("Build files by group"));
            foreach ((string name, long a, long b) in BuildSizeCategories.Pair(comparison.LeftGroups, comparison.RightGroups, BuildSizeCategories.FileGroups))
            {
                card.Add(SizeVisuals.TwinRow(name, a, b, ByteSize.FormatBinary, ByteSize.FormatBinarySigned));
            }

            card.Add(SizeVisuals.Section("Source assets by type"));
            if (!comparison.HasAssets)
            {
                card.Add(WindowStyle.CardMeta("Only builds made by the batch save their source-asset list, and one of these two has none."));
                return card;
            }

            foreach ((string name, long a, long b) in BuildSizeCategories.Pair(comparison.LeftTypes, comparison.RightTypes, BuildSizeCategories.AssetTypes))
            {
                card.Add(SizeVisuals.TwinRow(name, a, b, ByteSize.FormatBinary, ByteSize.FormatBinarySigned));
            }

            return card;
        }

        /// <summary>Every file and source asset that changed, with a filter for the kind of change and a search for assets.</summary>
        private VisualElement Changes(BuildComparison comparison)
        {
            VisualElement section = new VisualElement();
            VisualElement head = Card("What changed", "Amber bars grew in the left build, green ones shrank. The longest bar is the biggest change.",
                Small("Save as text", () => Save(comparison),
                    "Every change, not only the largest, in a text file in the left build's \"" + SteamBuildInfo.MetaFolderName + "\" folder."));
            VisualElement tabs = WindowStyle.WithClass(WindowStyle.TabBar(), "sbu-tabs--compact");
            tabs.AddToClassList("sbu-compare__filter");

            void FillTabs()
            {
                tabs.Clear();
                for (int i = 0; i < KindNames.Length; i++)
                {
                    int kind = i;
                    tabs.Add(WindowStyle.Tab(KindNames[i], changeKind == i, () =>
                    {
                        changeKind = kind;
                        FillTabs();
                        changeLists.ForEach(list => list());
                    }));
                }
            }

            FillTabs();
            head.Add(tabs);
            section.Add(head);

            section.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(ChangeCard("Build files", () => comparison.FileChanges));
            right.Add(comparison.LeftReport.Packs.Count > 0 || comparison.RightReport.Packs.Count > 0
                ? ChangeCard("Player data files", () => comparison.PackChanges)
                : Card("Player data files", "Neither build lists its player data files."));

            if (comparison.HasAssets)
            {
                VisualElement assets = ChangeCard("Source assets", () => BuildSizeCompare.Changes(Filtered(comparison.LeftReport.Packed), Filtered(comparison.RightReport.Packed)),
                    out VisualElement list, out Action fill);
                var search = WindowStyle.WithClass(new ToolbarSearchField { value = filter }, "sbu-card__search");
                search.RegisterValueChangedCallback(change =>
                {
                    filter = change.newValue ?? string.Empty;
                    fill();
                });
                assets.Insert(assets.IndexOf(list), search);
                section.Add(assets);
            }

            return section;
        }

        private VisualElement ChangeCard(string title, Func<List<BuildSizeChange>> changes) => ChangeCard(title, changes, out _, out _);

        private VisualElement ChangeCard(string title, Func<List<BuildSizeChange>> changes, out VisualElement list, out Action fill)
        {
            VisualElement card = Card(title, null);
            VisualElement rows = new VisualElement();
            card.Add(rows);
            list = rows;

            void Fill()
            {
                rows.Clear();
                AddChanges(rows, changes());
            }

            fill = Fill;
            changeLists.Add(Fill);
            Fill();
            return card;
        }

        /// <summary>The changes the filter lets through, as bars from the biggest change down, under their count and net size.</summary>
        private void AddChanges(VisualElement parent, List<BuildSizeChange> changes)
        {
            if (changes.Count == 0)
            {
                parent.Add(WindowStyle.CardMeta("No size changes."));
                return;
            }

            List<BuildSizeChange> shown = changeKind == 0 ? changes : changes.FindAll(change => (int)change.Kind == changeKind - 1);
            string kind = changeKind == 0 ? "changed" : KindNames[changeKind].ToLowerInvariant();
            if (shown.Count == 0)
            {
                parent.Add(WindowStyle.CardMeta($"Nothing {kind}; {changes.Count} other changes."));
                return;
            }

            long net = BuildSizeCompare.Net(shown);
            VisualElement total = WindowStyle.WithClass(new VisualElement(), "sbu-change-total");
            total.Add(WindowStyle.WithClass(new Label($"{SizeVisuals.Count(shown.Count)} {kind}"), "sbu-change-total__text"));
            total.Add(SizeVisuals.DeltaChip(net, ByteSize.FormatBinarySigned));
            parent.Add(total);

            long largest = Math.Max(1, Math.Abs(shown[0].Delta));
            foreach (BuildSizeChange change in shown.Take(ListedChanges))
            {
                string label = change.Kind switch
                {
                    SizeChangeKind.Added => change.Path + "  (added)",
                    SizeChangeKind.Removed => change.Path + "  (removed)",
                    _ => change.Path
                };
                parent.Add(SizeVisuals.BarRow(label, ByteSize.FormatBinarySigned(change.Delta), (float)Math.Abs(change.Delta) / largest,
                    change.Delta > 0 ? GrowColor : ShrinkColor, null,
                    $"{ByteSize.Format(change.Before)} → {ByteSize.Format(change.After)}"));
            }

            if (shown.Count > ListedChanges)
            {
                parent.Add(WindowStyle.CardMeta($"+ {shown.Count - ListedChanges} more: Save as text lists them all."));
            }
        }

        private List<BuildSizeReportEntry> Filtered(List<BuildSizeReportEntry> entries) =>
            filter.Length == 0 ? entries : entries.FindAll(entry => entry.Path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);

        private void Save(BuildComparison comparison)
        {
            try
            {
                string path = BuildSizeCompare.Write(comparison.LeftReport, comparison.RightReport);
                EditorUtility.RevealInFinder(path);
                Context.Report("Comparison saved: " + path, Tone.Success);
            }
            catch (Exception exception)
            {
                Context.Report("The comparison could not be saved: " + exception.Message, Tone.Error);
            }
        }

        /// <summary>Short names for the two builds: their versions when those tell them apart, else their folder names.</summary>
        private static (string Left, string Right) Names(BuildComparison comparison)
        {
            string a = comparison.Left.Manifest.Version;
            string b = comparison.Right.Manifest.Version;
            return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && a != b
                ? (comparison.Left.VersionDisplay, comparison.Right.VersionDisplay)
                : (comparison.Left.FolderName, comparison.Right.FolderName);
        }

        private static string Fallback(string text) => string.IsNullOrEmpty(text) ? "–" : text;
    }
}
