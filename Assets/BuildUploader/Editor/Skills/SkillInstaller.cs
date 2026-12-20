using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>
    /// The tool's skills for AI coding agents: one folder per task (set up, build, upload, send a missing platform's
    /// depot again, reports, delete builds, build types), each a SKILL.md saying when to use it and which
    /// <see cref="Api"/> calls to make. They ship in the package's Skills folder as plain text; installing copies
    /// them to where an agent looks for a project's skills (Claude Code: <c>.claude/skills</c> in the project folder).
    /// </summary>
    public static class SkillInstaller
    {
        /// <summary>Where Claude Code reads a project's skills from, under the project folder.</summary>
        public const string DefaultFolder = ".claude/skills";

        private const string SkillFile = "SKILL.md";

        /// <summary>One skill of the package and how it stands in the folder it installs to.</summary>
        public sealed class Skill
        {
            public string Name = string.Empty;
            public string Description = string.Empty;

            /// <summary>Its folder in the package.</summary>
            public string Source = string.Empty;

            /// <summary>Installed in the target folder.</summary>
            public bool Installed;

            /// <summary>Installed, and the same as the package's.</summary>
            public bool UpToDate;
        }

        /// <summary>The package's Skills folder on disk; empty when the package has none (an edition without them).</summary>
        public static string SourceFolder
        {
            get
            {
                string asmdef = PackageFiles.AssemblyDefinition;
                if (string.IsNullOrEmpty(asmdef))
                {
                    return string.Empty;
                }

                string package = Path.GetDirectoryName(Path.GetDirectoryName(asmdef)) ?? string.Empty;
                if (asmdef.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asmdef);
                    if (info == null)
                    {
                        return string.Empty;
                    }

                    string inside = asmdef.Substring(("Packages/" + info.name).Length).TrimStart('/');
                    package = Path.GetDirectoryName(Path.GetDirectoryName(Path.Combine(info.resolvedPath, inside))) ?? string.Empty;
                }

                string folder = Path.Combine(Path.GetFullPath(package), "Skills");
                return Directory.Exists(folder) ? folder : string.Empty;
            }
        }

        /// <summary>The folder skills install to: <paramref name="folder"/> under the project folder unless it is a full path; empty means <see cref="DefaultFolder"/>.</summary>
        public static string TargetFolder(string folder = null)
        {
            string wanted = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder.Trim();
            return Path.GetFullPath(Path.IsPathRooted(wanted) ? wanted : Path.Combine(SteamBuildConfig.ProjectFolder, wanted));
        }

        /// <summary>The package's skills, and whether each is in <paramref name="folder"/> and current.</summary>
        public static List<Skill> List(string folder = null)
        {
            var skills = new List<Skill>();
            string source = SourceFolder;
            if (source.Length == 0)
            {
                return skills;
            }

            string target = TargetFolder(folder);
            foreach (string directory in Directory.GetDirectories(source).OrderBy(each => each, StringComparer.OrdinalIgnoreCase))
            {
                string file = Path.Combine(directory, SkillFile);
                if (!File.Exists(file))
                {
                    continue;
                }

                string name = Path.GetFileName(directory);
                string text = File.ReadAllText(file);
                string installed = Path.Combine(target, name, SkillFile);
                bool there = File.Exists(installed);
                skills.Add(new Skill
                {
                    Name = name,
                    Description = Field(text, "description"),
                    Source = directory,
                    Installed = there,
                    UpToDate = there && Same(File.ReadAllText(installed), text)
                });
            }

            return skills;
        }

        /// <summary>
        /// Copies the package's skills into <paramref name="folder"/>, a folder per skill. Only folders named like
        /// one of the package's skills are written; anything else there is left alone.
        /// </summary>
        /// <param name="overwrite">Replace a skill that is there already and differs; false keeps it.</param>
        public static bool Install(string folder, bool overwrite, out string message, out List<string> written)
        {
            written = new List<string>();
            List<Skill> skills = List(folder);
            if (skills.Count == 0)
            {
                message = "This copy of the tool has no skills folder. The GitHub repository has them.";
                return false;
            }

            string target = TargetFolder(folder);
            var kept = new List<string>();
            try
            {
                foreach (Skill skill in skills)
                {
                    if (skill.UpToDate)
                    {
                        continue;
                    }

                    if (skill.Installed && !overwrite)
                    {
                        kept.Add(skill.Name);
                        continue;
                    }

                    string destination = Path.Combine(target, skill.Name);
                    Directory.CreateDirectory(destination);
                    foreach (string file in Directory.GetFiles(skill.Source).Where(file => !file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)))
                    {
                        File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
                    }

                    written.Add(skill.Name);
                }
            }
            catch (Exception exception)
            {
                Debug.LogError("[BuildUploader] Skills could not be installed: " + exception);
                message = "The skills could not be written to " + target + ": " + exception.Message;
                return false;
            }

            message = written.Count == 0 && kept.Count == 0
                ? $"All {skills.Count} skills are already in {target}."
                : $"{written.Count} of {skills.Count} skills written to {target}" +
                  (kept.Count > 0 ? $"; {kept.Count} kept as they were ({string.Join(", ", kept)})." : ".") +
                  " An agent started in this project finds them from its next session on.";
            return true;
        }

        /// <summary>A value of the skill file's header, such as its description.</summary>
        private static string Field(string text, string key)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
                {
                    return line.Substring(key.Length + 1).Trim();
                }
            }

            return string.Empty;
        }

        private static bool Same(string a, string b) =>
            string.Equals(a.Replace("\r\n", "\n").Trim(), b.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal);
    }
}
