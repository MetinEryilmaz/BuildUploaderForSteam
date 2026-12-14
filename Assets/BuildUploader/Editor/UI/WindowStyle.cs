using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildUploader
{
    internal enum Tone
    {
        Info,
        Success,
        Warning,
        Error,
        Muted
    }

    /// <summary>
    /// The window's visual language: one stylesheet and a handful of element builders. Pages compose these
    /// pieces and never set colours or radii inline. The stylesheet is found by its file name, so the
    /// package works wherever its folder is put.
    /// </summary>
    internal static class WindowStyle
    {
        private const string StyleSheetName = "BuildUploader";
        private static StyleSheet cached;

        public static void Apply(VisualElement root)
        {
            if (cached == null)
            {
                string own = PackageFiles.PathOf(PackageFiles.StyleSheetGuid);
                cached = string.IsNullOrEmpty(own) ? null : AssetDatabase.LoadAssetAtPath<StyleSheet>(own);
            }

            if (cached == null)
            {
                foreach (string guid in AssetDatabase.FindAssets(StyleSheetName + " t:StyleSheet"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (System.IO.Path.GetFileNameWithoutExtension(path) == StyleSheetName)
                    {
                        cached = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                        break;
                    }
                }
            }

            if (cached != null && !root.styleSheets.Contains(cached))
            {
                root.styleSheets.Add(cached);
            }

            root.AddToClassList("sbu-root");
        }

        /// <summary>The logo, title and subtitle, and a right-aligned action slot.</summary>
        public static VisualElement Header(string title, out Label subtitle, out VisualElement actions)
        {
            VisualElement header = WithClass(new VisualElement(), "sbu-header");
            VisualElement brand = WithClass(new VisualElement(), "sbu-header__brand");
            brand.Add(Logo("sbu-header__logo"));
            VisualElement titles = WithClass(new VisualElement(), "sbu-header__titles");
            titles.Add(WithClass(new Label(title), "sbu-title"));
            subtitle = WithClass(new Label(), "sbu-subtitle");
            titles.Add(subtitle);
            brand.Add(titles);

            actions = WithClass(new VisualElement(), "sbu-header__actions");
            header.Add(brand);
            header.Add(actions);
            return header;
        }

        /// <summary>The tool's coloured logo, for 20 px and up; the class sets its size.</summary>
        public static VisualElement Logo(string className) => Picture(className, Icons.Logo);

        /// <summary>The tool's one-colour 16 px icon, the one on the toolbar; the class sets its size.</summary>
        public static VisualElement Icon(string className) => Picture(className, Icons.Small);

        private static VisualElement Picture(string className, Texture2D texture)
        {
            VisualElement picture = WithClass(new VisualElement(), "sbu-logo");
            picture.AddToClassList(className);
            if (texture != null)
            {
                picture.style.backgroundImage = new StyleBackground(texture);
            }

            return picture;
        }

        public static Button Button(string text, Action onClick, bool primary = false, bool ghost = false)
        {
            Button button = WithClass(new Button(onClick) { text = text }, "sbu-button");
            button.EnableInClassList("sbu-button--primary", primary);
            button.EnableInClassList("sbu-button--ghost", ghost);
            return button;
        }

        public static VisualElement TabBar() => WithClass(new VisualElement(), "sbu-tabs");

        public static Button Tab(string text, bool active, Action onClick, VisualElement trailing = null)
        {
            Button tab = WithClass(new Button(onClick), "sbu-tab");
            tab.EnableInClassList("sbu-tab--active", active);
            tab.Add(WithClass(new Label(text), "sbu-tab__label"));
            if (trailing != null)
            {
                tab.Add(trailing);
            }

            return tab;
        }

        public static VisualElement Card() => WithClass(new VisualElement(), "sbu-card");

        public static Label CardTitle(string text) => WithClass(new Label(text), "sbu-card__title");

        public static Label CardMeta(string text) => WithClass(new Label(text), "sbu-card__meta");

        public static Label Badge(string text, Tone tone, string tooltip = null)
        {
            Label badge = WithClass(new Label(text) { tooltip = tooltip }, "sbu-badge");
            badge.AddToClassList("sbu-badge--" + ToneClass(tone));
            return badge;
        }

        /// <summary>A titled, tinted box for a handful of lines the user should act on.</summary>
        public static VisualElement Callout(Tone tone, string title, params string[] lines)
        {
            VisualElement callout = WithClass(new VisualElement(), "sbu-callout");
            callout.AddToClassList("sbu-callout--" + ToneClass(tone));
            callout.Add(WithClass(new Label(title), "sbu-callout__title"));
            foreach (string line in lines)
            {
                if (!string.IsNullOrEmpty(line))
                {
                    callout.Add(WithClass(new Label(line), "sbu-callout__line"));
                }
            }

            return callout;
        }

        /// <summary>A headline number over a small caption, for a row of them; the number is handed back to be updated.</summary>
        public static VisualElement Stat(string caption, out Label value)
        {
            VisualElement stat = WithClass(new VisualElement(), "sbu-stat");
            value = WithClass(new Label(), "sbu-stat__value");
            stat.Add(value);
            stat.Add(WithClass(new Label(caption), "sbu-stat__label"));
            return stat;
        }

        /// <summary>A thin progress bar; <see cref="SetMeter"/> moves its fill.</summary>
        public static VisualElement Meter(out VisualElement fill)
        {
            VisualElement meter = WithClass(new VisualElement(), "sbu-meter");
            fill = WithClass(new VisualElement(), "sbu-meter__fill");
            meter.Add(fill);
            return meter;
        }

        public static void SetMeter(VisualElement fill, float fraction, Tone tone)
        {
            fill.style.width = new Length(Mathf.Clamp01(fraction) * 100f, LengthUnit.Percent);
            SetTone(fill, "sbu-meter__fill--", tone);
        }

        /// <summary>Changes a badge made by <see cref="Badge"/> in place, for a value that is refreshed while the window is open.</summary>
        public static void SetBadge(Label badge, string text, Tone tone)
        {
            badge.text = text;
            SetTone(badge, "sbu-badge--", tone);
        }

        public static T WithClass<T>(T element, string className) where T : VisualElement
        {
            element.AddToClassList(className);
            return element;
        }

        private static void SetTone(VisualElement element, string prefix, Tone tone)
        {
            foreach (Tone each in (Tone[])Enum.GetValues(typeof(Tone)))
            {
                element.RemoveFromClassList(prefix + ToneClass(each));
            }

            element.AddToClassList(prefix + ToneClass(tone));
        }

        private static string ToneClass(Tone tone) => tone switch
        {
            Tone.Success => "success",
            Tone.Warning => "warning",
            Tone.Error => "error",
            Tone.Muted => "muted",
            _ => "info"
        };
    }
}
