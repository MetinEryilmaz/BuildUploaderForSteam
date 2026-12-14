using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>
    /// A build's size, kept in its own folder: every file and its size, what is not uploaded and, for a build
    /// made by the batch, the source assets packed into it. Two reports side by side show what grew.
    /// </summary>
    public static class BuildSizeReport
    {
        public const string ReportFileName = "report.txt";
        public const string UnityReportFileName = "LastBuild.buildreport";

        private const string FilesHeader = "##FILES";
        private const string ExcludedHeader = "##EXCLUDED";
        private const string PackedHeader = "##PACKED";
        private const string PacksHeader = "##PACKS";

        public static string ReportPath(string buildFolder) => Path.Combine(SteamBuildInfo.MetaFolder(buildFolder), ReportFileName);

        public static bool HasReport(string buildFolder) => File.Exists(ReportPath(buildFolder));

        /// <summary>Writes the report; without a Unity report it holds the folder's files only.</summary>
        public static void Write(string buildFolder, BuildReport unityReport, SteamUploadRules rules)
        {
            if (string.IsNullOrWhiteSpace(buildFolder) || !Directory.Exists(buildFolder))
            {
                return;
            }

            string metaFolder = SteamBuildInfo.MetaFolder(buildFolder);
            Directory.CreateDirectory(metaFolder);

            var files = new List<BuildSizeReportEntry>();
            var excluded = new List<BuildSizeReportEntry>();
            ScanBuildFolder(buildFolder, rules, files, excluded);

            var packed = new List<BuildSizeReportEntry>();
            var packs = new List<BuildSizeReportEntry>();
            if (unityReport != null)
            {
                CollectUnityReport(unityReport, packed, packs);
                CopyUnityReportFile(metaFolder);
            }

            var summary = new StringBuilder();
            summary.AppendLine("Build report");
            summary.AppendLine("Folder: " + Path.GetFileName(buildFolder));
            summary.AppendLine("Path: " + buildFolder);
            summary.AppendLine("Written: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            summary.AppendLine("Upload size: " + ByteSize.Format(Sum(files)));
            summary.AppendLine("Not uploaded: " + ByteSize.Format(Sum(excluded)));
            summary.AppendLine("Upload files: " + files.Count);
            if (unityReport != null)
            {
                BuildSummary buildSummary = unityReport.summary;
                summary.AppendLine("Unity result: " + buildSummary.result);
                summary.AppendLine("Unity total size: " + ByteSize.Format((long)buildSummary.totalSize));
                summary.AppendLine("Platform: " + buildSummary.platform);
                summary.AppendLine("Build time: " + buildSummary.totalTime.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
                summary.AppendLine("Packed source assets: " + packed.Count);
            }
            else
            {
                summary.AppendLine("Packed source assets: not saved with this build.");
            }

            var text = new StringBuilder(summary.ToString());
            AppendSection(text, FilesHeader, files);
            AppendSection(text, ExcludedHeader, excluded);
            AppendSection(text, PacksHeader, packs);
            AppendSection(text, PackedHeader, packed);
            File.WriteAllText(ReportPath(buildFolder), text.ToString(), Encoding.UTF8);
        }

        public static BuildSizeReportData Read(string buildFolder)
        {
            var data = new BuildSizeReportData
            {
                BuildFolder = buildFolder ?? string.Empty,
                FolderName = Path.GetFileName(buildFolder ?? string.Empty)
            };

            string path = ReportPath(buildFolder);
            if (!File.Exists(path))
            {
                return data;
            }

            string section = string.Empty;
            var summary = new StringBuilder();
            foreach (string line in File.ReadLines(path))
            {
                if (line is FilesHeader or ExcludedHeader or PackedHeader or PacksHeader)
                {
                    section = line;
                    continue;
                }

                if (section.Length == 0)
                {
                    summary.AppendLine(line);
                    continue;
                }

                BuildSizeReportEntry entry = ParseEntry(line);
                if (entry == null)
                {
                    continue;
                }

                List<BuildSizeReportEntry> target = section switch
                {
                    FilesHeader => data.Files,
                    ExcludedHeader => data.Excluded,
                    PackedHeader => data.Packed,
                    _ => data.Packs
                };
                target.Add(entry);
            }

            data.SummaryText = summary.ToString().TrimEnd();
            data.HasPackedAssets = data.Packed.Count > 0;
            data.UploadBytes = Sum(data.Files);
            data.ExcludedBytes = Sum(data.Excluded);
            return data;
        }

        /// <summary>One line of a report's summary, such as "Upload size", read without its lists; empty when there is none.</summary>
        public static string SummaryValue(string buildFolder, string name)
        {
            string path = ReportPath(buildFolder);
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            string prefix = name + ": ";
            foreach (string line in File.ReadLines(path))
            {
                if (line.StartsWith("##", StringComparison.Ordinal))
                {
                    break;
                }

                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return line.Substring(prefix.Length).Trim();
                }
            }

            return string.Empty;
        }

        /// <summary>Reads the report, writing a folder-only one first when the build has none.</summary>
        public static BuildSizeReportData ReadOrWrite(string buildFolder, SteamUploadRules rules)
        {
            if (!HasReport(buildFolder))
            {
                Write(buildFolder, null, rules);
            }

            return Read(buildFolder);
        }

        private static void ScanBuildFolder(string buildFolder, SteamUploadRules rules, List<BuildSizeReportEntry> files, List<BuildSizeReportEntry> excluded)
        {
            var pending = new Stack<(string Path, string Relative, string Reason)>();
            pending.Push((buildFolder, string.Empty, null));
            while (pending.Count > 0)
            {
                (string path, string relative, string reason) = pending.Pop();
                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateFileSystemEntries(path);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[BuildUploader] Could not read '{path}': {exception.Message}");
                    continue;
                }

                foreach (string child in children)
                {
                    string name = Path.GetFileName(child);
                    string childRelative = relative.Length == 0 ? name : relative + "/" + name;
                    if (Directory.Exists(child))
                    {
                        string childReason = reason;
                        if (childReason == null && rules.TrySkipFolder(name, out string marker))
                        {
                            childReason = marker;
                        }

                        pending.Push((child, childRelative, childReason));
                        continue;
                    }

                    long length;
                    try
                    {
                        length = new FileInfo(child).Length;
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning($"[BuildUploader] Could not read '{child}': {exception.Message}");
                        continue;
                    }

                    string fileReason = reason;
                    if (fileReason == null && rules.IsExcludedFile(childRelative, out string pattern))
                    {
                        fileReason = pattern;
                    }

                    var entry = new BuildSizeReportEntry { Path = childRelative, Bytes = length, Reason = fileReason ?? string.Empty };
                    (fileReason == null ? files : excluded).Add(entry);
                }
            }

            files.Sort(CompareBySize);
            excluded.Sort(CompareBySize);
        }

        private static void CollectUnityReport(BuildReport unityReport, List<BuildSizeReportEntry> packed, List<BuildSizeReportEntry> packs)
        {
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (PackedAssets pack in unityReport.packedAssets ?? Array.Empty<PackedAssets>())
            {
                long packSize = 0;
                foreach (PackedAssetInfo info in pack.contents ?? Array.Empty<PackedAssetInfo>())
                {
                    long size = (long)info.packedSize;
                    packSize += size;
                    if (size <= 0 || string.IsNullOrEmpty(info.sourceAssetPath))
                    {
                        continue;
                    }

                    string assetPath = info.sourceAssetPath.Replace('\\', '/');
                    sizes.TryGetValue(assetPath, out long current);
                    sizes[assetPath] = current + size;
                }

                if (!string.IsNullOrEmpty(pack.shortPath))
                {
                    packs.Add(new BuildSizeReportEntry { Path = pack.shortPath.Replace('\\', '/'), Bytes = packSize });
                }
            }

            foreach (KeyValuePair<string, long> pair in sizes)
            {
                packed.Add(new BuildSizeReportEntry { Path = pair.Key, Bytes = pair.Value });
            }

            packed.Sort(CompareBySize);
            packs.Sort(CompareBySize);
        }

        private static void CopyUnityReportFile(string metaFolder)
        {
            string source = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", UnityReportFileName));
            if (File.Exists(source))
            {
                File.Copy(source, Path.Combine(metaFolder, UnityReportFileName), true);
            }
        }

        private static void AppendSection(StringBuilder builder, string header, List<BuildSizeReportEntry> entries)
        {
            builder.AppendLine(header);
            foreach (BuildSizeReportEntry entry in entries)
            {
                builder.Append(entry.Path.Replace('\t', ' '));
                builder.Append('\t');
                builder.Append(entry.Bytes.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(entry.Reason))
                {
                    builder.Append('\t');
                    builder.Append(entry.Reason.Replace('\t', ' '));
                }

                builder.AppendLine();
            }
        }

        private static BuildSizeReportEntry ParseEntry(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return null;
            }

            string[] parts = line.Split('\t');
            if (parts.Length < 2 || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes))
            {
                return null;
            }

            return new BuildSizeReportEntry { Path = parts[0], Bytes = bytes, Reason = parts.Length > 2 ? parts[2] : string.Empty };
        }

        private static long Sum(List<BuildSizeReportEntry> entries)
        {
            long total = 0;
            foreach (BuildSizeReportEntry entry in entries)
            {
                total += entry.Bytes;
            }

            return total;
        }

        private static int CompareBySize(BuildSizeReportEntry a, BuildSizeReportEntry b) => b.Bytes.CompareTo(a.Bytes);
    }

    public sealed class BuildSizeReportData
    {
        public string FolderName = string.Empty;
        public string BuildFolder = string.Empty;
        public string SummaryText = string.Empty;
        public bool HasPackedAssets;
        public long UploadBytes;
        public long ExcludedBytes;
        public List<BuildSizeReportEntry> Files = new();
        public List<BuildSizeReportEntry> Excluded = new();
        public List<BuildSizeReportEntry> Packed = new();
        public List<BuildSizeReportEntry> Packs = new();
    }

    public sealed class BuildSizeReportEntry
    {
        public string Path = string.Empty;
        public long Bytes;
        public string Reason = string.Empty;
    }

    public enum SizeChangeKind
    {
        Grown,
        Shrunk,
        Added,
        Removed
    }

    /// <summary>One path whose size differs between two builds; <see cref="Delta"/> is positive when the first build is bigger.</summary>
    public sealed class BuildSizeChange
    {
        public string Path = string.Empty;
        public long Before;
        public long After;
        public SizeChangeKind Kind;

        public long Delta => After - Before;
    }

    /// <summary>
    /// What changed between two builds' reports: each path that grew, shrank, came or went, biggest change first.
    /// "Before" is the build compared with, "after" the build being looked at, whichever of the two is newer.
    /// </summary>
    public static class BuildSizeCompare
    {
        public static List<BuildSizeChange> Changes(List<BuildSizeReportEntry> current, List<BuildSizeReportEntry> other)
        {
            Dictionary<string, long> before = ByPath(other);
            Dictionary<string, long> after = ByPath(current);
            var changes = new List<BuildSizeChange>();
            foreach (KeyValuePair<string, long> entry in after)
            {
                if (!before.TryGetValue(entry.Key, out long old))
                {
                    changes.Add(new BuildSizeChange { Path = entry.Key, After = entry.Value, Kind = SizeChangeKind.Added });
                }
                else if (old != entry.Value)
                {
                    changes.Add(new BuildSizeChange
                    {
                        Path = entry.Key,
                        Before = old,
                        After = entry.Value,
                        Kind = entry.Value > old ? SizeChangeKind.Grown : SizeChangeKind.Shrunk
                    });
                }
            }

            foreach (KeyValuePair<string, long> entry in before)
            {
                if (!after.ContainsKey(entry.Key))
                {
                    changes.Add(new BuildSizeChange { Path = entry.Key, Before = entry.Value, Kind = SizeChangeKind.Removed });
                }
            }

            changes.Sort((a, b) =>
            {
                int bySize = Math.Abs(b.Delta).CompareTo(Math.Abs(a.Delta));
                return bySize != 0 ? bySize : string.CompareOrdinal(a.Path, b.Path);
            });
            return changes;
        }

        public static long Net(IEnumerable<BuildSizeChange> changes)
        {
            long net = 0;
            foreach (BuildSizeChange change in changes)
            {
                net += change.Delta;
            }

            return net;
        }

        public static long Total(List<BuildSizeReportEntry> entries)
        {
            long total = 0;
            entries.ForEach(entry => total += entry.Bytes);
            return total;
        }

        /// <summary>The path the comparison of these two builds is saved at: in the first build's meta folder, which is never uploaded.</summary>
        public static string TextPath(BuildSizeReportData current, BuildSizeReportData other) =>
            System.IO.Path.Combine(SteamBuildInfo.MetaFolder(current.BuildFolder), "compared with " + other.FolderName + ".txt");

        /// <summary>Saves the whole comparison as text, every change listed, and returns where.</summary>
        public static string Write(BuildSizeReportData current, BuildSizeReportData other)
        {
            var text = new StringBuilder();
            text.AppendLine($"{current.FolderName} compared with {other.FolderName}");
            text.AppendLine("Written: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            text.AppendLine($"A plus sign means {current.FolderName} is bigger. " + ByteSize.UnitNote);
            text.AppendLine();
            text.AppendLine($"Upload size: {ByteSize.Format(current.UploadBytes)} against {ByteSize.Format(other.UploadBytes)} ({ByteSize.FormatSigned(current.UploadBytes - other.UploadBytes)})");
            text.AppendLine($"Upload files: {current.Files.Count} against {other.Files.Count}");
            text.AppendLine($"Not uploaded: {ByteSize.Format(current.ExcludedBytes)} against {ByteSize.Format(other.ExcludedBytes)}");
            AppendChanges(text, "Build files", Changes(current.Files, other.Files));
            if (current.Packs.Count > 0 || other.Packs.Count > 0)
            {
                AppendChanges(text, "Player data files", Changes(current.Packs, other.Packs));
            }

            if (current.HasPackedAssets && other.HasPackedAssets)
            {
                AppendChanges(text, "Source assets", Changes(current.Packed, other.Packed));
            }
            else
            {
                text.AppendLine();
                text.AppendLine("Source assets: not compared, because only builds made by the batch save their list.");
            }

            string path = TextPath(current, other);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? string.Empty);
            File.WriteAllText(path, text.ToString(), Encoding.UTF8);
            return path;
        }

        private static void AppendChanges(StringBuilder text, string title, List<BuildSizeChange> changes)
        {
            text.AppendLine();
            text.AppendLine($"## {title}: {changes.Count} changed, {ByteSize.FormatSigned(Net(changes))}");
            foreach (BuildSizeChange change in changes)
            {
                text.AppendLine($"{ByteSize.FormatSigned(change.Delta)}\t{change.Kind.ToString().ToLowerInvariant()}\t{change.Path}");
            }
        }

        private static Dictionary<string, long> ByPath(List<BuildSizeReportEntry> entries)
        {
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (BuildSizeReportEntry entry in entries)
            {
                sizes.TryGetValue(entry.Path, out long size);
                sizes[entry.Path] = size + entry.Bytes;
            }

            return sizes;
        }
    }

    /// <summary>Sizes the way both Windows (1024) and Steam's builds page (1000) count them.</summary>
    public static class ByteSize
    {
        public const string UnitNote = "GiB / MiB count in 1024s. GB / MB count in 1000s, which is what Steam's builds page shows.";

        private const string Separator = "  ·  ";

        private static readonly string[] BinaryUnits = { "KiB", "MiB", "GiB", "TiB" };
        private static readonly string[] DecimalUnits = { "KB", "MB", "GB", "TB" };

        public static string Format(long bytes)
        {
            bytes = Math.Max(0, bytes);
            if (bytes < 1000)
            {
                return bytes + " B";
            }

            return Scaled(bytes, 1024d, BinaryUnits) + Separator + Scaled(bytes, 1000d, DecimalUnits);
        }

        /// <summary>One unit only, counting in 1024s: "2.55 GiB". For charts, where both units would crowd.</summary>
        public static string FormatBinary(long bytes) => Scaled(Math.Max(0, bytes), 1024d, BinaryUnits);

        /// <summary>One unit only, counting in 1000s like Steam's builds page: "2.74 GB".</summary>
        public static string FormatDecimal(long bytes) => Scaled(Math.Max(0, bytes), 1000d, DecimalUnits);

        /// <summary>One unit with a sign: "+48.74 MiB", "-1.2 KiB", "0 B".</summary>
        public static string FormatBinarySigned(long bytes) => (bytes > 0 ? "+" : bytes < 0 ? "-" : string.Empty) + FormatBinary(Math.Abs(bytes));

        /// <summary>A size with its sign on both units: "+1.2 MiB  ·  +1.26 MB".</summary>
        public static string FormatSigned(long bytes)
        {
            string sign = bytes > 0 ? "+" : bytes < 0 ? "-" : string.Empty;
            return sign + Format(Math.Abs(bytes)).Replace(Separator, Separator + sign);
        }

        private static string Scaled(long bytes, double step, string[] units)
        {
            double value = bytes;
            int unit = -1;
            while (value >= step && unit < units.Length - 1)
            {
                value /= step;
                unit++;
            }

            return unit < 0 ? bytes + " B" : value.ToString("0.##", CultureInfo.InvariantCulture) + " " + units[unit];
        }
    }
}
