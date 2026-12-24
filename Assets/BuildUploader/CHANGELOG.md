# Changelog

## 1.6.1

An upload or download whose SteamCMD never started now says so, and the tool gets it started when it can.

- **Fixed: an upload could fail with "The SteamCMD window was closed before the upload finished" though no window had run and nothing was sent.** When the `SteamUploaderTemp` folder of an earlier upload could not be deleted at first, the tool kept trying for a minute. An upload started while it was still trying had its own files deleted by that leftover try, script included, before SteamCMD's window could run it.
- SteamCMD's window is opened a second time when it has not run its script after 15 seconds. Windows hands a new console window to its terminal app, and now and then that takes long or does not happen. Only one of the two windows can run SteamCMD: the script takes a mark when it begins, and a window that does not get the mark ends at once.
- **"SteamCMD never started" is its own message**, for uploads and downloads. It says whether the script was gone or the window never ran it, what Windows said if it said anything, and that nothing was sent, so the same upload can be started again. Before, this was reported as a closed window.
- When the tool gives up on a window, it takes the script's mark itself, so a window that opens later cannot start an upload no one is watching.
- SteamCMD gets its 30 seconds to appear from the moment its script begins, not from when the window was asked for.
- Starting an upload while Steam is still being asked for its builds now gives up that question. Before, the question could start a second SteamCMD beside the upload's, and end the upload's SteamCMD when its own time ran out.
- Scripts and agents: `Api.UploadStatus()` gains `last.neverStarted`. True means SteamCMD never ran and `Api.Upload` can be called again.

## 1.6.0

One platform's upload can keep the other platforms without downloading anything: Steam merges a build with the one a branch had when it is set live there.

- **Set live on**, on the Upload tab: the beta branch this upload goes live on. It starts as the app's own *Set live branch* and changes this upload only; the config is not touched. Empty sets nothing live. "default" and "public" are refused, as Steam only lets that branch be set live on the Steamworks site.
- **The tool now says what becomes of a missing depot.** When an upload is set live on a branch, Steam merges it with the build that branch had: depots the upload lacks are kept from it, in a second build named "Merged build … into build …", and that one goes live. For each missing depot the Upload tab says one of: Steam keeps it from the branch, the branch has none either (its players would get no files), or the tool cannot tell. It never guesses: a password-protected branch is not in what Steam tells SteamCMD, so those are "cannot tell".
- An upload that sets nothing live is merged the same way when you set it live on the Steamworks Builds page, on any branch including the default one. The Build Change Preview page there says so before you confirm. For such an upload the Upload tab shows a note, not a warning.
- **Upload** asks "Upload without every platform?" only when the upload itself would set a branch live that lacks the depot, or that the tool cannot see.
- With no branch set and Steam's answer at hand, a missing depot offers a button for each branch that holds it, such as **Set live on beta: keeps Windows**. **Ask Steam** on the note asks which build each branch holds.
- The result says which branch the build went live on, and that the reported build ID can be the merged build's: SteamCMD names only that one, and the upload itself is listed just under it on the Builds page.
- Scripts and agents: `Api.Upload` and `Api.PreviewUpload` take `branch`, for this upload only. Each `missing` entry has `branch`, `outcome` (`Kept`, `Lost`, `Unknown`, `NoBranch`) and `kept`. `requireAllDepots: true` now passes when every missing depot is kept by Steam, and refuses when one is lost, cannot be told, or no branch is named. `Api.UploadStatus()` gains `last.setLive` and `last.mayBeMerged`; `Api.ListSteamBuilds()` gains `branches`, the branches Steam's answer names; `PreviewUpload` gains `setLive`.
- After an upload that was set live on a branch, the tool forgets what Steam said about the app, so an old answer is never used for the next upload.
- Corrected: 1.5 said that uploading only one platform always leaves the other platform's players without files once the build is live. That is true only when the build of the branch it goes live on lacks that depot too. The warnings, `AGENTS.md`, `Api.Help()` and the `steam-missing-platform` and `steam-upload` skills now say so.
- The merge is what Steam has been seen to do on real uploads. Valve's documentation does not describe it.

## 1.5.1

macOS fixes, found on a real upload from a Mac.

- Fixed (macOS): the tool read the Steam app's console log, not SteamCMD's. SteamCMD writes its log beside `steamcmd.sh`; the tool looked in `~/Library/Application Support/Steam/logs`, which is the Steam app's when it is installed. **Get it from Steam…** and `Api.ListSteamBuilds` read that log, so on such a Mac they would not have seen SteamCMD's lines. Uploads were still confirmed, from SteamPipe's own log.
- macOS: when no login is saved, the tool now says why that can happen. SteamCMD shares its settings file with the Steam app on a Mac, and opening the Steam app may clear SteamCMD's saved login. The next upload then needs the password and Steam Guard code again.
- The saved-login check looks in both folders SteamCMD uses on macOS and matches section names in any letter case.

## 1.5.0

Uploading one platform no longer takes the others off Steam.

- **Warning when a Steam build would lack a platform.** A Steam build holds one version of each depot. Uploading only the macOS build makes a Steam build with no Windows depot, and Windows players on that branch get no files. The Upload tab now says so in plain words, names the depot, and **Upload** asks before sending such a build. `Api.PreviewUpload` lists these depots under `missing`; `Api.Upload` carries the warning in `problems` and refuses with `requireAllDepots: true`.
- **Get it from Steam…** on a missing depot lists the versions Steam holds (the build each branch has now, with branch, Steam build ID, description, date and size), downloads the one you pick with SteamCMD, and sends it again with your build as one Steam build. Steam already has those files, so nothing new is stored: the depot keeps its manifest ID and the upload takes seconds. Tick **Delete it after the upload**, or keep the folder in the builds folder. A manifest ID pasted from the Steamworks Builds page works too.
- Downloads are listed on the Builds tab with a **from Steam** badge, pair only with the release they were downloaded for, and go up exactly as Steam has them.
- A download you cancel picks up where it stopped when you start the same version again. SteamCMD prints nothing while it downloads, so the Upload tab and `Api.DownloadStatus()` show how much is on disk so far. Files of another version left in SteamCMD's download folder are cleared first, or set aside when the tool did not put them there.
- **Optional: the app's last 10 Steam builds**, with a Steamworks Web API key (Valve's free service, under Valve's terms) saved under **Settings > Steam build history**. The key is kept only in Windows Credential Manager or the macOS Keychain (or read from the `STEAMWORKS_WEB_API_KEY` environment variable), never in the project, and is sent only to Valve. Everything else works without it. Its code is in `Editor/WebApi`, which can be deleted.
- **Skills for AI agents.** The `Skills` folder holds seven Claude Code skills: `steam-setup`, `steam-build`, `steam-upload`, `steam-missing-platform`, `steam-build-reports`, `steam-delete-builds` and `steam-build-types`. **Settings > Scripts and AI agents > Install Claude Code skills** copies them into `.claude/skills` in your project; `Api.InstallSkills()` does the same.
- New for scripts and agents: `Api.ListSteamBuilds`, `Api.DownloadDepot`, `Api.DownloadStatus`, `Api.CancelDownload`, `Api.InstallSkills`. `Api.Status()` gains `download`, `steamBuildHistory` and `skills`; `Api.ListBuilds()` marks downloads with `fromSteam`. `"latest"` means the newest build made here, never a download.
- `AGENTS.md` documents the flow, with an example.

## 1.4.2

- Fixed: the tool reported its version as 1.4.0 (in `Api.Status()` and `Api.Version`).

## 1.4.1

- Can be installed with Package Manager from the GitHub repository: **+ > Install package from git URL…** with `https://github.com/MetinEryilmaz/BuildUploaderForSteam.git?path=/Assets/BuildUploader`. See **Installing from GitHub with Package Manager** in the README.

## 1.4.0

Ready for the Unity Asset Store.

- **Get Steamworks.NET** replaces **Install Steamworks.NET**. It opens Steamworks.NET's install guide and copies its Package Manager git URL; you add the package with **+ > Install package from git URL**. Asset Store tools may not add packages to a project themselves. The tool still checks whether your game has it.
- New `Third-Party Notices.txt`: the software the tool works with (SteamCMD, Steamworks.NET, SteamManager), where each comes from, and its license. None of it is in the package.
- The main toolbar button no longer shows itself the first time: that needed a part of Unity that is not public. Right-click the toolbar and tick **Build Uploader for Steam** to show it.
- `BuildInfo.cs` reads its values again each time play mode starts, so it is right when **Enter Play Mode Options** skip reloading scripts. Press **Make BuildInfo.cs** on the Settings tab again to get this.
- Fixed: Unity 6.6 warned (UAC0005) about how the tool listed loaded assemblies.
- The setup window no longer says "Installed" twice before SteamCMD first runs.

## 1.3.0

- **Joining a project that is already set up** (cloned from a teammate's repository): the setup no longer asks for a new App ID and config. It asks only for this computer's part, SteamCMD and your own Steam login, and opens by itself the first time the project is opened on a computer without them. **Tools > Build Uploader for Steam Setup…** does the same; **New…** in the window's header still makes another config.
- Fixed: an upload that went up could end with an "upload failed" popup. When SteamCMD updates itself it starts again as a new process, and the first one exits; the tool took that for the end of the upload. It now waits until SteamCMD's log names the new build or no SteamCMD is left running, and also reads the log SteamCMD set aside when it reached 1 MB during the upload.
- When an upload is done, the popup has a button to the Builds page of the app it went to. When SteamCMD ends without an error but does not name the build, the popup says to check that page instead of calling it failed (`Api.UploadStatus()` state `Unconfirmed`). The failed popup has the button too.
- Steamworks buttons: **Steamworks builds** on the Builds tab; **All apps** on Settings > Steam apps, and for each app with an App ID, **Depots**, **Launch options** (where the game's .exe is set), **Builds** and **App page**.
- The Report and Compare tabs are one **Reports** tab, with **One build** and **Compare two** at its top. **Settings** is the last tab.
- Fixed: importing the package logged "Unknown pseudo class first-child" for its style sheet, and on Unity 6.6 an obsolete-API warning.

## 1.2.0

- **Renamed to Build Uploader for Steam**, so the product name, code and folders do not lead with Valve's trademark: the namespace is `BuildUploader` (was `SteamBuildUploader`), the assembly `BuildUploader.Editor`, the menu **Tools > Build Uploader for Steam**, and the package folder `Assets/BuildUploader`. Scripts that call `SteamBuildUploader.Api` now call `BuildUploader.Api`. Your config, settings, saved login, build folders and build actions keep working. The window, the setup and the README say the tool is independent of Valve.
  **To update from 1.1:** delete the `Editor` folder inside `Assets/SteamBuildUploader`, rename `Assets/SteamBuildUploader` to `BuildUploader`, then import. Otherwise Unity keeps two copies of some files and reports errors.
- The tool finds its own files (assembly, styles, icons) by their GUIDs, so renaming or moving its folder does not break it.
- Steam apps hold a depot per platform (Windows, macOS, Linux or any). A profile uploads to the depot of the platform it builds, and the Settings tab edits each app with its depots.
- One upload sends every platform of a version: the picked build goes up with the same app's builds of the same version and build type for its other depots, as one Steam build. The Upload tab lists them under **Depots in this upload**, each with its files and scripts. Several apps (the game and its demo) go up in one SteamCMD run.
- The Upload tab warns that macOS and Linux builds uploaded from Windows lose their executable permission, and that two builds for one depot cannot go up together.
- A macOS profile in a Windows or Linux editor is flagged **build on a Mac**, and **Build** asks before building it: made there, the app cannot be code-signed (Apple silicon Macs refuse it), loses its executable flag on Windows, and fails outright with IL2CPP. `Api.Status()` lists it under each profile's `warnings`.
- The page lays itself out again when a profile's target or Build Profile changes, so its depot and warnings are current.
- Build types (Release, Demo, Playtest, Dev, or the values of the game's own enum): each profile has one. **Make BuildInfo.cs** writes `BuildInfo` and `BuildType` for the game to read, stamped per build without recompiling. **Play mode acts as** sets what the editor plays as and writes its App ID into `steam_appid.txt`. Optional `BUILD_<TYPE>` defines.
- **Each build also sets**: link build values (build type, App ID, depot, version, platform, profile name, development) to a field in your own config script or a property on your own asset; put back after the batch. Build actions get the build type, App ID, depot and platform in `BuildActionContext`.
- Folder name tokens `{buildtype}` and `{platform}`. The Builds tab shows each build's build type and platform.
- `Api.BuildTypes()`, `Api.SetPlayMode()`, `Api.GenerateBuildInfo()`; `Api.Status()` lists apps with their depots and the build types; `Api.Upload()` and `Api.PreviewUpload()` send a version's depots together (`together: false` for one build).
- **Share with my other projects…** (Settings tab, off by default): one SteamCMD and one login for every Unity project on the machine, kept outside the projects. `Api.ShareSteamCmd()`. The Steam account name is also remembered for your other projects.
- A simpler window: **Build** and **Upload to Steam** as big buttons on top of every tab, each with a **▾** to pick which profiles to build or which build to upload, with one line saying what to do next and a button that goes there. The Build tab starts with the profiles; Output, Play mode and the Upload tab's build, Steam, scripts and file lists, and the Settings tab's Steamworks, build types, uploads, what ships, every build and agent cards fold away (click a title to open; remembered per computer). The Actions tab moved to the end.
- A new setup for people who have never built a game: a welcome with the main features (and all of them on request), **Connect to Steam** (SteamCMD with the login inside it, and whether the game has Steamworks), where builds go, and **Your game on Steam** with more depots and apps on the same page. It ends with what to set once on the Steamworks site, each with a link.
- A profile that cannot build says so: when the platform's Build Support module is not installed, and when the Scene List is empty (for profiles without a Unity Build Profile).
- A config from 1.1 is updated when opened: each app gets a depot for its profiles' platform, the same App ID entered twice becomes one app, and each profile gets a build type.

## 1.1.1

- Fixed: logging in and uploading on Windows could stop with "'steamcmd.exe' is not recognized" where `NoDefaultCurrentDirectoryInExePath` is set. The scripts now run `.\steamcmd.exe` from SteamCMD's folder.

## 1.1.0

- Report tab: one build, picked on the page, with a summary (upload size, key numbers, what it is made of as coloured bars) before the details. `Api.BuildReport()` gives agents the same.
- Compare tab: any two builds or kept reports side by side, laid out like a hardware comparison: verdict, key differences, specs as paired bars, breakdown by group and asset type, then every change, filtered by grown, shrunk, added or removed, and saved as text. `Api.CompareBuilds()` gives agents the same.
- Delete, keep report: a deleted build can keep its size report (Unity's own several-MB build report copy goes), listed under Kept reports on the Builds tab and in the Report and Compare pickers. `Api.DeleteBuild()` and `Api.ListBuilds()` cover it for agents.
- Fixed: the package no longer fails to compile on newer Unity versions (seen on macOS): it stopped using `GetInstanceID()`.

## 1.0.0

First release.

- One window, **Tools > Steam Build Uploader**, with Build, Actions, Builds, Upload, Report and Settings tabs. It lays out side by side in a wide window and stacks in a narrow one.
- On Unity 6.3 and newer, a button at the right of the main toolbar opens the window. It is shown once; right-click the toolbar to hide or show it.
- Batches of build profiles, each with its own app, Build Profile or platform, options, source and asset overrides. Overrides are put back when the batch ends, also after a script reload or a failed build.
- Build actions: call public methods of your scripts and assets before and after a batch and around each build, with typed parameters and a `BuildActionContext`.
- A setup window opens the first time the package is in a project without a config. It asks one question per page (game name, App ID, depot, build folder, Steam account, SteamCMD), shows the answers to check, and makes the config. `Api.CreateConfig` does the same for scripts and agents.
- SteamCMD lives in the package's own `SteamCMD~` folder: installed from Valve with one button (it updates itself whenever it runs), never imported by Unity or committed to git. Log in once in SteamCMD's own window and see whether a login is saved. Your own SteamCMD (such as the Steamworks SDK's) can be used instead.
- Uploading works in the Windows and macOS editors. On macOS the tool installs Valve's macOS SteamCMD and runs the login and uploads in Terminal.
- Uploads are staged in a `SteamUploaderTemp` folder next to the build, hard-linked rather than copied, and deleted when SteamCMD is done; the SteamPipe logs are kept with the build.
- Upload preview: files, sizes, what is left out, and the exact app and depot scripts, before anything is sent. Preview-only uploads, build descriptions, and a warning when `steam_appid.txt` would ship.
- Steamworks in the game: checks that Steamworks.NET is in the project, that `steam_appid.txt` holds the App ID, that something starts Steam, and that `SteamAPI.RestartAppIfNecessary` gets the App ID, with a fix for each: install Steamworks.NET, write the file, add SteamManager to the first scene, set the App ID.
- `SteamBuildUploader.Api` for scripts, CI and AI agents: JSON results, no dialogs. See `AGENTS.md`.
- Per-user values (Steam account, SteamCMD folder) are kept in `UserSettings`, out of the shared config.
