using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// A method called at a point of a batch, picked the way a UnityEvent's is: a target, then one of its
    /// methods, then a value for each parameter. The target is either a C# script, whose public static methods
    /// can be called, or an asset (a ScriptableObject, a prefab or one of its components), whose public
    /// methods are called on that asset. A parameter of type <see cref="BuildActionContext"/> is filled in by
    /// the tool. A method that returns <c>false</c>, or throws, stops the batch.
    /// </summary>
    [Serializable]
    public sealed class BuildAction
    {
        public bool Enabled = true;

        [Tooltip("A C# script, whose public static methods can be called, or an asset, whose public methods are called on it.")]
        public Object Target;

        public string Method = string.Empty;

        [Tooltip("The method's parameter types, comma-separated, telling overloads apart.")]
        public string Parameters = string.Empty;

        public List<BuildActionArgument> Arguments = new();
    }

    /// <summary>One parameter's value: as text for strings, numbers, bools, enums, vectors and colours, as a reference for objects.</summary>
    [Serializable]
    public sealed class BuildActionArgument
    {
        public string Value = string.Empty;
        public Object Object;
    }

    public enum BuildActionStage
    {
        BeforeBatch,
        BeforeBuild,
        AfterBuild,
        AfterBatch
    }

    /// <summary>
    /// What an action is told about the batch. Declare a parameter of this type and the tool passes it; it is
    /// never typed into the window.
    /// </summary>
    public sealed class BuildActionContext
    {
        public BuildActionStage Stage { get; internal set; }

        public SteamBuildConfig Config { get; internal set; }

        /// <summary>The row being built; null before and after the batch.</summary>
        public SteamBuildProfile Profile { get; internal set; }

        /// <summary>The Steam app the row uploads to; null before and after the batch.</summary>
        public SteamApp App { get; internal set; }

        /// <summary>The row's build type, such as Release or Demo; empty before and after the batch.</summary>
        public string BuildType { get; internal set; } = string.Empty;

        /// <summary>The App ID the row uploads to; 0 before and after the batch.</summary>
        public uint AppId { get; internal set; }

        /// <summary>The depot the row uploads to: its app's depot for the platform built; 0 when there is none.</summary>
        public uint DepotId { get; internal set; }

        /// <summary>The platform built: Windows, macOS or Linux; empty before and after the batch.</summary>
        public string Platform { get; internal set; } = string.Empty;

        public string Version { get; internal set; } = string.Empty;

        public BuildTarget Target { get; internal set; }

        /// <summary>The build's folder: where it is going before the build, where it is after.</summary>
        public string BuildFolder { get; internal set; } = string.Empty;

        /// <summary>The player's executable (or .app) inside <see cref="BuildFolder"/>.</summary>
        public string PlayerPath { get; internal set; } = string.Empty;

        /// <summary>Unity's report of the build; set after a build only.</summary>
        public BuildReport Report { get; internal set; }

        /// <summary>After the batch: whether every build in it succeeded.</summary>
        public bool Succeeded { get; internal set; }

        /// <summary>After the batch: the folders it built, in order.</summary>
        public IReadOnlyList<string> BuildFolders { get; internal set; } = Array.Empty<string>();

        public override string ToString() =>
            Profile != null ? $"{Stage} {Profile.Label} ({Target}) → {BuildFolder}" : $"{Stage} ({(Succeeded ? "succeeded" : "not succeeded")}, {BuildFolders.Count} builds)";
    }
}
