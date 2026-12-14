using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>
    /// The package's own files, found by their GUIDs first, so the tool still finds them after the package folder or
    /// its files were renamed or moved. An update imported over 1.1 keeps the files of 1.1 where they were, under
    /// their old names (SteamBuildUploader...).
    /// </summary>
    internal static class PackageFiles
    {
        public const string AssemblyName = "BuildUploader.Editor";
        public const string AssemblyGuid = "98bff18189c26ff4cb6433b2c81986f2";
        public const string StyleSheetGuid = "e1fa1159bb3e40a4b905ae132d3b680b";
        public const string LogoGuid = "fad1676c798804d41a8ccd8d3a45342f";
        public const string SmallGuid = "3b771a4b172a8f64d8787b2239db1281";
        public const string Small2xGuid = "7c3e637a69647e84e82a1216f57ac01e";
        public const string DarkSmallGuid = "519e4953740e7d94b859043be147ce70";
        public const string DarkSmall2xGuid = "58e81ac3cb53a7a4a9dc26eb2ce4dece";

        /// <summary>The asset path of one of the package's files, or empty when it is not in the project.</summary>
        public static string PathOf(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(path) && AssetDatabase.LoadMainAssetAtPath(path) != null ? path : string.Empty;
        }

        /// <summary>The package's assembly definition, by GUID, then by the assembly's name. Empty when not found.</summary>
        public static string AssemblyDefinition
        {
            get
            {
                string path = PathOf(AssemblyGuid);
                if (string.IsNullOrEmpty(path))
                {
                    path = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(AssemblyName) ?? string.Empty;
                }

                return path.Replace('\\', '/');
            }
        }

        /// <summary>The package folder: the one holding the Editor folder that holds the assembly definition. Empty when not found.</summary>
        public static string Folder
        {
            get
            {
                string asmdef = AssemblyDefinition;
                return string.IsNullOrEmpty(asmdef)
                    ? string.Empty
                    : Path.GetDirectoryName(Path.GetDirectoryName(asmdef))?.Replace('\\', '/') ?? string.Empty;
            }
        }
    }

    /// <summary>
    /// The tool's icon: one-colour greys for the toolbar and window tabs (light for Unity's dark skin, dark for the
    /// light skin), and a coloured badge for the windows themselves.
    /// </summary>
    internal static class Icons
    {
        private static readonly Dictionary<string, Texture2D> Loaded = new();

        /// <summary>16-point icon for the toolbar and window tabs, in the editor skin's grey, sharp on high-DPI screens.</summary>
        public static Texture2D Small
        {
            get
            {
                bool sharp = EditorGUIUtility.pixelsPerPoint > 1.25f;
                return EditorGUIUtility.isProSkin
                    ? Load(sharp ? PackageFiles.DarkSmall2xGuid : PackageFiles.DarkSmallGuid)
                    : Load(sharp ? PackageFiles.Small2xGuid : PackageFiles.SmallGuid);
            }
        }

        /// <summary>The coloured 256-pixel badge, with box-filtered mipmaps so it stays smooth from 20 px up; use <see cref="Small"/> below that.</summary>
        public static Texture2D Logo => Load(PackageFiles.LogoGuid);

        private static Texture2D Load(string guid)
        {
            if (Loaded.TryGetValue(guid, out Texture2D texture) && texture != null)
            {
                return texture;
            }

            string path = PackageFiles.PathOf(guid);
            texture = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Loaded[guid] = texture;
            return texture;
        }
    }
}
