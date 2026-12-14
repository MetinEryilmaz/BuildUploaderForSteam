using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// Applies a row's source and asset overrides and puts the project back afterwards. Every override is a
    /// key (where the value lives) and a value as text, so the originals of a whole batch can be captured
    /// once, kept in the session across script reloads and written back at the end.
    /// </summary>
    internal static class SteamBuildOverrides
    {
        private const string SourceKind = "src";
        private const string AssetKind = "asset";
        private const string DefinesKind = "defines";
        private const char Separator = '|';
        private const string SeparatorText = "|";

        [Serializable]
        private sealed class Entry
        {
            public string Key;
            public string Value;
        }

        [Serializable]
        private sealed class Snapshot
        {
            public List<Entry> Entries = new();
        }

        /// <summary>Every value the given rows change, as it is in the project now.</summary>
        public static Dictionary<string, string> CaptureOriginals(SteamBuildConfig config, IEnumerable<SteamBuildProfile> profiles)
        {
            var originals = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (SteamBuildProfile profile in profiles)
            {
                foreach (KeyValuePair<string, string> pair in Values(config, profile))
                {
                    if (!originals.ContainsKey(pair.Key) && TryRead(pair.Key, out string current))
                    {
                        originals[pair.Key] = current;
                    }
                }
            }

            return originals;
        }

        /// <summary>The originals with this row's values laid over them, so a value one row changed does not leak into the next.</summary>
        public static Dictionary<string, string> DesiredFor(SteamBuildConfig config, SteamBuildProfile profile, IReadOnlyDictionary<string, string> originals)
        {
            var desired = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in originals)
            {
                desired[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, string> pair in Values(config, profile))
            {
                desired[pair.Key] = pair.Value;
            }

            return desired;
        }

        /// <summary>Writes the values; true when a script changed, so the editor is going to compile.</summary>
        public static bool Apply(IReadOnlyDictionary<string, string> values)
        {
            var sources = new Dictionary<string, List<(string Field, string Value)>>(StringComparer.Ordinal);
            bool assetsChanged = false;
            foreach (KeyValuePair<string, string> pair in values)
            {
                string[] parts = pair.Key.Split(Separator);
                if (parts.Length != 3)
                {
                    continue;
                }

                if (parts[0] == SourceKind)
                {
                    if (!sources.TryGetValue(parts[1], out List<(string, string)> fields))
                    {
                        sources[parts[1]] = fields = new List<(string, string)>();
                    }

                    fields.Add((parts[2], pair.Value));
                }
                else if (parts[0] == AssetKind)
                {
                    assetsChanged |= WriteAsset(parts[1], parts[2], pair.Value);
                }
                else if (parts[0] == DefinesKind)
                {
                    assetsChanged |= WriteDefines(parts[1], pair.Value);
                }
            }

            if (assetsChanged)
            {
                AssetDatabase.SaveAssets();
            }

            bool scriptsChanged = false;
            foreach (KeyValuePair<string, List<(string Field, string Value)>> script in sources)
            {
                scriptsChanged |= WriteSource(script.Key, script.Value);
            }

            return scriptsChanged;
        }

        public static string Serialize(IReadOnlyDictionary<string, string> values)
        {
            var snapshot = new Snapshot();
            foreach (KeyValuePair<string, string> pair in values)
            {
                snapshot.Entries.Add(new Entry { Key = pair.Key, Value = pair.Value });
            }

            return JsonUtility.ToJson(snapshot);
        }

        public static Dictionary<string, string> Deserialize(string json)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(json))
            {
                return values;
            }

            Snapshot snapshot = JsonUtility.FromJson<Snapshot>(json);
            if (snapshot?.Entries == null)
            {
                return values;
            }

            foreach (Entry entry in snapshot.Entries)
            {
                values[entry.Key] = entry.Value;
            }

            return values;
        }

        /// <summary>Overrides that cannot be applied as set up: a missing script, field, asset or property.</summary>
        public static List<string> Problems(SteamBuildProfile profile)
        {
            var problems = new List<string>();
            foreach (SourceFieldOverride source in profile.SourceOverrides)
            {
                if (source.Script == null)
                {
                    problems.Add("A source override has no script.");
                }
                else if (string.IsNullOrWhiteSpace(source.Field))
                {
                    problems.Add($"A source override on {source.Script.name} has no field.");
                }
                else if (!TryRead(SourceKey(source), out _))
                {
                    problems.Add($"{source.Script.name} has no field initialiser \"{source.Field} = …;\".");
                }
            }

            foreach (AssetPropertyOverride asset in profile.AssetOverrides)
            {
                if (asset.Asset == null)
                {
                    problems.Add("An asset override has no asset.");
                }
                else if (new SerializedObject(asset.Asset).FindProperty(asset.Property ?? string.Empty) == null)
                {
                    problems.Add($"{asset.Asset.name} has no property \"{asset.Property}\".");
                }
            }

            return problems;
        }

        /// <summary>
        /// Problems with the config's build value links: a target that is gone, a script without the field's
        /// initialiser, an asset without the property, a value that cannot go into the field.
        /// </summary>
        public static List<string> LinkProblems(SteamBuildConfig config)
        {
            var problems = new List<string>();
            foreach (BuildValueLink link in config.BuildValueLinks)
            {
                if (link == null)
                {
                    continue;
                }

                string what = BuildValueName(link.Value);
                if (link.Target == null)
                {
                    problems.Add($"The link for {what} has no script or asset.");
                }
                else if (string.IsNullOrWhiteSpace(link.Member))
                {
                    problems.Add($"The link for {what} to {link.Target.name} has no field or property.");
                }
                else if (link.Target is MonoScript script)
                {
                    if (!TryReadDeclaration(AssetDatabase.GetAssetPath(script), link.Member.Trim(), out string type, out _))
                    {
                        problems.Add($"{script.name} has no field initialiser \"{link.Member.Trim()} = …;\" for {what}.");
                    }
                    else if (link.Value == BuildValue.BuildType && EnumNames(config, type.TrimEnd('?')) is { } names && Unmatched(config, names) is { Count: > 0 } missing)
                    {
                        problems.Add($"{script.name}.{link.Member.Trim()} is of type {type}, which has no {string.Join(", ", missing)}: builds of that type would not compile.");
                    }
                }
                else if (new SerializedObject(link.Target).FindProperty(link.Member.Trim()) is not { } property)
                {
                    problems.Add($"{link.Target.name} has no property \"{link.Member.Trim()}\" for {what}.");
                }
                else if (link.Value == BuildValue.BuildType && property.propertyType == SerializedPropertyType.Enum && Unmatched(config, property.enumNames) is { Count: > 0 } missing)
                {
                    problems.Add($"{link.Target.name}.{link.Member.Trim()} has no {string.Join(", ", missing)}: builds of that type would leave it as it is.");
                }
            }

            return problems;
        }

        public static string BuildValueName(BuildValue value) => value switch
        {
            BuildValue.BuildType => "the build type",
            BuildValue.AppId => "the App ID",
            BuildValue.DepotId => "the depot ID",
            BuildValue.Version => "the version",
            BuildValue.Platform => "the platform",
            BuildValue.ProfileLabel => "the profile name",
            _ => "development"
        };

        /// <summary>A build value of a profile as text: Release, 480, 0.3.0, Windows, true.</summary>
        public static string BuildValueText(SteamBuildConfig config, SteamBuildProfile profile, BuildValue value)
        {
            SteamApp app = config.FindApp(profile.App);
            switch (value)
            {
                case BuildValue.BuildType:
                    return config.BuildTypeOf(profile);
                case BuildValue.AppId:
                    return (app?.AppId ?? 0).ToString(CultureInfo.InvariantCulture);
                case BuildValue.DepotId:
                    return (app?.DepotIdFor(profile.Platform) ?? 0).ToString(CultureInfo.InvariantCulture);
                case BuildValue.Version:
                    return config.VersionFor(profile);
                case BuildValue.Platform:
                    return SteamPlatforms.Name(profile.Platform);
                case BuildValue.ProfileLabel:
                    return profile.Label ?? string.Empty;
                default:
                    return (profile.Options & BuildOptions.Development) != 0 ? "true" : "false";
            }
        }

        private static IEnumerable<KeyValuePair<string, string>> Values(SteamBuildConfig config, SteamBuildProfile profile)
        {
            foreach (BuildValueLink link in config.BuildValueLinks)
            {
                if (link?.Target == null || string.IsNullOrWhiteSpace(link.Member))
                {
                    continue;
                }

                string member = link.Member.Trim();
                string text = BuildValueText(config, profile, link.Value);
                if (link.Target is MonoScript script)
                {
                    string path = AssetDatabase.GetAssetPath(script);
                    if (TryReadDeclaration(path, member, out string type, out _))
                    {
                        yield return new KeyValuePair<string, string>(string.Join(SeparatorText, SourceKind, path, member), CSharpValue(config, link.Value, text, type));
                    }
                }
                else
                {
                    string id = GlobalObjectId.GetGlobalObjectIdSlow(link.Target).ToString();
                    yield return new KeyValuePair<string, string>(string.Join(SeparatorText, AssetKind, id, member), AssetValue(config, link, text));
                }
            }

#if UNITY_6000_0_OR_NEWER
            if (config.BuildTypeDefines && profile.UnityBuildProfile != null)
            {
                string id = GlobalObjectId.GetGlobalObjectIdSlow(profile.UnityBuildProfile).ToString();
                yield return new KeyValuePair<string, string>(string.Join(SeparatorText, DefinesKind, id, "scriptingDefines"),
                    string.Join(";", DefinesWith(config, profile.UnityBuildProfile.scriptingDefines, BuildTypeSetup.DefineFor(config.BuildTypeOf(profile)))));
            }
#endif

            foreach (SourceFieldOverride source in profile.SourceOverrides)
            {
                if (source.Script != null && !string.IsNullOrWhiteSpace(source.Field))
                {
                    yield return new KeyValuePair<string, string>(SourceKey(source), source.Value ?? string.Empty);
                }
            }

            foreach (AssetPropertyOverride asset in profile.AssetOverrides)
            {
                if (asset.Asset != null && !string.IsNullOrWhiteSpace(asset.Property))
                {
                    string id = GlobalObjectId.GetGlobalObjectIdSlow(asset.Asset).ToString();
                    yield return new KeyValuePair<string, string>(string.Join(SeparatorText, AssetKind, id, asset.Property.Trim()), asset.Value ?? string.Empty);
                }
            }
        }

        private static string SourceKey(SourceFieldOverride source)
        {
            return string.Join(SeparatorText, SourceKind, AssetDatabase.GetAssetPath(source.Script), source.Field.Trim());
        }

        private static bool TryRead(string key, out string value)
        {
            value = null;
            string[] parts = key.Split(Separator);
            if (parts.Length != 3)
            {
                return false;
            }

            if (parts[0] == SourceKind)
            {
                string path = ToAbsolute(parts[1]);
                if (!File.Exists(path))
                {
                    return false;
                }

                Match match = DeclarationPattern(parts[2]).Match(File.ReadAllText(path));
                if (!match.Success)
                {
                    return false;
                }

                value = match.Groups["value"].Value.Trim();
                return true;
            }

            if (parts[0] == AssetKind && TryFindProperty(parts[1], parts[2], out SerializedObject _, out SerializedProperty property))
            {
                value = ReadProperty(property);
                return value != null;
            }

#if UNITY_6000_0_OR_NEWER
            if (parts[0] == DefinesKind && TryFindBuildProfile(parts[1], out UnityEditor.Build.Profile.BuildProfile buildProfile))
            {
                value = string.Join(";", buildProfile.scriptingDefines ?? Array.Empty<string>());
                return true;
            }
#endif

            return false;
        }

        /// <summary>The declared type and value of a field initialiser in a script, such as appBuildType and appBuildType.Dev.</summary>
        internal static bool TryReadDeclaration(string assetPath, string field, out string type, out string value)
        {
            type = value = null;
            string path = ToAbsolute(assetPath ?? string.Empty);
            if (string.IsNullOrEmpty(assetPath) || !File.Exists(path))
            {
                return false;
            }

            Match match = DeclarationPattern(field).Match(File.ReadAllText(path));
            if (!match.Success)
            {
                return false;
            }

            string[] head = match.Groups["head"].Value.Split(new[] { ' ', '\t', '=' }, StringSplitOptions.RemoveEmptyEntries);
            type = head.Length >= 2 ? head[head.Length - 2] : string.Empty;
            value = match.Groups["value"].Value.Trim();
            return true;
        }

        /// <summary>What a link writes for a profile, as a line to show: "Release writes AppConfig.cs: BuildType = global::appBuildType.Release".</summary>
        internal static string DescribeLink(SteamBuildConfig config, SteamBuildProfile profile, BuildValueLink link)
        {
            if (profile == null || link?.Target == null || string.IsNullOrWhiteSpace(link.Member))
            {
                return string.Empty;
            }

            string member = link.Member.Trim();
            string text = BuildValueText(config, profile, link.Value);
            if (link.Target is MonoScript script)
            {
                return TryReadDeclaration(AssetDatabase.GetAssetPath(script), member, out string type, out _)
                    ? $"{profile.Label} writes {script.name}.cs: {member} = {CSharpValue(config, link.Value, text, type)};  (scripts recompile)"
                    : string.Empty;
            }

            return new SerializedObject(link.Target).FindProperty(member) != null
                ? $"{profile.Label} sets {link.Target.name}: {member} = {AssetValue(config, link, text)}  (no recompile)"
                : string.Empty;
        }

        /// <summary>The fields with an initialiser in a script, or the simple properties of an asset: what a link can write.</summary>
        internal static List<(string Name, string Type)> Members(Object target)
        {
            var members = new List<(string, string)>();
            if (target is MonoScript script)
            {
                string path = ToAbsolute(AssetDatabase.GetAssetPath(script));
                if (!File.Exists(path))
                {
                    return members;
                }

                var declaration = new Regex(
                    @"^[ \t]*(?:\[[^\]\r\n]*\][ \t]*)*(?:(?:public|private|protected|internal|static|const|readonly|new)[ \t]+)+(?<type>[\w<>\[\],.?]+)[ \t]+(?<name>\w+)[ \t]*=(?!>)[^;\r\n]+;",
                    RegexOptions.Multiline | RegexOptions.CultureInvariant);
                foreach (Match match in declaration.Matches(File.ReadAllText(path)))
                {
                    members.Add((match.Groups["name"].Value, match.Groups["type"].Value));
                }

                return members;
            }

            if (target == null)
            {
                return members;
            }

            SerializedProperty iterator = new SerializedObject(target).GetIterator();
            bool enter = true;
            while (iterator.NextVisible(enter))
            {
                enter = iterator.propertyType == SerializedPropertyType.Generic && !iterator.isArray;
                if (iterator.propertyPath == "m_Script")
                {
                    continue;
                }

                switch (iterator.propertyType)
                {
                    case SerializedPropertyType.Boolean:
                    case SerializedPropertyType.Integer:
                    case SerializedPropertyType.Float:
                    case SerializedPropertyType.String:
                    case SerializedPropertyType.Enum:
                        members.Add((iterator.propertyPath, iterator.propertyType.ToString().ToLowerInvariant()));
                        break;
                }
            }

            return members;
        }

        /// <summary>A build value as C# for a field of the declared type: a quoted string, a number, true, or an enum member.</summary>
        private static string CSharpValue(SteamBuildConfig config, BuildValue value, string text, string declaredType)
        {
            string type = declaredType.TrimEnd('?');
            if (type == "string" || type == "String" || type == "System.String")
            {
                return Quote(text);
            }

            if (value == BuildValue.BuildType)
            {
                if (IsInteger(type))
                {
                    return config.BuildTypeNames().FindIndex(name => name == text).ToString(CultureInfo.InvariantCulture);
                }

                if (text.Length == 0)
                {
                    return "default";
                }

                // The field's own type, as the script spells it, so the value is of that type whatever it is called.
                string[] names = EnumNames(config, type);
                string member = names?.FirstOrDefault(name => string.Equals(name, text, StringComparison.OrdinalIgnoreCase)) ?? text;
                return $"{type}.{member}";
            }

            return value switch
            {
                BuildValue.AppId or BuildValue.DepotId => text,
                BuildValue.Development => text,
                _ => Quote(text)
            };
        }

        /// <summary>A build value for an asset property: an enum's name, or its index for an integer property.</summary>
        private static string AssetValue(SteamBuildConfig config, BuildValueLink link, string text)
        {
            if (link.Value != BuildValue.BuildType)
            {
                return text;
            }

            SerializedProperty property = new SerializedObject(link.Target).FindProperty(link.Member.Trim());
            return property is { propertyType: SerializedPropertyType.Integer }
                ? config.BuildTypeNames().FindIndex(name => name == text).ToString(CultureInfo.InvariantCulture)
                : text;
        }

        /// <summary>
        /// The values of the enum a script declares a field as, found by its name: the project's own build type
        /// enum, the generated BuildType, or any enum of that name. Null when it is not an enum the editor knows.
        /// </summary>
        private static string[] EnumNames(SteamBuildConfig config, string declaredType)
        {
            string name = declaredType.Substring(declaredType.LastIndexOf('.') + 1);
            Type own = config.BuildTypeSource == BuildTypeSource.OwnEnum ? BuildTypeSetup.FindEnum(config.BuildTypeEnum) : null;
            if (own != null && own.Name == name)
            {
                return Enum.GetNames(own);
            }

            List<Type> found = TypeCache.GetTypesDerivedFrom<Enum>()
                .Where(type => type.Name == name && !type.IsGenericType && (type.FullName ?? string.Empty).Replace('+', '.').EndsWith(declaredType, StringComparison.Ordinal))
                .ToList();
            Type match = found.FirstOrDefault(type => type.Assembly.GetName().Name == BuildTypeSetup.AssemblyName)
                         ?? found.FirstOrDefault(type => !(type.Namespace ?? string.Empty).StartsWith("Unity", StringComparison.Ordinal))
                         ?? found.FirstOrDefault();
            if (match != null)
            {
                return Enum.GetNames(match);
            }

            return name == "BuildType" && config.GenerateBuildInfo ? config.BuildTypeNames().ToArray() : null;
        }

        /// <summary>The build types an enum has no value for, matched without case: builds of those types cannot write it.</summary>
        private static List<string> Unmatched(SteamBuildConfig config, IEnumerable<string> names) =>
            config.BuildTypeNames().Where(type => !names.Any(name => string.Equals(name, type, StringComparison.OrdinalIgnoreCase))).ToList();

        private static bool IsInteger(string type) =>
            type is "int" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte" or "sbyte" or "Int32" or "UInt32" or "Int64" or "System.Int32";

        private static string Quote(string text) => "\"" + (text ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>A Build Profile's defines with the build type defines swapped for this build's: the others removed, its own added.</summary>
        private static List<string> DefinesWith(SteamBuildConfig config, IEnumerable<string> defines, string own)
        {
            var typeDefines = new HashSet<string>(config.BuildTypeNames().Select(BuildTypeSetup.DefineFor), StringComparer.Ordinal);
            List<string> result = (defines ?? Array.Empty<string>()).Where(define => !string.IsNullOrWhiteSpace(define) && !typeDefines.Contains(define.Trim())).ToList();
            if (own.Length > 0)
            {
                result.Add(own);
            }

            return result;
        }

        private static bool WriteDefines(string objectId, string value)
        {
#if UNITY_6000_0_OR_NEWER
            if (!TryFindBuildProfile(objectId, out UnityEditor.Build.Profile.BuildProfile profile))
            {
                Debug.LogWarning($"[BuildUploader] Build Profile not found for its build type define: {objectId}");
                return false;
            }

            string[] wanted = (value ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            if ((profile.scriptingDefines ?? Array.Empty<string>()).SequenceEqual(wanted))
            {
                return false;
            }

            profile.scriptingDefines = wanted;
            EditorUtility.SetDirty(profile);
            return true;
#else
            return false;
#endif
        }

#if UNITY_6000_0_OR_NEWER
        private static bool TryFindBuildProfile(string objectId, out UnityEditor.Build.Profile.BuildProfile profile)
        {
            profile = null;
            if (GlobalObjectId.TryParse(objectId, out GlobalObjectId id))
            {
                profile = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as UnityEditor.Build.Profile.BuildProfile;
            }

            return profile != null;
        }
#endif

        /// <summary>A field declaration with at least one modifier, so an assignment in a method body never matches.</summary>
        private static Regex DeclarationPattern(string field)
        {
            return new Regex(
                @"^(?<head>[ \t]*(?:\[[^\]\r\n]*\][ \t]*)*(?:(?:public|private|protected|internal|static|const|readonly|new)[ \t]+)+[\w<>\[\],.?]+[ \t]+"
                + Regex.Escape(field)
                + @"[ \t]*=[ \t]*)(?<value>[^;\r\n]+)(?<tail>;.*)$",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
        }

        private static bool WriteSource(string assetPath, List<(string Field, string Value)> fields)
        {
            string absolute = ToAbsolute(assetPath);
            if (!File.Exists(absolute))
            {
                Debug.LogWarning($"[BuildUploader] Script not found for a source override: {assetPath}");
                return false;
            }

            string original = File.ReadAllText(absolute);
            string updated = original;
            foreach ((string field, string value) in fields)
            {
                Regex pattern = DeclarationPattern(field);
                if (!pattern.IsMatch(updated))
                {
                    Debug.LogWarning($"[BuildUploader] No initialiser for '{field}' in {assetPath}.");
                    continue;
                }

                updated = pattern.Replace(updated, match => match.Groups["head"].Value + value + match.Groups["tail"].Value, 1);
            }

            if (updated == original)
            {
                return false;
            }

            File.WriteAllText(absolute, updated);
            AssetDatabase.ImportAsset(assetPath);
            return true;
        }

        private static bool WriteAsset(string objectId, string propertyPath, string value)
        {
            if (!TryFindProperty(objectId, propertyPath, out SerializedObject serialized, out SerializedProperty property))
            {
                Debug.LogWarning($"[BuildUploader] Asset override target not found: {objectId} {propertyPath}");
                return false;
            }

            if (ReadProperty(property) == value)
            {
                return false;
            }

            if (!WriteProperty(property, value))
            {
                Debug.LogWarning($"[BuildUploader] Could not set {propertyPath} on {serialized.targetObject.name} to '{value}'.");
                return false;
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(serialized.targetObject);
            return true;
        }

        private static bool TryFindProperty(string objectId, string propertyPath, out SerializedObject serialized, out SerializedProperty property)
        {
            serialized = null;
            property = null;
            if (!GlobalObjectId.TryParse(objectId, out GlobalObjectId id))
            {
                return false;
            }

            Object target = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            if (target == null)
            {
                return false;
            }

            serialized = new SerializedObject(target);
            property = serialized.FindProperty(propertyPath);
            return property != null;
        }

        private static string ReadProperty(SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Boolean:
                    return property.boolValue ? "true" : "false";
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                    return property.longValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.Float:
                    return property.doubleValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.String:
                    return property.stringValue;
                case SerializedPropertyType.Enum:
                    return property.enumValueIndex >= 0 && property.enumValueIndex < property.enumNames.Length
                        ? property.enumNames[property.enumValueIndex]
                        : property.intValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.ObjectReference:
                    return property.objectReferenceValue != null ? AssetDatabase.GetAssetPath(property.objectReferenceValue) : string.Empty;
                default:
                    return null;
            }
        }

        private static bool WriteProperty(SerializedProperty property, string value)
        {
            string text = (value ?? string.Empty).Trim();
            switch (property.propertyType)
            {
                case SerializedPropertyType.Boolean:
                    if (text == "1" || text == "0")
                    {
                        property.boolValue = text == "1";
                        return true;
                    }

                    if (bool.TryParse(text, out bool flag))
                    {
                        property.boolValue = flag;
                        return true;
                    }

                    return false;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number))
                    {
                        property.longValue = number;
                        return true;
                    }

                    return false;
                case SerializedPropertyType.Float:
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double real))
                    {
                        property.doubleValue = real;
                        return true;
                    }

                    return false;
                case SerializedPropertyType.String:
                    property.stringValue = value ?? string.Empty;
                    return true;
                case SerializedPropertyType.Enum:
                    int index = Array.FindIndex(property.enumNames, name => string.Equals(name, text, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0)
                    {
                        property.enumValueIndex = index;
                        return true;
                    }

                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
                    {
                        property.intValue = raw;
                        return true;
                    }

                    return false;
                case SerializedPropertyType.ObjectReference:
                    if (text.Length == 0)
                    {
                        property.objectReferenceValue = null;
                        return true;
                    }

                    string path = text.StartsWith("Assets", StringComparison.Ordinal) || text.StartsWith("Packages", StringComparison.Ordinal)
                        ? text
                        : AssetDatabase.GUIDToAssetPath(text);
                    Object reference = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Object>(path);
                    if (reference == null)
                    {
                        return false;
                    }

                    property.objectReferenceValue = reference;
                    return true;
                default:
                    return false;
            }
        }

        private static string ToAbsolute(string assetPath) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
    }
}
