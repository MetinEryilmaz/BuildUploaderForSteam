using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Assembly = System.Reflection.Assembly;

namespace BuildUploader
{
    /// <summary>The values a build is stamped with, as BuildInfo reads them from Resources.</summary>
    [Serializable]
    public sealed class BuildInfoData
    {
        public string buildType = string.Empty;
        public uint appId;
        public uint depotId;
        public string version = string.Empty;
        public string platform = string.Empty;
        public string profile = string.Empty;
        public bool development;
        public string builtAt = string.Empty;
        public bool isBuild;
    }

    /// <summary>
    /// Build types in the game: the generated BuildInfo.cs (enum BuildType and class BuildInfo), the data file it
    /// reads, which every build stamps with its own values so nothing recompiles between builds, the build type
    /// play mode acts as, and the project's own enum when it already has one.
    /// </summary>
    public static class BuildTypeSetup
    {
        public const string Folder = "Assets/BuildUploader Generated";
        public const string ScriptPath = Folder + "/BuildInfo.cs";
        public const string AssemblyPath = Folder + "/BuildUploader.Generated.asmdef";
        public const string AssemblyName = "BuildUploader.Generated";
        public const string ResourceName = "BuildUploaderBuildInfo";
        public const string DataPath = Folder + "/Resources/" + ResourceName + ".json";
        private const string Marker = "Build Uploader for Steam";

        private static readonly string[] PredefinedAssemblies = { "Assembly-CSharp", "Assembly-CSharp-firstpass" };
        private static List<(string Key, string Display)> projectEnums;

        public static string AppIdFilePath => Path.Combine(SteamBuildConfig.ProjectFolder, "steam_appid.txt");

        /// <summary>The define a build of a type gets when the config asks for them: BUILD_DEMO, BUILD_RELEASE…</summary>
        public static string DefineFor(string buildType)
        {
            string name = Regex.Replace((buildType ?? string.Empty).Trim().ToUpperInvariant(), "[^A-Z0-9_]+", "_").Trim('_');
            return name.Length == 0 ? string.Empty : "BUILD_" + name;
        }

        /// <summary>An enum stored as "Namespace.Type, Assembly", or null when it is gone.</summary>
        public static Type FindEnum(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            Type type = Type.GetType(key.Trim(), false);
            if (type == null)
            {
                string name = key.Split(',')[0].Trim();
                foreach (Assembly assembly in LoadedAssemblies.All())
                {
                    type = assembly.GetType(name, false);
                    if (type != null)
                    {
                        break;
                    }
                }
            }

            return type is { IsEnum: true } ? type : null;
        }

        public static string KeyOf(Type type) => type == null ? string.Empty : $"{type.FullName}, {type.Assembly.GetName().Name}";

        /// <summary>The C# name of a type, for generated code: global::Namespace.Outer.Type.</summary>
        public static string CSharpName(Type type) => "global::" + type.FullName.Replace('+', '.');

        /// <summary>The public enums in the game's own code (scripts under Assets that go into a player), for the build type picker.</summary>
        public static List<(string Key, string Display)> ProjectEnums(bool reload = false)
        {
            if (projectEnums != null && !reload)
            {
                return projectEnums;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnityEditor.Compilation.Assembly assembly in CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies))
            {
                if (assembly.name != AssemblyName && assembly.sourceFiles.Any(file => file.StartsWith("Assets/", StringComparison.Ordinal)))
                {
                    names.Add(assembly.name);
                }
            }

            projectEnums = new List<(string, string)>();
            foreach (Assembly assembly in LoadedAssemblies.All())
            {
                if (!names.Contains(assembly.GetName().Name))
                {
                    continue;
                }

                foreach (Type type in SafeTypes(assembly))
                {
                    if (type.IsEnum && (type.IsPublic || type.IsNestedPublic) && !IsGenerated(type))
                    {
                        projectEnums.Add((KeyOf(type), type.FullName.Replace('+', '.')));
                    }
                }
            }

            projectEnums.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
            return projectEnums;
        }

        /// <summary>Whether BuildInfo.cs is there and matches the config; empty when it does, otherwise what is out of date.</summary>
        public static string State(SteamBuildConfig config)
        {
            string path = Absolute(ScriptPath);
            if (!File.Exists(path))
            {
                return "not made yet";
            }

            return File.ReadAllText(path) == Code(config) && AssemblyUpToDate(config) ? string.Empty : "out of date";
        }

        /// <summary>
        /// Problems with generating BuildInfo for this config: no build types, an own enum that is gone, or a type of
        /// the same name the game already has, which the namespace setting avoids.
        /// </summary>
        public static List<string> Problems(SteamBuildConfig config)
        {
            var problems = new List<string>();
            if (config.BuildTypeSource == BuildTypeSource.OwnEnum && FindEnum(config.BuildTypeEnum) == null)
            {
                problems.Add(string.IsNullOrWhiteSpace(config.BuildTypeEnum)
                    ? "Pick the enum the build types come from."
                    : $"The enum {config.BuildTypeEnum.Split(',')[0]} is not in the project any more.");
                return problems;
            }

            List<string> names = config.BuildTypeNames();
            if (names.Count == 0)
            {
                problems.Add("There are no build types.");
            }

            if (config.BuildTypeSource == BuildTypeSource.List)
            {
                foreach (string name in names)
                {
                    if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    {
                        problems.Add($"\"{name}\" cannot be an enum value: use letters, digits and _, starting with a letter.");
                    }
                }
            }

            string ns = Namespace(config);
            if (ns.Length > 0 && !Regex.IsMatch(ns, @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$"))
            {
                problems.Add($"\"{ns}\" is not a namespace.");
            }

            if (!config.GenerateBuildInfo)
            {
                return problems;
            }

            var taken = new List<string> { "BuildInfo" };
            if (config.BuildTypeSource == BuildTypeSource.List)
            {
                taken.Add("BuildType");
            }

            foreach (Assembly assembly in LoadedAssemblies.All())
            {
                foreach (Type type in SafeTypes(assembly))
                {
                    if (taken.Contains(type.Name) && (type.Namespace ?? string.Empty) == ns && !type.IsNested && !IsGenerated(type))
                    {
                        string where = ns.Length == 0 ? "the global namespace" : ns;
                        problems.Add($"{assembly.GetName().Name} already has a {type.Name} in {where}; set a namespace for the generated one.");
                    }
                }
            }

            return problems;
        }

        /// <summary>Writes BuildInfo.cs, its assembly definition and its data file. The editor compiles it afterwards.</summary>
        public static bool Generate(SteamBuildConfig config, out string message)
        {
            List<string> problems = Problems(config);
            if (problems.Count > 0)
            {
                message = "BuildInfo.cs not made: " + problems[0];
                return false;
            }

            string before = State(config);
            try
            {
                Directory.CreateDirectory(Absolute(Folder));
                Directory.CreateDirectory(Path.GetDirectoryName(Absolute(DataPath)) ?? Absolute(Folder));
                WriteIfChanged(ScriptPath, Code(config));
                string assembly = AssemblyDefinition(config);
                if (assembly == null)
                {
                    AssetDatabase.DeleteAsset(AssemblyPath);
                }
                else
                {
                    WriteIfChanged(AssemblyPath, assembly);
                }

                if (!File.Exists(Absolute(DataPath)))
                {
                    WriteData(config, PlayModeData(config, PlayModeBuildType(config)));
                }

                AssetDatabase.Refresh();
            }
            catch (Exception exception)
            {
                message = "BuildInfo.cs could not be written: " + exception.Message;
                return false;
            }

            message = before.Length == 0 ? $"{ScriptPath} was already up to date."
                : before == "not made yet" ? $"Made {ScriptPath}; the editor compiles it now."
                : $"Updated {ScriptPath}; the editor compiles it now.";
            return true;
        }

        /// <summary>Stamps the data file BuildInfo reads. Nothing recompiles: it is a text asset in Resources.</summary>
        public static void WriteData(SteamBuildConfig config, BuildInfoData data)
        {
            if (config == null || !config.GenerateBuildInfo || !File.Exists(Absolute(ScriptPath)))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Absolute(DataPath)) ?? Absolute(Folder));
            if (WriteIfChanged(DataPath, JsonUtility.ToJson(data, true)))
            {
                AssetDatabase.ImportAsset(DataPath, ImportAssetOptions.ForceSynchronousImport);
            }
        }

        /// <summary>What BuildInfo says in a build of this profile.</summary>
        public static BuildInfoData BuildData(SteamBuildConfig config, SteamBuildProfile profile, BuildTarget target, string version)
        {
            SteamApp app = config.FindApp(profile.App);
            DepotPlatform? platform = SteamPlatforms.FromTarget(target);
            return new BuildInfoData
            {
                buildType = config.BuildTypeOf(profile),
                appId = app?.AppId ?? 0,
                depotId = app?.DepotIdFor(platform) ?? 0,
                version = version ?? string.Empty,
                platform = SteamPlatforms.Name(platform),
                profile = profile.Label ?? string.Empty,
                development = (profile.Options & BuildOptions.Development) != 0,
                builtAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                isBuild = true
            };
        }

        /// <summary>The build type play mode acts as: the person's pick when it is still a build type, else the first.</summary>
        public static string PlayModeBuildType(SteamBuildConfig config)
        {
            List<string> names = config.BuildTypeNames();
            string picked = SteamBuildUserSettings.instance.PlayModeBuildType;
            return names.Find(name => string.Equals(name, picked, StringComparison.OrdinalIgnoreCase)) ?? (names.Count > 0 ? names[0] : string.Empty);
        }

        /// <summary>What BuildInfo says in play mode: the build type picked, its app, the editor's platform.</summary>
        public static BuildInfoData PlayModeData(SteamBuildConfig config, string buildType)
        {
            SteamApp app = config.AppForBuildType(buildType);
            DepotPlatform platform = SteamPlatforms.Editor;
            return new BuildInfoData
            {
                buildType = buildType ?? string.Empty,
                appId = app?.AppId ?? 0,
                depotId = app?.DepotIdFor(platform) ?? 0,
                version = config.VersionOrPlayerSettings,
                platform = SteamPlatforms.Name(platform),
                profile = "Play mode",
                development = true,
                isBuild = false
            };
        }

        /// <summary>
        /// Makes play mode act as a build type: BuildInfo's data says it, and steam_appid.txt in the project root holds
        /// its app's ID, so Steam starts as that app. Steam keeps the App ID it started with until Unity restarts.
        /// </summary>
        public static bool SetPlayMode(SteamBuildConfig config, string buildType, out string message)
        {
            SteamBuildUserSettings.instance.PlayModeBuildType = buildType ?? string.Empty;
            string type = PlayModeBuildType(config);
            WriteData(config, PlayModeData(config, type));

            SteamApp app = config.AppForBuildType(type);
            if (app is not { AppId: > 0 })
            {
                message = $"Play mode acts as {type}. Its app has no App ID, so steam_appid.txt was left alone.";
                return true;
            }

            string id = app.AppId.ToString(CultureInfo.InvariantCulture);
            bool changed = !File.Exists(AppIdFilePath) || File.ReadAllText(AppIdFilePath).Trim() != id;
            try
            {
                if (changed)
                {
                    File.WriteAllText(AppIdFilePath, id, new UTF8Encoding(false));
                }
            }
            catch (Exception exception)
            {
                message = $"Play mode acts as {type}, but steam_appid.txt could not be written: {exception.Message}";
                return false;
            }

            message = changed
                ? $"Play mode acts as {type}: steam_appid.txt now holds {id} ({app.Name}). Restart Unity before testing Steam: it keeps the App ID it started with."
                : $"Play mode acts as {type} ({app.Name} {id}).";
            return true;
        }

        /// <summary>Puts the data file back to play mode's values, after a batch stamped it for its builds.</summary>
        public static void RestorePlayMode(SteamBuildConfig config)
        {
            if (config != null)
            {
                WriteData(config, PlayModeData(config, PlayModeBuildType(config)));
            }
        }

        /// <summary>The source of BuildInfo.cs for a config.</summary>
        public static string Code(SteamBuildConfig config)
        {
            string ns = Namespace(config);
            Type own = config.BuildTypeSource == BuildTypeSource.OwnEnum ? FindEnum(config.BuildTypeEnum) : null;
            string enumName = own != null ? CSharpName(own) : ns.Length == 0 ? "global::BuildType" : $"global::{ns}.BuildType";
            string indent = ns.Length == 0 ? string.Empty : "    ";
            var code = new StringBuilder();
            code.Append("// <auto-generated>\n")
                .Append($"// Made by {Marker} from the build types on its Settings tab. Changes here are overwritten.\n")
                .Append($"// The values come from Resources/{ResourceName}.json, which the tool writes before every build and when\n")
                .Append("// \"Play mode acts as\" changes, so nothing recompiles between builds.\n")
                .Append("// </auto-generated>\n")
                .Append("using System;\nusing UnityEngine;\n\n");
            if (ns.Length > 0)
            {
                code.Append($"namespace {ns}\n{{\n");
            }

            if (own == null)
            {
                code.Append(indent).Append("/// <summary>What kind of build this is. Made from the Build types list of Build Uploader for Steam.</summary>\n")
                    .Append(indent).Append("public enum BuildType\n").Append(indent).Append("{\n");
                List<string> names = config.BuildTypeNames();
                for (int i = 0; i < names.Count; i++)
                {
                    code.Append(indent).Append("    ").Append(names[i]).Append(i < names.Count - 1 ? ",\n" : "\n");
                }

                code.Append(indent).Append("}\n\n");
            }

            void Line(string text) => code.Append(text.Length == 0 ? "\n" : indent + text + "\n");
            Line("/// <summary>The running build: its build type, Steam app, version and platform, stamped when it was built.</summary>");
            Line("public static class BuildInfo");
            Line("{");
            Line($"    public const string MadeBy = \"{Marker}\";");
            Line("");
            Line("    private static Data data;");
            Line("");
            Line("    /// <summary>The build type this build was made as; in the editor, the one \"Play mode acts as\" picks.</summary>");
            Line($"    public static {enumName} BuildType => Enum.TryParse(Values.buildType, true, out {enumName} type) ? type : default;");
            Line("");
            Line("    /// <summary>The build type as text, as the build types list spells it.</summary>");
            Line("    public static string BuildTypeName => Values.buildType;");
            Line("");
            Line("    /// <summary>The Steam App ID the build was made for: what SteamAPI.RestartAppIfNecessary wants.</summary>");
            Line("    public static uint AppId => Values.appId;");
            Line("");
            Line("    /// <summary>The Steam depot the build goes to.</summary>");
            Line("    public static uint DepotId => Values.depotId;");
            Line("");
            Line("    /// <summary>The version the build was stamped with.</summary>");
            Line("    public static string Version => string.IsNullOrEmpty(Values.version) ? Application.version : Values.version;");
            Line("");
            Line("    /// <summary>Windows, macOS or Linux.</summary>");
            Line("    public static string Platform => Values.platform;");
            Line("");
            Line("    /// <summary>The name of the profile that made the build; \"Play mode\" in the editor.</summary>");
            Line("    public static string Profile => Values.profile;");
            Line("");
            Line("    /// <summary>A development build.</summary>");
            Line("    public static bool IsDevelopment => Values.development;");
            Line("");
            Line("    /// <summary>When the build was made, as an ISO 8601 UTC time; empty in the editor.</summary>");
            Line("    public static string BuiltAt => Values.builtAt;");
            Line("");
            Line("    /// <summary>False in the editor's play mode, true in a build made by Build Uploader for Steam.</summary>");
            Line("    public static bool IsBuild => Values.isBuild;");
            Line("");
            Line("    // Play mode can start without reloading scripts (Enter Play Mode Options): read the values again each time.");
            Line("    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]");
            Line("    private static void ResetOnPlay() => data = null;");
            Line("");
            Line("    private static Data Values");
            Line("    {");
            Line("        get");
            Line("        {");
            Line("            if (data == null)");
            Line("            {");
            Line($"                TextAsset asset = Resources.Load<TextAsset>(\"{ResourceName}\");");
            Line("                data = (asset != null ? JsonUtility.FromJson<Data>(asset.text) : null) ?? new Data();");
            Line("            }");
            Line("");
            Line("            return data;");
            Line("        }");
            Line("    }");
            Line("");
            Line("    [Serializable]");
            Line("    private sealed class Data");
            Line("    {");
            Line("        public string buildType = string.Empty;");
            Line("        public uint appId;");
            Line("        public uint depotId;");
            Line("        public string version = string.Empty;");
            Line("        public string platform = string.Empty;");
            Line("        public string profile = string.Empty;");
            Line("        public bool development;");
            Line("        public string builtAt = string.Empty;");
            Line("        public bool isBuild;");
            Line("    }");
            Line("}");
            if (ns.Length > 0)
            {
                code.Append("}\n");
            }

            return code.ToString();
        }

        /// <summary>
        /// The generated assembly definition: its own assembly when the enum is generated or lives in one, none when
        /// the project's enum is in Assembly-CSharp, which an assembly definition cannot reference.
        /// </summary>
        private static string AssemblyDefinition(SteamBuildConfig config)
        {
            Type own = config.BuildTypeSource == BuildTypeSource.OwnEnum ? FindEnum(config.BuildTypeEnum) : null;
            string reference = string.Empty;
            if (own != null)
            {
                string name = own.Assembly.GetName().Name;
                if (PredefinedAssemblies.Contains(name))
                {
                    return null;
                }

                reference = $"\"{name}\"";
            }

            return "{\n" +
                   $"    \"name\": \"{AssemblyName}\",\n" +
                   $"    \"references\": [{reference}],\n" +
                   "    \"includePlatforms\": [],\n" +
                   "    \"excludePlatforms\": [],\n" +
                   "    \"allowUnsafeCode\": false,\n" +
                   "    \"overrideReferences\": false,\n" +
                   "    \"precompiledReferences\": [],\n" +
                   "    \"autoReferenced\": true,\n" +
                   "    \"defineConstraints\": [],\n" +
                   "    \"versionDefines\": [],\n" +
                   "    \"noEngineReferences\": false\n" +
                   "}\n";
        }

        private static bool AssemblyUpToDate(SteamBuildConfig config)
        {
            string wanted = AssemblyDefinition(config);
            string path = Absolute(AssemblyPath);
            return wanted == null ? !File.Exists(path) : File.Exists(path) && File.ReadAllText(path) == wanted;
        }

        private static string Namespace(SteamBuildConfig config) => (config.BuildInfoNamespace ?? string.Empty).Trim();

        /// <summary>A type BuildInfo.cs made: the BuildInfo class, or an enum in the same assembly as it.</summary>
        private static bool IsGenerated(Type type)
        {
            if (type.Assembly.GetName().Name == AssemblyName)
            {
                return true;
            }

            Type info = type.Name == "BuildInfo" ? type : type.Assembly.GetType(string.IsNullOrEmpty(type.Namespace) ? "BuildInfo" : type.Namespace + ".BuildInfo", false);
            FieldInfo marker = info?.GetField("MadeBy", BindingFlags.Public | BindingFlags.Static);
            return marker != null && marker.IsLiteral && (marker.GetRawConstantValue() as string) == Marker;
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                return exception.Types.Where(type => type != null);
            }
            catch (Exception)
            {
                return Array.Empty<Type>();
            }
        }

        /// <summary>Writes a file under the project when its text differs; true when it did.</summary>
        private static bool WriteIfChanged(string assetPath, string text)
        {
            string path = Absolute(assetPath);
            if (File.Exists(path) && File.ReadAllText(path) == text)
            {
                return false;
            }

            File.WriteAllText(path, text, new UTF8Encoding(false));
            return true;
        }

        private static string Absolute(string assetPath) => Path.GetFullPath(Path.Combine(SteamBuildConfig.ProjectFolder, assetPath));
    }
}
