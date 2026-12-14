using UnityEditor;
using UnityEngine;

namespace BuildUploader
{
    /// <summary>
    /// What belongs to one person on one machine rather than to the project: the Steam account that uploads
    /// (also remembered for the user's other projects, in EditorPrefs), and a SteamCMD of their own if they use
    /// one instead of the tool's. Kept in
    /// <c>UserSettings/SteamBuildUploader.asset</c>, which Unity's standard .gitignore leaves out, so a shared
    /// config never carries anyone's paths or account name. No password is ever stored by this tool; it is typed
    /// into SteamCMD's own window, which keeps its own login token.
    /// </summary>
    [FilePath("UserSettings/SteamBuildUploader.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class SteamBuildUserSettings : ScriptableSingleton<SteamBuildUserSettings>
    {
        [SerializeField] private string steamCmdFolder = string.Empty;
        [SerializeField] private string steamUsername = string.Empty;
        [SerializeField] private string playModeBuildType = string.Empty;

        /// <summary>The build type play mode acts as: what BuildInfo.BuildType says in the editor. Empty is the first build type.</summary>
        public string PlayModeBuildType
        {
            get => playModeBuildType ?? string.Empty;
            set => Set(ref playModeBuildType, value);
        }

        /// <summary>
        /// A SteamCMD to use instead of the one the tool keeps in its own folder: a folder holding steamcmd.exe (steamcmd.sh on macOS),
        /// or the Steamworks SDK's tools/ContentBuilder. Empty uses the tool's own. A relative path is taken from
        /// the project folder.
        /// </summary>
        public string SteamCmdFolder
        {
            get => steamCmdFolder ?? string.Empty;
            set => Set(ref steamCmdFolder, value);
        }

        /// <summary>The account name last used in any project on this machine (EditorPrefs), for projects that have none.</summary>
        private const string MachineAccountKey = "SteamBuildUploader.SteamAccount";

        private static bool machineAccountSeeded;

        /// <summary>
        /// The Steam account SteamCMD logs in with: one with upload rights on the app. A project without one of
        /// its own uses the account last typed in any project on this machine.
        /// </summary>
        public string SteamUsername
        {
            get
            {
                string own = steamUsername ?? string.Empty;
                if (own.Length > 0)
                {
                    // A project set up before this was remembered per machine passes its account on once.
                    if (!machineAccountSeeded)
                    {
                        machineAccountSeeded = true;
                        if (!EditorPrefs.HasKey(MachineAccountKey))
                        {
                            EditorPrefs.SetString(MachineAccountKey, own);
                        }
                    }

                    return own;
                }

                return EditorPrefs.GetString(MachineAccountKey, string.Empty);
            }
            set
            {
                Set(ref steamUsername, value);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    EditorPrefs.SetString(MachineAccountKey, value.Trim());
                }
            }
        }

        /// <summary>The account name comes from another project on this machine; this project has none of its own.</summary>
        public bool SteamUsernameFromMachine => string.IsNullOrEmpty(steamUsername) && SteamUsername.Length > 0;

        private void Set(ref string field, string value)
        {
            value = value == null ? string.Empty : value.Trim();
            if (field == value)
            {
                return;
            }

            field = value;
            Save(true);
        }
    }
}
