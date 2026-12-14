using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The pictures of a build's size on the Reports tab: a bar split by what the build holds, its
    /// legend, single bars, and paired bars for two builds, like the spec sheets of hardware comparison sites.
    /// The left build of a comparison is drawn in blue, the right one in orange.
    /// </summary>
    internal static class SizeVisuals
    {
        public static readonly Color LeftColor = Hex("#5b9dff");
        public static readonly Color RightColor = Hex("#ff8a4c");

        private static readonly Dictionary<string, Color> CategoryColors = new()
        {
            { BuildSizeCategories.GameContent, Hex("#5b9dff") },
            { BuildSizeCategories.Code, Hex("#b48cff") },
            { BuildSizeCategories.Engine, Hex("#8a90a6") },
            { BuildSizeCategories.Plugins, Hex("#4fc1b0") },
            { BuildSizeCategories.StreamingAssets, Hex("#f2c94c") },
            { "Textures", Hex("#5b9dff") },
            { "Models", Hex("#4fc1b0") },
            { "Shaders", Hex("#b48cff") },
            { "Audio", Hex("#f2994a") },
            { "Video", Hex("#eb5757") },
            { "Fonts", Hex("#f2c94c") },
            { "Animation", Hex("#56ccf2") },
            { "Materials", Hex("#d982e6") },
            { "Prefabs and scenes", Hex("#6fcf97") },
            { "Scripts", Hex("#9aa0b4") },
            { BuildSizeCategories.Other, Hex("#5f6270") }
        };

        public static Color CategoryColor(string name) => CategoryColors.TryGetValue(name, out Color color) ? color : Hex("#5f6270");

        /// <summary>A small heading inside a card, above a chart or a list.</summary>
        public static Label Section(string text) => WindowStyle.WithClass(new Label(text), "sbu-section");

        /// <summary>One bar split into the categories' shares of the total, each segment in its category's colour.</summary>
        public static VisualElement StackedBar(List<SizeCategory> categories, long total)
        {
            VisualElement bar = WindowStyle.WithClass(new VisualElement(), "sbu-stack");
            foreach (SizeCategory category in categories)
            {
                if (category.Bytes <= 0 || total <= 0)
                {
                    continue;
                }

                VisualElement segment = WindowStyle.WithClass(new VisualElement(), "sbu-stack__segment");
                segment.style.flexGrow = (float)category.Bytes / total;
                segment.style.backgroundColor = CategoryColor(category.Name);
                segment.tooltip = $"{category.Name}: {ByteSize.Format(category.Bytes)} ({Percent(category.Bytes, total)})";
                bar.Add(segment);
            }

            return bar;
        }

        /// <summary>The key to a <see cref="StackedBar"/>: each category's colour, name, size, share and how many files.</summary>
        public static VisualElement Legend(List<SizeCategory> categories, long total, string countNoun)
        {
            VisualElement legend = WindowStyle.WithClass(new VisualElement(), "sbu-legend");
            foreach (SizeCategory category in categories)
            {
                VisualElement item = WindowStyle.WithClass(new VisualElement(), "sbu-legend__item");
                item.Add(Swatch(CategoryColor(category.Name)));
                VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-legend__text");
                text.Add(WindowStyle.WithClass(new Label(category.Name), "sbu-legend__name"));
                text.Add(WindowStyle.WithClass(new Label($"{ByteSize.FormatBinary(category.Bytes)}  ·  {category.Count} {countNoun}"), "sbu-legend__value"));
                item.Add(text);
                item.Add(WindowStyle.WithClass(new Label(Percent(category.Bytes, total)), "sbu-legend__share"));
                item.tooltip = ByteSize.Format(category.Bytes);
                legend.Add(item);
            }

            return legend;
        }

        /// <summary>A name, a bar filled to <paramref name="fraction"/>, and a value: one line of a ranked list.</summary>
        public static VisualElement BarRow(string name, string value, float fraction, Color color, string meta = null, string tooltip = null)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-bar-row");
            Label label = WindowStyle.WithClass(new Label(name), "sbu-bar-row__name");
#if UNITY_2022_2_OR_NEWER
            label.selection.isSelectable = true;
#endif
            row.Add(label);
            row.Add(Bar(fraction, color));
            row.Add(WindowStyle.WithClass(new Label(value), "sbu-bar-row__value"));
            if (meta != null)
            {
                row.Add(WindowStyle.WithClass(new Label(meta), "sbu-bar-row__meta"));
            }

            row.tooltip = tooltip ?? string.Empty;
            return row;
        }

        /// <summary>
        /// One spec of two builds: a bar each, as long as its value against the larger of the two, the values
        /// beside them, the larger one in bold, and the difference in a chip.
        /// </summary>
        public static VisualElement TwinRow(string name, long left, long right, Func<long, string> format, Func<long, string> formatDelta, string tooltip = null)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-twin");
            row.Add(WindowStyle.WithClass(new Label(name), "sbu-twin__name"));

            long most = Math.Max(Math.Abs(left), Math.Abs(right));
            VisualElement bars = WindowStyle.WithClass(new VisualElement(), "sbu-twin__bars");
            bars.Add(TwinLine(left, most, LeftColor, format(left), left > right));
            bars.Add(TwinLine(right, most, RightColor, format(right), right > left));
            row.Add(bars);

            long delta = left - right;
            VisualElement chip = WindowStyle.WithClass(new VisualElement(), "sbu-twin__delta");
            chip.Add(DeltaChip(delta, formatDelta));
            if (delta != 0 && right != 0)
            {
                chip.Add(WindowStyle.WithClass(new Label(DeltaPercent(left, right)), "sbu-twin__percent"));
            }

            row.Add(chip);
            row.tooltip = tooltip ?? string.Empty;
            return row;
        }

        /// <summary>A difference in a coloured chip: amber when the left build has more, green when less, grey when the same.</summary>
        public static Label DeltaChip(long delta, Func<long, string> formatDelta) =>
            WindowStyle.Badge(delta == 0 ? "same" : formatDelta(delta), delta > 0 ? Tone.Warning : delta < 0 ? Tone.Success : Tone.Muted);

        public static VisualElement Bar(float fraction, Color color)
        {
            VisualElement bar = WindowStyle.WithClass(new VisualElement(), "sbu-bar");
            VisualElement fill = WindowStyle.WithClass(new VisualElement(), "sbu-bar__fill");
            fill.style.width = new Length(Mathf.Clamp01(fraction) * 100f, LengthUnit.Percent);
            fill.style.backgroundColor = color;
            bar.Add(fill);
            return bar;
        }

        public static VisualElement Swatch(Color color)
        {
            VisualElement swatch = WindowStyle.WithClass(new VisualElement(), "sbu-swatch");
            swatch.style.backgroundColor = color;
            return swatch;
        }

        public static string Percent(long part, long whole)
        {
            if (whole <= 0)
            {
                return "–";
            }

            double share = 100d * part / whole;
            return share >= 10 ? share.ToString("0") + "%" : share >= 0.1 ? share.ToString("0.0") + "%" : "<0.1%";
        }

        /// <summary>How much bigger or smaller <paramref name="value"/> is than <paramref name="baseline"/>, in percent.</summary>
        public static string DeltaPercent(long value, long baseline)
        {
            if (baseline == 0)
            {
                return value == 0 ? "0%" : "new";
            }

            double change = 100d * (value - baseline) / baseline;
            if (Math.Abs(change) < 0.05)
            {
                return value == baseline ? "0%" : "<0.1%";
            }

            string text = Math.Abs(change) >= 10 ? Math.Abs(change).ToString("0") : Math.Abs(change).ToString("0.0");
            return (change > 0 ? "+" : change < 0 ? "-" : string.Empty) + text + "%";
        }

        public static string Count(long value) => value.ToString("N0");

        public static string CountSigned(long value) => (value > 0 ? "+" : value < 0 ? "-" : string.Empty) + Math.Abs(value).ToString("N0");

        private static VisualElement TwinLine(long value, long most, Color color, string text, bool larger)
        {
            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-twin__line");
            line.Add(Bar(most > 0 ? (float)Math.Abs(value) / most : 0f, color));
            Label label = WindowStyle.WithClass(new Label(text), "sbu-twin__value");
            label.EnableInClassList("sbu-twin__value--larger", larger);
            line.Add(label);
            return line;
        }

        private static Color Hex(string html) => ColorUtility.TryParseHtmlString(html, out Color color) ? color : Color.gray;
    }
}
