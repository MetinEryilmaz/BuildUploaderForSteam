using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>
    /// What a build was made for, written into its folder by the batch: the app and depot it uploads to, its
    /// version and row. The folder can then be renamed or sorted freely; it is recognised by this file.
    /// </summary>
    [Serializable]
    public sealed class SteamBuildManifest
    {
        public string Label = string.Empty;
        public string Suffix = string.Empty;
        public string Version = string.Empty;
        public string ProductName = string.Empty;
        public string AppName = string.Empty;
        public uint AppId;
        public uint DepotId;

        /// <summary>The build type it was made as, such as Release or Demo; empty in builds made before 1.2.</summary>
        public string BuildType = string.Empty;

        /// <summary>Windows, macOS or Linux; empty in builds made before 1.2, whose platform comes from <see cref="Target"/>.</summary>
        public string Platform = string.Empty;

        public string Target = string.Empty;
        public string Executable = string.Empty;
        public bool Development;
        public string BuiltAt = string.Empty;

        /// <summary>When the build was deleted and only its report kept; empty while the build is there.</summary>
        public string ReportKeptAt = string.Empty;

        /// <summary>"Steam" for a depot version downloaded from Steam instead of built here; empty for a build a batch made.</summary>
        public string Source = string.Empty;

        /// <summary>For a download: the depot version (manifest ID) it is.</summary>
        public string SteamManifestId = string.Empty;

        /// <summary>For a download: the Steam build it was picked from, when known.</summary>
        public string SteamBuildId = string.Empty;

        /// <summary>For a download: the branch that build was live on when picked, when known.</summary>
        public string SteamBranch = string.Empty;

        /// <summary>For a download: that Steam build's description on Steamworks, when known.</summary>
        public string SteamDescription = string.Empty;

        /// <summary>For a download: the version of the release it was fetched to go up with. It pairs only with builds of that release.</summary>
        public string PairVersion = string.Empty;

        /// <summary>For a download: the build type of the release it was fetched to go up with.</summary>
        public string PairBuildType = string.Empty;

        /// <summary>For a download: delete its folder once an upload it was part of has gone up.</summary>
        public bool DeleteAfterUpload;
    }

    /// <summary>A finished build in the output folder.</summary>
    public sealed class SteamBuildInfo
    {
        /// <summary>The build's own folder for the manifest and size report; its name keeps it out of every upload.</summary>
        public const string MetaFolderName = "SteamBuildUploader DONT UPLOAD";

        /// <summary>The name builds made by earlier versions used; still read.</summary>
        public const string LegacyMetaFolderName = "BuildForSteam DONT UPLOAD";

        public const string ManifestFileName = "build.json";

        /// <summary><see cref="SteamBuildManifest.Source"/> of a depot version downloaded from Steam.</summary>
        public const string SteamSource = "Steam";

        public enum SortMode
        {
            Newest,
            Version
        }

        public string FolderName { get; private set; } = string.Empty;
        public string FullPath { get; private set; } = string.Empty;
        public DateTime CreatedAt { get; private set; }
        public SteamBuildManifest Manifest { get; private set; } = new();
        public bool IsValid { get; private set; }

        /// <summary>The build was deleted and only its report kept, to compare other builds with. It cannot be uploaded.</summary>
        public bool IsReportOnly { get; private set; }

        public string ReportKeptAtDisplay =>
            DateTime.TryParse(Manifest.ReportKeptAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime kept)
                ? kept.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "–";
        public string ValidationMessage { get; private set; } = string.Empty;

        public uint AppId => Manifest.AppId;
        public uint DepotId => Manifest.DepotId;
        public string Version => Manifest.Version ?? string.Empty;
        public string BuildType => Manifest.BuildType ?? string.Empty;

        /// <summary>A depot version downloaded from Steam to go up with another platform's build, not a build made here.</summary>
        public bool FromSteam => string.Equals(Manifest.Source, SteamSource, StringComparison.OrdinalIgnoreCase);

        /// <summary>For a download, which Steam build or depot version it is, such as "Steam build 12345678"; empty for a build made here.</summary>
        public string SteamOrigin =>
            !FromSteam ? string.Empty
            : !string.IsNullOrEmpty(Manifest.SteamBuildId) ? "Steam build " + Manifest.SteamBuildId
            : "Steam depot version " + Manifest.SteamManifestId;

        /// <summary>Windows, macOS or Linux, from the manifest or, for older builds, from the target it was built for.</summary>
        public string Platform => !string.IsNullOrEmpty(Manifest.Platform) ? Manifest.Platform : SteamPlatforms.Name(SteamPlatforms.FromTargetName(Manifest.Target));
        public string VersionDisplay => string.IsNullOrEmpty(Manifest.Version) ? "–" : "v" + Manifest.Version;
        public string CreatedAtDisplay => CreatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        public static string MetaFolder(string buildFolder)
        {
            string folder = buildFolder ?? string.Empty;
            string legacy = Path.Combine(folder, LegacyMetaFolderName);
            string current = Path.Combine(folder, MetaFolderName);
            return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
        }

        public static string ManifestPath(string buildFolder) => Path.Combine(MetaFolder(buildFolder), ManifestFileName);

        public static void WriteManifest(string buildFolder, SteamBuildManifest manifest)
        {
            Directory.CreateDirectory(MetaFolder(buildFolder));
            File.WriteAllText(ManifestPath(buildFolder), JsonUtility.ToJson(manifest, true));
        }

        /// <summary>
        /// The builds in the output folder; with <paramref name="keptReports"/>, instead the deleted builds whose
        /// report was kept.
        /// </summary>
        public static List<SteamBuildInfo> Scan(string outputRoot, bool keptReports = false) =>
            ScanAll(outputRoot).FindAll(build => build.IsReportOnly == keptReports);

        /// <summary>The builds and the kept reports together.</summary>
        private static List<SteamBuildInfo> ScanAll(string outputRoot)
        {
            var builds = new List<SteamBuildInfo>();
            if (string.IsNullOrWhiteSpace(outputRoot) || !Directory.Exists(outputRoot))
            {
                return builds;
            }

            foreach (string directory in Directory.GetDirectories(outputRoot))
            {
                SteamBuildInfo build = TryRead(directory);
                if (build != null)
                {
                    builds.Add(build);
                }
            }

            return builds;
        }

        /// <summary>The build in this folder, or null when the folder holds no manifest.</summary>
        public static SteamBuildInfo TryRead(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !File.Exists(ManifestPath(directory)))
            {
                return null;
            }

            var build = new SteamBuildInfo
            {
                FolderName = Path.GetFileName(directory),
                FullPath = Path.GetFullPath(directory),
                CreatedAt = Directory.GetCreationTime(directory)
            };

            try
            {
                build.Manifest = JsonUtility.FromJson<SteamBuildManifest>(File.ReadAllText(ManifestPath(directory))) ?? new SteamBuildManifest();
            }
            catch (Exception exception)
            {
                build.ValidationMessage = "The build's manifest cannot be read: " + exception.Message;
                return build;
            }

            if (DateTime.TryParse(build.Manifest.BuiltAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime builtAt))
            {
                build.CreatedAt = builtAt.ToLocalTime();
            }

            if (!string.IsNullOrEmpty(build.Manifest.ReportKeptAt) || HoldsOnlyItsReport(directory))
            {
                build.IsReportOnly = true;
                build.ValidationMessage = "The build was deleted and only its report kept, so there is nothing to upload.";
                return build;
            }

            if (build.Manifest.AppId == 0 || build.Manifest.DepotId == 0)
            {
                build.ValidationMessage = "The build was made without a Steam App ID, so it has nowhere to upload to.";
                return build;
            }

            build.IsValid = true;
            return build;
        }

        public static bool IsMetaFolderName(string name) =>
            string.Equals(name, MetaFolderName, StringComparison.OrdinalIgnoreCase) || string.Equals(name, LegacyMetaFolderName, StringComparison.OrdinalIgnoreCase);

        /// <summary>A folder whose build files are gone by hand, leaving the meta folder and its report.</summary>
        private static bool HoldsOnlyItsReport(string directory)
        {
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (!IsMetaFolderName(Path.GetFileName(entry)))
                    {
                        return false;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }

            return File.Exists(Path.Combine(MetaFolder(directory), "report.txt"));
        }

        public static void Sort(List<SteamBuildInfo> builds, SortMode mode)
        {
            builds.Sort(mode == SortMode.Version
                ? (Comparison<SteamBuildInfo>)CompareByVersion
                : (a, b) => b.CreatedAt.CompareTo(a.CreatedAt));
        }

        /// <summary>The build made before this one for the same app and row, or failing that any earlier build.</summary>
        public static string FindPrevious(string buildFolder)
        {
            if (string.IsNullOrWhiteSpace(buildFolder))
            {
                return string.Empty;
            }

            SteamBuildInfo current = TryRead(buildFolder);
            // Kept reports count: a deleted build is still the one before.
            List<SteamBuildInfo> builds = ScanAll(Path.GetDirectoryName(Path.GetFullPath(buildFolder)));
            Sort(builds, SortMode.Newest);
            string fallback = string.Empty;
            bool passed = false;
            foreach (SteamBuildInfo build in builds)
            {
                if (!passed)
                {
                    passed = string.Equals(build.FullPath, Path.GetFullPath(buildFolder), StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (current != null && build.AppId == current.AppId && string.Equals(build.Manifest.Suffix, current.Manifest.Suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return build.FullPath;
                }

                if (fallback.Length == 0)
                {
                    fallback = build.FullPath;
                }
            }

            return fallback;
        }

        private static int CompareByVersion(SteamBuildInfo a, SteamBuildInfo b)
        {
            bool aParsed = System.Version.TryParse(a.Manifest.Version, out System.Version versionA);
            bool bParsed = System.Version.TryParse(b.Manifest.Version, out System.Version versionB);
            int compare = aParsed && bParsed ? versionB.CompareTo(versionA)
                : aParsed ? -1
                : bParsed ? 1
                : string.Compare(b.Manifest.Version, a.Manifest.Version, StringComparison.OrdinalIgnoreCase);
            return compare != 0 ? compare : b.CreatedAt.CompareTo(a.CreatedAt);
        }
    }

    /// <summary>What of a build folder ships: folders skipped by name, files left out by the depot script.</summary>
    public sealed class SteamUploadRules
    {
        private readonly List<string> skipMarkers = new();
        private readonly List<(string Pattern, Regex Match)> exclusions = new();

        public SteamUploadRules(SteamBuildConfig config)
        {
            skipMarkers.Add(SteamBuildInfo.MetaFolderName);
            skipMarkers.Add(SteamBuildInfo.LegacyMetaFolderName);
            if (config == null)
            {
                return;
            }

            foreach (string marker in config.SkipFolderMarkers)
            {
                if (!string.IsNullOrWhiteSpace(marker))
                {
                    skipMarkers.Add(marker.Trim());
                }
            }

            foreach (string pattern in config.DepotFileExclusions)
            {
                if (!string.IsNullOrWhiteSpace(pattern))
                {
                    string trimmed = pattern.Trim();
                    exclusions.Add((trimmed, new Regex("^" + Regex.Escape(trimmed.Replace('\\', '/')).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
                }
            }
        }

        public IReadOnlyList<string> SkipMarkers => skipMarkers;

        public IEnumerable<string> Exclusions
        {
            get
            {
                foreach ((string pattern, Regex _) in exclusions)
                {
                    yield return pattern;
                }
            }
        }

        public bool TrySkipFolder(string folderName, out string marker)
        {
            marker = string.Empty;
            if (string.IsNullOrEmpty(folderName))
            {
                return false;
            }

            foreach (string candidate in skipMarkers)
            {
                if (folderName.IndexOf(candidate, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    marker = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether the depot script leaves this file out, matched on its name and on its path in the build.</summary>
        public bool IsExcludedFile(string relativePath, out string pattern)
        {
            pattern = string.Empty;
            string normalized = relativePath.Replace('\\', '/');
            string name = Path.GetFileName(normalized);
            foreach ((string candidate, Regex match) in exclusions)
            {
                if (match.IsMatch(name) || match.IsMatch(normalized))
                {
                    pattern = candidate;
                    return true;
                }
            }

            return false;
        }
    }
}
