using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// One page of the window: laid out once, keeping the elements that show live values, which
    /// <see cref="Refresh"/> brings up to date a few times a second.
    /// </summary>
    internal abstract class BuildForSteamTab
    {
        protected BuildForSteamTab(BuildForSteamContext context) => Context = context;

        public abstract string Title { get; }

        /// <summary>Whether <see cref="BuildForSteamContext.Open"/> with this name opens this tab; a tab with parts sets the part it names.</summary>
        public virtual bool Opens(string title) => title == Title;

        /// <summary>A count or state shown on the tab itself, or null for none.</summary>
        public virtual string Badge => null;

        protected BuildForSteamContext Context { get; }

        protected SteamBuildConfig Config => Context.Config;

        protected SerializedObject Serialized => Context.Serialized;

        public abstract void Build(VisualElement page);

        /// <summary>Brings the live values up to date; called a few times a second while the page is shown.</summary>
        public virtual void Refresh()
        {
        }

        /// <summary>Two columns: side by side when the window is wide, one under the other when it is not.</summary>
        protected static VisualElement Columns(out VisualElement left, out VisualElement right)
        {
            VisualElement columns = WindowStyle.WithClass(new VisualElement(), "sbu-columns");
            left = WindowStyle.WithClass(new VisualElement(), "sbu-column");
            right = WindowStyle.WithClass(new VisualElement(), "sbu-column");
            right.AddToClassList("sbu-column--right");
            columns.Add(left);
            columns.Add(right);
            return columns;
        }

        /// <summary>The page's main buttons, in a card of their own at its top.</summary>
        protected static VisualElement ActionBar(params VisualElement[] elements)
        {
            VisualElement card = WindowStyle.Card();
            card.AddToClassList("sbu-actionbar");
            foreach (VisualElement element in elements)
            {
                card.Add(element);
            }

            return card;
        }

        /// <summary>A card's top line: title and meta on the left, badges and buttons on the right.</summary>
        protected static VisualElement CardHead(string title, string meta, params VisualElement[] trailing)
        {
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-card__head");
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-card__head-text");
            text.Add(WindowStyle.CardTitle(title));
            if (!string.IsNullOrEmpty(meta))
            {
                text.Add(WindowStyle.CardMeta(meta));
            }

            head.Add(text);
            foreach (VisualElement element in trailing)
            {
                if (element != null)
                {
                    head.Add(element);
                }
            }

            return head;
        }

        /// <summary>
        /// Makes a finished card open and close from its title line, for detail most builds never need. Its title,
        /// meta and badges stay in sight while it is closed. Closed unless opened; whether it is open is remembered on
        /// this computer under <paramref name="id"/>.
        /// </summary>
        protected static VisualElement Fold(string id, VisualElement card, bool openByDefault = false)
        {
            if (card == null || card.childCount == 0)
            {
                return card;
            }

            string key = "SteamBuildUploader.Open." + id;
            VisualElement head = card[0];
            var content = WindowStyle.WithClass(new VisualElement(), "sbu-fold__content");
            while (card.childCount > 1)
            {
                content.Add(card[1]);
            }

            card.Add(content);
            card.AddToClassList("sbu-fold");
            head.AddToClassList("sbu-fold__head");
            Label title = head.Q<Label>(className: "sbu-card__title");
            string titleText = title?.text ?? string.Empty;

            void Apply(bool open)
            {
                if (title != null)
                {
                    title.text = (open ? "▾  " : "▸  ") + titleText;
                }

                card.EnableInClassList("sbu-fold--closed", !open);
                content.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                head.tooltip = open ? "Click to close" : "Click to open";
            }

            Apply(EditorPrefs.GetBool(key, openByDefault));
            head.RegisterCallback<ClickEvent>(click =>
            {
                // A button or field in the title line does its own thing.
                for (var element = click.target as VisualElement; element != null && element != head; element = element.parent)
                {
                    if (element is Button || element.ClassListContains("unity-base-field"))
                    {
                        return;
                    }
                }

                bool open = !EditorPrefs.GetBool(key, openByDefault);
                EditorPrefs.SetBool(key, open);
                Apply(open);
            });
            return card;
        }

        protected static VisualElement Card(string title, string meta, params VisualElement[] trailing)
        {
            VisualElement card = WindowStyle.Card();
            card.Add(CardHead(title, meta, trailing));
            return card;
        }

        /// <summary>A caption and a value on one line; more controls can be added to the returned line.</summary>
        protected static VisualElement Line(string caption, out Label value, string text = null)
        {
            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-line");
            line.Add(WindowStyle.WithClass(new Label(caption), "sbu-line__label"));
            value = WindowStyle.WithClass(new Label(text ?? string.Empty), "sbu-line__text");
            Selectable(value);
            line.Add(value);
            return line;
        }

        protected static VisualElement Line(string caption, string text) => Line(caption, out Label _, string.IsNullOrEmpty(text) ? "–" : text);

        /// <summary>A path with a button revealing it, enabled while the path exists.</summary>
        protected static VisualElement PathLine(string caption, string path)
        {
            VisualElement line = Line(caption, path);
            Button show = Small("Show", () => EditorUtility.RevealInFinder(path));
            show.SetEnabled(!string.IsNullOrEmpty(path) && (Directory.Exists(path) || File.Exists(path)));
            line.Add(LineButtons(show));
            return line;
        }

        /// <summary>The buttons at the end of a line, kept together: beside the value in a wide window, under it in a narrow one.</summary>
        protected static VisualElement LineButtons(params VisualElement[] buttons)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-line__buttons");
            foreach (VisualElement button in buttons)
            {
                row.Add(button);
            }

            return row;
        }

        /// <summary>A path and a size, for the lists of files in a report.</summary>
        protected static VisualElement SizeLine(string label, string size)
        {
            VisualElement line = WindowStyle.WithClass(new VisualElement(), "sbu-line");
            Label text = WindowStyle.WithClass(new Label(label), "sbu-line__text");
            Selectable(text);
            line.Add(text);
            line.Add(WindowStyle.WithClass(new Label(size), "sbu-line__value"));
            return line;
        }

        /// <summary>A config property drawn by the Inspector and bound to the asset, so edits have undo.</summary>
        protected PropertyField Field(string path) => Field(Serialized.FindProperty(path));

        protected PropertyField Field(SerializedProperty property)
        {
            var field = new PropertyField(property) { tooltip = property?.tooltip };
            field.Bind(Serialized);
            return field;
        }

        protected static VisualElement Buttons(params VisualElement[] buttons)
        {
            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-buttons");
            foreach (VisualElement button in buttons)
            {
                if (button != null)
                {
                    row.Add(button);
                }
            }

            return row;
        }

        protected static Button Small(string text, Action onClick, string tooltip = null)
        {
            Button button = WindowStyle.Button(text, onClick);
            button.AddToClassList("sbu-button--small");
            button.tooltip = tooltip;
            return button;
        }

        protected static string Fallback(string text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

        protected static void Selectable(Label label)
        {
#if UNITY_2022_2_OR_NEWER
            label.selection.isSelectable = true;
#endif
        }

        /// <summary>A build's version, profile and time, for a picker entry or a card's meta line.</summary>
        protected static string Describe(SteamBuildInfo build)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(build.Manifest.Version))
            {
                parts.Add(build.VersionDisplay);
            }

            if (!string.IsNullOrEmpty(build.Manifest.Label))
            {
                parts.Add(build.Manifest.Label);
            }

            if (build.Manifest.Development)
            {
                parts.Add("development");
            }

            parts.Add(build.CreatedAtDisplay);
            if (build.IsReportOnly)
            {
                parts.Add("report only");
            }

            return string.Join("  ·  ", parts);
        }

        /// <summary>A dropdown of the builds, then the kept reports, showing <paramref name="current"/>; calls back with the one picked.</summary>
        protected DropdownField BuildPicker(string current, Action<SteamBuildInfo> picked)
        {
            List<SteamBuildInfo> listed = Context.Listed.ToList();
            List<string> choices = listed.Select(build => build.FolderName + "  ·  " + Describe(build)).ToList();
            int index = Math.Max(0, listed.FindIndex(build => SamePath(build.FullPath, current)));
            DropdownField field = WindowStyle.WithClass(new DropdownField(choices, index), "sbu-dropdown");
            field.AddToClassList("sbu-picker__field");
            field.RegisterValueChangedCallback(change =>
            {
                int chosen = choices.IndexOf(change.newValue);
                if (chosen >= 0)
                {
                    picked(listed[chosen]);
                }
            });
            return field;
        }

        protected static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }
}
