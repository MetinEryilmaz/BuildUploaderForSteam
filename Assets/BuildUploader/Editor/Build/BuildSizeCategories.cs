using System;
using System.Collections.Generic;
using System.IO;

namespace BuildUploader
{
    /// <summary>A share of a build: a group of its files or a type of source asset, with what it weighs.</summary>
    public sealed class SizeCategory
    {
        public string Name = string.Empty;
        public long Bytes;
        public int Count;
    }

    /// <summary>
    /// Sorts a report's entries into groups people recognise: the build's files into game content, code, engine
    /// and so on, and the source assets into textures, models, audio and so on. Works for Windows, macOS and
    /// Linux players alike, by the folders Unity puts things in.
    /// </summary>
    public static class BuildSizeCategories
    {
        public const string GameContent = "Game content";
        public const string Code = "Code";
        public const string Engine = "Engine";
        public const string Plugins = "Plugins";
        public const string StreamingAssets = "Streaming assets";
        public const string Other = "Other";

        /// <summary>The groups of build files, in the order they are drawn.</summary>
        public static readonly string[] FileGroups = { GameContent, Code, Engine, Plugins, StreamingAssets, Other };

        /// <summary>The types of source asset, in the order they are drawn.</summary>
        public static readonly string[] AssetTypes =
            { "Textures", "Models", "Shaders", "Audio", "Video", "Fonts", "Animation", "Materials", "Prefabs and scenes", "Scripts", Other };

        private static readonly Dictionary<string, string> TypeByExtension = new(StringComparer.OrdinalIgnoreCase);

        static BuildSizeCategories()
        {
            Map("Textures", "png", "jpg", "jpeg", "tif", "tiff", "tga", "psd", "exr", "hdr", "bmp", "gif", "iff", "pict", "dds", "cubemap", "rendertexture", "spriteatlas", "spriteatlasv2");
            Map("Models", "fbx", "obj", "blend", "dae", "3ds", "max", "ma", "mb", "mesh", "lxo", "dxf", "skp");
            Map("Shaders", "shader", "shadergraph", "shadersubgraph", "compute", "hlsl", "cginc", "shadervariants", "raytrace");
            Map("Audio", "wav", "mp3", "ogg", "aif", "aiff", "flac", "mod", "it", "xm", "s3m", "mixer");
            Map("Video", "mp4", "mov", "webm", "avi", "m4v", "mpg", "mpeg", "ogv", "vp8", "wmv", "asf", "dv");
            Map("Fonts", "ttf", "otf", "ttc", "fnt", "fontsettings");
            Map("Animation", "anim", "controller", "overridecontroller", "mask", "playable", "signal");
            Map("Materials", "mat", "physicmaterial", "physicsmaterial2d", "terrainlayer");
            Map("Prefabs and scenes", "prefab", "unity");
            Map("Scripts", "cs", "dll", "asmdef", "asmref", "js", "jslib", "so", "dylib", "bundle", "a");
        }

        /// <summary>Which group a build file falls in, by its path inside the build folder.</summary>
        public static string FileGroup(string path)
        {
            string p = "/" + (path ?? string.Empty).Replace('\\', '/');
            string name = Path.GetFileName(p);
            if (Has(p, "/StreamingAssets/"))
            {
                return StreamingAssets;
            }

            if (Has(p, "/Plugins/") || Has(p, "/PlugIns/"))
            {
                return Plugins;
            }

            if (Has(p, "/Managed/") || Has(p, "/il2cpp_data/") || name.StartsWith("GameAssembly", StringComparison.OrdinalIgnoreCase))
            {
                return Code;
            }

            if (name.StartsWith("UnityPlayer", StringComparison.OrdinalIgnoreCase) || name.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("baselib", StringComparison.OrdinalIgnoreCase) || Has(p, "/MonoBleedingEdge/") || Has(p, "/D3D12/") || Has(p, "/Frameworks/") ||
                name.Equals("unity default resources", StringComparison.OrdinalIgnoreCase) || name.Equals("unity_builtin_extra", StringComparison.OrdinalIgnoreCase))
            {
                return Engine;
            }

            if (Has(p, "_Data/") || Has(p, "/Contents/Resources/Data/"))
            {
                return GameContent;
            }

            return Other;
        }

        /// <summary>Which type a source asset is, by its extension; Unity's built-in meshes and textures count as theirs.</summary>
        public static string AssetType(string path)
        {
            path ??= string.Empty;
            if (path.StartsWith("Built-in Mesh", StringComparison.OrdinalIgnoreCase))
            {
                return "Models";
            }

            if (path.StartsWith("Built-in Texture", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Built-in Sprite", StringComparison.OrdinalIgnoreCase))
            {
                return "Textures";
            }

            if (path.StartsWith("Built-in Shader", StringComparison.OrdinalIgnoreCase))
            {
                return "Shaders";
            }

            string extension = Path.GetExtension(path).TrimStart('.');
            return TypeByExtension.TryGetValue(extension, out string type) ? type : Other;
        }

        /// <summary>The build's files by group, largest first, leaving out empty groups.</summary>
        public static List<SizeCategory> ByFileGroup(List<BuildSizeReportEntry> files) => Group(files, FileGroup, FileGroups);

        /// <summary>The source assets by type, largest first, leaving out empty types.</summary>
        public static List<SizeCategory> ByAssetType(List<BuildSizeReportEntry> packed) => Group(packed, AssetType, AssetTypes);

        /// <summary>Both builds' shares side by side, in the order of the larger build, with any group either has.</summary>
        public static List<(string Name, long Bytes, long OtherBytes)> Pair(List<SizeCategory> current, List<SizeCategory> other, string[] order)
        {
            var bytes = new Dictionary<string, long>();
            var otherBytes = new Dictionary<string, long>();
            current.ForEach(category => bytes[category.Name] = category.Bytes);
            other.ForEach(category => otherBytes[category.Name] = category.Bytes);
            var pairs = new List<(string Name, long Bytes, long OtherBytes)>();
            foreach (string name in order)
            {
                bytes.TryGetValue(name, out long a);
                otherBytes.TryGetValue(name, out long b);
                if (a != 0 || b != 0)
                {
                    pairs.Add((name, a, b));
                }
            }

            pairs.Sort((x, y) => Math.Max(y.Bytes, y.OtherBytes).CompareTo(Math.Max(x.Bytes, x.OtherBytes)));
            return pairs;
        }

        private static List<SizeCategory> Group(List<BuildSizeReportEntry> entries, Func<string, string> classify, string[] order)
        {
            var byName = new Dictionary<string, SizeCategory>();
            foreach (string name in order)
            {
                byName[name] = new SizeCategory { Name = name };
            }

            foreach (BuildSizeReportEntry entry in entries)
            {
                SizeCategory category = byName[classify(entry.Path)];
                category.Bytes += entry.Bytes;
                category.Count++;
            }

            var groups = new List<SizeCategory>();
            foreach (string name in order)
            {
                if (byName[name].Count > 0)
                {
                    groups.Add(byName[name]);
                }
            }

            groups.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return groups;
        }

        private static bool Has(string path, string part) => path.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        private static void Map(string type, params string[] extensions)
        {
            foreach (string extension in extensions)
            {
                TypeByExtension[extension] = type;
            }
        }
    }
}
