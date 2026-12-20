using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace BuildUploader
{
    /// <summary>
    /// Optional: an app's last Steam builds from Valve's Steamworks Web API (ISteamApps/GetAppBuilds), so a depot
    /// version older than the one a branch holds now can be picked. It needs a Steamworks publisher Web API key,
    /// which only a person types in. The key is kept on this machine only (Windows Credential Manager, the macOS
    /// Keychain, or the STEAMWORKS_WEB_API_KEY environment variable): never in the project, the config asset,
    /// version control or a build. It is sent to partner.steam-api.com over HTTPS in a request header and nowhere
    /// else. Everything else in the tool works without it. This folder can be deleted: the tool then has no Web API code.
    /// </summary>
    internal sealed class SteamWebApiHistory : ISteamBuildHistory
    {
        /// <summary>Valve's terms for using the Web API.</summary>
        public const string TermsUrl = "https://steamcommunity.com/dev/apiterms";

        /// <summary>Valve's page on publisher keys and how one is made.</summary>
        public const string KeyDocsUrl = "https://partner.steamgames.com/doc/webapi_overview/auth";

        private const string Endpoint = "https://partner.steam-api.com/ISteamApps/GetAppBuilds/v1/";

        [InitializeOnLoadMethod]
        private static void Register() => SteamDepotVersions.History = new SteamWebApiHistory();

        public string Name => "Steamworks Web API";

        public bool IsReady(out string why)
        {
            why = SteamWebApiKey.Has ? string.Empty : "No Steamworks Web API key is set on this machine (Settings tab).";
            return why.Length == 0;
        }

        public string Describe() => SteamWebApiKey.Describe();

        public void Fetch(uint appId, int count, Action<List<SteamDepotVersion>, string> done)
        {
            string key = SteamWebApiKey.Read();
            if (string.IsNullOrEmpty(key))
            {
                done(null, "no key is set");
                return;
            }

            // The key goes in a header, not in the address, so it is in no log or history.
            UnityWebRequest request = UnityWebRequest.Get($"{Endpoint}?appid={appId.ToString(CultureInfo.InvariantCulture)}&count={count.ToString(CultureInfo.InvariantCulture)}");
            request.SetRequestHeader("x-webapi-key", key);
            request.timeout = 30;
            request.SendWebRequest().completed += _ =>
            {
                try
                {
                    if (request.responseCode == 401 || request.responseCode == 403)
                    {
                        done(null, $"the key was refused ({request.responseCode}). It has to be a publisher key of the Steamworks group that owns app {appId}.");
                    }
                    else if (!string.IsNullOrEmpty(request.error))
                    {
                        done(null, request.error);
                    }
                    else
                    {
                        done(ParseBuilds(request.downloadHandler.text, appId), null);
                    }
                }
                catch (Exception exception)
                {
                    done(null, exception.Message);
                }
                finally
                {
                    request.Dispose();
                }
            };
        }

        /// <summary>
        /// The depot versions in a GetAppBuilds answer, newest build first. Valve documents no field list, so this
        /// reads any object with a build ID as a build and any object in it with a depot ID and a manifest as one of
        /// its depots, whatever case the names are in and whether builds come as a list or keyed by ID.
        /// </summary>
        internal static List<SteamDepotVersion> ParseBuilds(string json, uint appId)
        {
            var versions = new List<SteamDepotVersion>();
            MiniJson.Node root = MiniJson.Parse(json);
            if (root == null || root.IsScalar)
            {
                throw new FormatException("the answer was not JSON");
            }

            var builds = new List<MiniJson.Node>();
            Collect(root, node => node.Has("buildid"), builds);
            foreach (MiniJson.Node build in builds.OrderByDescending(node => Number(node.Text("buildid"))))
            {
                var depots = new List<MiniJson.Node>();
                Collect(build, node => node != build && node.Has("depotid"), depots);
                long created = Number(build.Text("creationtime", "timebuilt", "time"));
                foreach (MiniJson.Node depot in depots)
                {
                    string manifest = depot.Text("depotversiongid", "manifestgid", "manifestid", "manifest", "gid");
                    if (!SteamDepotVersions.IsId(manifest) || !uint.TryParse(depot.Text("depotid"), NumberStyles.None, CultureInfo.InvariantCulture, out uint depotId))
                    {
                        continue;
                    }

                    versions.Add(new SteamDepotVersion
                    {
                        AppId = appId,
                        DepotId = depotId,
                        ManifestId = manifest,
                        BuildId = build.Text("buildid"),
                        Description = build.Text("description"),
                        At = created > 0 ? DateTimeOffset.FromUnixTimeSeconds(created).UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : string.Empty,
                        Bytes = Number(depot.Text("totaloriginalbytes", "originalbytes", "size")),
                        DownloadBytes = Number(depot.Text("totalcompressedbytes", "compressedbytes", "download"))
                    });
                }
            }

            return versions;
        }

        private static void Collect(MiniJson.Node node, Func<MiniJson.Node, bool> wanted, List<MiniJson.Node> found)
        {
            if (wanted(node))
            {
                found.Add(node);
                return;
            }

            foreach (MiniJson.Node child in node.Children)
            {
                Collect(child, wanted, found);
            }
        }

        private static long Number(string text) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : 0;

        public VisualElement SettingsCard(Action<string, bool> report)
        {
            VisualElement card = WindowStyle.Card();
            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-card__head");
            VisualElement text = WindowStyle.WithClass(new VisualElement(), "sbu-card__head-text");
            text.Add(WindowStyle.CardTitle("Steam build history (optional)"));
            text.Add(WindowStyle.CardMeta(
                "Without a key, \"Get it from Steam\" on the Upload tab lists the build each branch holds now, and takes a manifest ID pasted from the Steamworks Builds page. " +
                "With a Steamworks publisher Web API key it also lists the app's last 10 builds."));
            head.Add(text);
            Label badge = WindowStyle.Badge(string.Empty, Tone.Muted);
            head.Add(badge);
            card.Add(head);

            Label status = WindowStyle.CardMeta(string.Empty);
            var field = WindowStyle.WithClass(new TextField("Web API key") { isPasswordField = true, maskChar = '•' }, "sbu-field");
            field.tooltip = "A Steamworks publisher Web API key (32 letters and digits). Only you can type it in; the tool never shows it again.";
            Button save = WindowStyle.Button("Save on this machine", null);
            Button remove = WindowStyle.Button("Remove the key", null, ghost: true);

            void Show()
            {
                bool has = SteamWebApiKey.Has;
                WindowStyle.SetBadge(badge, has ? "key set" : "no key", has ? Tone.Success : Tone.Muted);
                status.text = SteamWebApiKey.Describe();
                remove.SetEnabled(SteamWebApiKey.Stored);
                save.SetEnabled(SteamWebApiKey.CanStore);
                field.SetEnabled(SteamWebApiKey.CanStore);
            }

            save.clicked += () =>
            {
                bool saved = SteamWebApiKey.Save(field.value, out string message);
                field.value = string.Empty;
                report(message, saved);
                Show();
            };
            remove.clicked += () =>
            {
                bool removed = SteamWebApiKey.Remove(out string message);
                report(message, removed);
                Show();
            };

            card.Add(status);
            card.Add(field);
            VisualElement buttons = WindowStyle.WithClass(new VisualElement(), "sbu-buttons");
            buttons.Add(save);
            buttons.Add(remove);
            buttons.Add(WindowStyle.Button("How to make a key", () => Application.OpenURL(KeyDocsUrl), ghost: true));
            buttons.Add(WindowStyle.Button("Steam Web API terms", () => Application.OpenURL(TermsUrl), ghost: true));
            card.Add(buttons);
            card.Add(WindowStyle.CardMeta(
                "The key is Valve's, free, and made by a Steamworks admin (Users & Permissions > Manage Groups > Create WebAPI Key); using it means accepting Valve's Steam Web API Terms of Use. " +
                $"It is kept on this machine only, in {SteamWebApiKey.StoreName}, or read from the {SteamWebApiKey.EnvironmentVariable} environment variable: " +
                "never in the project, the config asset, version control or a build. It is sent only to partner.steam-api.com, over HTTPS, to read the build list."));
            Show();
            return card;
        }
    }

    /// <summary>
    /// Where the Steamworks Web API key is kept: the operating system's own store for secrets, per user and per
    /// machine. Nothing here writes it to a file, a log, EditorPrefs or the project.
    /// </summary>
    internal static class SteamWebApiKey
    {
        public const string EnvironmentVariable = "STEAMWORKS_WEB_API_KEY";
        private const string Target = "BuildUploader:SteamworksWebApiKey";
        private const string MacService = "BuildUploader Steamworks Web API key";

        public static string StoreName =>
            Application.platform == RuntimePlatform.WindowsEditor ? "Windows Credential Manager"
            : Application.platform == RuntimePlatform.OSXEditor ? "the macOS Keychain"
            : "no store on this system";

        /// <summary>Whether this system has a store the key can be saved in; without one, only the environment variable works.</summary>
        public static bool CanStore => Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.OSXEditor;

        private static string FromEnvironment => (Environment.GetEnvironmentVariable(EnvironmentVariable) ?? string.Empty).Trim();

        /// <summary>A key is saved in the system's store (not counting the environment variable).</summary>
        public static bool Stored => ReadStored().Length > 0;

        public static bool Has => FromEnvironment.Length > 0 || Stored;

        public static string Describe() =>
            FromEnvironment.Length > 0 ? $"A key is set in the {EnvironmentVariable} environment variable."
            : Stored ? $"A key is saved in {StoreName}, for this user on this machine."
            : CanStore ? "No key is set. The last 10 builds are not listed; everything else works."
            : $"No key is set. On this system it can only come from the {EnvironmentVariable} environment variable.";

        /// <summary>The key, for a request header only; empty when none is set.</summary>
        internal static string Read()
        {
            string environment = FromEnvironment;
            return environment.Length > 0 ? environment : ReadStored();
        }

        public static bool Save(string key, out string message)
        {
            string value = (key ?? string.Empty).Trim();
            if (value.Length < 16 || value.Length > 128 || !value.All(c => c < 128 && char.IsLetterOrDigit(c)))
            {
                message = "That does not look like a Steamworks Web API key: it is 32 letters and digits.";
                return false;
            }

            try
            {
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    WindowsWrite(value);
                }
                else if (Application.platform == RuntimePlatform.OSXEditor)
                {
                    MacSecurity($"add-generic-password -U -a {MacQuote(Environment.UserName)} -s {MacQuote(MacService)} -w {MacQuote(value)}\n");
                    macCache = default;
                }
                else
                {
                    message = $"This system has no store for it: set the {EnvironmentVariable} environment variable instead.";
                    return false;
                }
            }
            catch (Exception exception)
            {
                message = "The key could not be saved: " + exception.Message;
                return false;
            }

            message = $"Web API key saved in {StoreName}. It stays on this machine.";
            return true;
        }

        public static bool Remove(out string message)
        {
            try
            {
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    CredDelete(Target, CredTypeGeneric, 0);
                }
                else if (Application.platform == RuntimePlatform.OSXEditor)
                {
                    MacSecurity($"delete-generic-password -s {MacQuote(MacService)}\n");
                    macCache = default;
                }
            }
            catch (Exception exception)
            {
                message = "The key could not be removed: " + exception.Message;
                return false;
            }

            message = FromEnvironment.Length > 0
                ? $"Removed the saved key. The {EnvironmentVariable} environment variable still sets one."
                : "Web API key removed from this machine.";
            return true;
        }

        // Asking the Keychain starts a process, so its answer is kept for a few seconds.
        private static (string Value, double At, bool Set) macCache;

        private static string ReadStored()
        {
            try
            {
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    return WindowsRead();
                }

                if (Application.platform == RuntimePlatform.OSXEditor)
                {
                    double now = EditorApplication.timeSinceStartup;
                    if (!macCache.Set || now - macCache.At > 10d || now < macCache.At)
                    {
                        macCache = (MacFind(), now, true);
                    }

                    return macCache.Value;
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[BuildUploader] The saved Web API key could not be read: " + exception.Message);
            }

            return string.Empty;
        }

        // ── macOS Keychain, through Apple's security tool ──

        private static string MacQuote(string value) => "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>Runs one command of <c>security -i</c>, which reads it from its input: the key is on no command line.</summary>
        private static void MacSecurity(string command)
        {
            using (Process process = Process.Start(new ProcessStartInfo
                   {
                       FileName = "/usr/bin/security",
                       Arguments = "-i",
                       UseShellExecute = false,
                       CreateNoWindow = true,
                       RedirectStandardInput = true,
                       RedirectStandardOutput = true,
                       RedirectStandardError = true
                   }))
            {
                if (process == null)
                {
                    throw new IOException("security could not be started.");
                }

                process.StandardInput.Write(command);
                process.StandardInput.Close();
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
            }
        }

        private static string MacFind()
        {
            using (Process process = Process.Start(new ProcessStartInfo
                   {
                       FileName = "/usr/bin/security",
                       Arguments = $"find-generic-password -s {MacQuote(MacService)} -w",
                       UseShellExecute = false,
                       CreateNoWindow = true,
                       RedirectStandardOutput = true,
                       RedirectStandardError = true
                   }))
            {
                if (process == null)
                {
                    return string.Empty;
                }

                string output = process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
                return process.ExitCode == 0 ? output.Trim() : string.Empty;
            }
        }

        // ── Windows Credential Manager ──

        private const uint CredTypeGeneric = 1;
        private const uint CredPersistLocalMachine = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public uint Flags;
            public uint Type;
            [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
            [MarshalAs(UnmanagedType.LPWStr)] public string Comment;
            public long LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            [MarshalAs(UnmanagedType.LPWStr)] public string TargetAlias;
            [MarshalAs(UnmanagedType.LPWStr)] public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential credential, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, uint type, uint flags);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);

        private static void WindowsWrite(string value)
        {
            byte[] blob = Encoding.Unicode.GetBytes(value);
            IntPtr memory = Marshal.AllocHGlobal(blob.Length);
            try
            {
                Marshal.Copy(blob, 0, memory, blob.Length);
                var credential = new Credential
                {
                    Type = CredTypeGeneric,
                    TargetName = Target,
                    Comment = "Steamworks Web API key, saved by Build Uploader for Steam (Unity)",
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = memory,
                    Persist = CredPersistLocalMachine,
                    UserName = Environment.UserName
                };
                if (!CredWrite(ref credential, 0))
                {
                    throw new IOException("Windows Credential Manager refused it (error " + Marshal.GetLastWin32Error() + ").");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
            }
        }

        private static string WindowsRead()
        {
            if (!CredRead(Target, CredTypeGeneric, 0, out IntPtr pointer) || pointer == IntPtr.Zero)
            {
                return string.Empty;
            }

            try
            {
                var credential = Marshal.PtrToStructure<Credential>(pointer);
                return credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0
                    ? string.Empty
                    : Marshal.PtrToStringUni(credential.CredentialBlob, (int)credential.CredentialBlobSize / 2);
            }
            finally
            {
                CredFree(pointer);
            }
        }
    }

    /// <summary>A small JSON reader that keeps every number as its text, so 64-bit IDs lose no digits.</summary>
    internal static class MiniJson
    {
        internal sealed class Node
        {
            public string Key = string.Empty;

            /// <summary>A string or number as written; empty for an object or a list.</summary>
            public string Scalar = string.Empty;

            public bool IsScalar;
            public List<Node> Children = new();

            public bool Has(string key) => Children.Any(child => child.IsScalar && string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase));

            /// <summary>The first of these keys that holds a value, whatever its case; empty when none does.</summary>
            public string Text(params string[] keys)
            {
                foreach (string key in keys)
                {
                    Node child = Children.Find(each => each.IsScalar && string.Equals(each.Key, key, StringComparison.OrdinalIgnoreCase));
                    if (child != null)
                    {
                        return child.Scalar;
                    }
                }

                return string.Empty;
            }
        }

        public static Node Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            int position = 0;
            try
            {
                return Value(json, ref position, string.Empty);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Node Value(string json, ref int position, string key)
        {
            Skip(json, ref position);
            var node = new Node { Key = key };
            char c = json[position];
            if (c == '{')
            {
                position++;
                while (true)
                {
                    Skip(json, ref position);
                    if (json[position] == '}')
                    {
                        position++;
                        return node;
                    }

                    string name = String(json, ref position);
                    Skip(json, ref position);
                    if (json[position++] != ':')
                    {
                        throw new FormatException();
                    }

                    node.Children.Add(Value(json, ref position, name));
                    Skip(json, ref position);
                    if (json[position] == ',')
                    {
                        position++;
                    }
                }
            }

            if (c == '[')
            {
                position++;
                while (true)
                {
                    Skip(json, ref position);
                    if (json[position] == ']')
                    {
                        position++;
                        return node;
                    }

                    node.Children.Add(Value(json, ref position, string.Empty));
                    Skip(json, ref position);
                    if (json[position] == ',')
                    {
                        position++;
                    }
                }
            }

            node.IsScalar = true;
            if (c == '"')
            {
                node.Scalar = String(json, ref position);
                return node;
            }

            int start = position;
            while (position < json.Length && ",}] \t\r\n".IndexOf(json[position]) < 0)
            {
                position++;
            }

            node.Scalar = json.Substring(start, position - start);
            return node;
        }

        private static void Skip(string json, ref int position)
        {
            while (char.IsWhiteSpace(json[position]))
            {
                position++;
            }
        }

        private static string String(string json, ref int position)
        {
            if (json[position] != '"')
            {
                throw new FormatException();
            }

            var text = new StringBuilder();
            for (int i = position + 1; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"')
                {
                    position = i + 1;
                    return text.ToString();
                }

                if (c != '\\')
                {
                    text.Append(c);
                    continue;
                }

                char escaped = json[++i];
                switch (escaped)
                {
                    case 'n': text.Append('\n'); break;
                    case 't': text.Append('\t'); break;
                    case 'r': text.Append('\r'); break;
                    case 'b': text.Append('\b'); break;
                    case 'f': text.Append('\f'); break;
                    case 'u':
                        text.Append((char)int.Parse(json.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: text.Append(escaped); break;
                }
            }

            throw new FormatException();
        }
    }
}
