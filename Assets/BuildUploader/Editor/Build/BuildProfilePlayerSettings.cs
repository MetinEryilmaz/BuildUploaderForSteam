#if UNITY_6000_0_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// Reads the Player Settings a Unity Build Profile overrides (its version and product name), which Unity
    /// does not expose. They live either in a PlayerSettings sub-asset or as YAML lines on the profile.
    /// </summary>
    internal static class BuildProfilePlayerSettings
    {
        private const double CacheSeconds = 2d;

        private static readonly Regex YamlLine = new(@"^\|\s+(?<name>[A-Za-z_][A-Za-z0-9_]*):\s*(?<value>.*)\s*$", RegexOptions.CultureInvariant);

        /// <summary>Recent answers, since the window asks for every row a few times a second and the YAML is read from disk.</summary>
        private static readonly Dictionary<(int, string), (double Time, string Value)> Cache = new();

        public static bool TryGetBundleVersion(BuildProfile profile, out string version) => TryGet(profile, "bundleVersion", out version);

        public static bool TryGetProductName(BuildProfile profile, out string productName) => TryGet(profile, "productName", out productName);

        /// <summary>The target a Build Profile builds, which Unity keeps internal; read from its serialized m_BuildTarget.</summary>
        public static bool TryGetBuildTarget(BuildProfile profile, out BuildTarget target)
        {
            target = BuildTarget.NoTarget;
            if (profile == null)
            {
                return false;
            }

            (int, string) key = (profile.GetHashCode(), "m_BuildTarget");
            double now = EditorApplication.timeSinceStartup;
            if (!Cache.TryGetValue(key, out (double Time, string Value) cached) || now - cached.Time >= CacheSeconds)
            {
                SerializedProperty property = new SerializedObject(profile).FindProperty("m_BuildTarget");
                cached = (now, property != null ? property.intValue.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
                Cache[key] = cached;
            }

            if (cached.Value == null || !int.TryParse(cached.Value, out int raw))
            {
                return false;
            }

            target = (BuildTarget)raw;
            return true;
        }

        private static bool TryGet(BuildProfile profile, string field, out string value)
        {
            value = null;
            if (profile == null)
            {
                return false;
            }

            (int, string) key = (profile.GetHashCode(), field);
            double now = EditorApplication.timeSinceStartup;
            if (Cache.TryGetValue(key, out (double Time, string Value) cached) && now - cached.Time < CacheSeconds)
            {
                value = cached.Value;
                return value != null;
            }

            if (!TryGetFromAsset(profile, field, out value) && !TryGetFromYaml(profile, field, out value))
            {
                value = null;
            }

            Cache[key] = (now, value);
            return value != null;
        }

        private static bool TryGetFromAsset(BuildProfile profile, string field, out string value)
        {
            value = null;
            string path = AssetDatabase.GetAssetPath(profile);
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset is not PlayerSettings settings)
                {
                    continue;
                }

                SerializedProperty property = new SerializedObject(settings).FindProperty(field);
                if (property is { propertyType: SerializedPropertyType.String } && !string.IsNullOrWhiteSpace(property.stringValue))
                {
                    value = property.stringValue.Trim();
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetFromYaml(BuildProfile profile, string field, out string value)
        {
            value = null;
            SerializedProperty lines = new SerializedObject(profile).FindProperty("m_PlayerSettingsYaml.m_Settings");
            if (lines is { isArray: true })
            {
                for (int i = 0; i < lines.arraySize; i++)
                {
                    SerializedProperty element = lines.GetArrayElementAtIndex(i);
                    SerializedProperty line = element.FindPropertyRelative("line") ?? element;
                    if (line.propertyType == SerializedPropertyType.String && TryParse(line.stringValue, field, out value))
                    {
                        return true;
                    }
                }
            }

            string assetPath = AssetDatabase.GetAssetPath(profile);
            string absolute = string.IsNullOrEmpty(assetPath) ? string.Empty : Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
            if (!File.Exists(absolute))
            {
                return false;
            }

            foreach (string raw in File.ReadLines(absolute))
            {
                string line = raw.Trim();
                if (line.StartsWith("- line:", StringComparison.Ordinal))
                {
                    line = line.Substring("- line:".Length).Trim().Trim('\'', '"');
                }

                if (TryParse(line, field, out value))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryParse(string line, string field, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(line))
            {
                return false;
            }

            Match match = YamlLine.Match(line.Trim());
            if (!match.Success || match.Groups["name"].Value != field)
            {
                return false;
            }

            value = match.Groups["value"].Value.Trim().Trim('\'', '"');
            return value.Length > 0;
        }
    }
}
#endif
