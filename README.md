# Build Uploader for Steam

Build your Unity game for every platform and upload it to Steam from one editor window: SteamCMD setup, depots, one-click uploads, size reports, and an API for CI and AI agents. No hand-written VDF scripts, no command line.

![The Upload tab](AssetStore/Images/01_upload.png)

*An independent tool, not made, endorsed or sponsored by Valve. See [Trademarks](#trademarks).*

## Get it

**With Package Manager (git URL):**

1. In Unity, open **Window > Package Manager**, press **+** and pick **Install package from git URL…**
2. Paste:
   ```
   https://github.com/MetinEryilmaz/BuildUploaderForSteam.git?path=/Assets/BuildUploader#v1.6.0
   ```
   The `#v1.6.0` pins the version. To update later, install the same URL with a newer tag from [Releases](../../releases).
3. Open **Tools > Build Uploader for Steam**. A short setup connects SteamCMD and your Steam account.

**Or as a .unitypackage:** download `BuildUploaderForSteam-<version>.unitypackage` from [Releases](../../releases) and import it with **Assets > Import Package > Custom Package…**

Installed from a git URL, the package is read-only, so SteamCMD and its login go in your project's `UserSettings/SteamBuildUploader/SteamCMD` (left out of git by Unity's standard `.gitignore`).

## What it does

- **Profiles:** build your release, demo, playtest or development builds in one batch, each into its own folder. It uses Unity 6 Build Profiles when you have them.
- **One-click upload:** every platform of a version goes up as one Steam build, so they can all go live on the same branch. The Upload tab shows every file before anything is sent.
- **No platform left behind:** built only the Mac version today? Steam keeps the Windows depot of the branch the build is set live on, and the tool says before the upload whether that branch has one. Or it downloads the Windows depot as Steam has it and sends both as one Steam build.
- **Never ships what it shouldn't:** Burst and IL2CPP debug folders, `.pdb` files and `steam_appid.txt` stay out of your depots.
- **Size reports:** see what each build is made of, and compare two builds to find what grew.
- **Build types and `BuildInfo.cs`:** your game knows its build type, App ID and version without a recompile.
- **Build actions:** call your own methods before and after each build, set up like a UI Button's On Click.
- **Steamworks check:** finds and fixes problems with `steam_appid.txt`, Steam start-up code and the restart App ID.
- **Team-ready:** the config is an asset you commit; each teammate only sets up SteamCMD and their own login.
- **Steamworks shortcuts:** buttons that open your app's Depots, Launch options and Builds pages.
- **API:** `BuildUploader.Api` for scripts, CI jobs and AI agents, with an `AGENTS.md` guide.
- **Skills for AI agents:** seven Claude Code skills (set up, build, upload, reports and more), installed into your project with one button.

| Build | Size report | Compare two builds |
| --- | --- | --- |
| ![Build](AssetStore/Images/02_build.png) | ![Report](AssetStore/Images/04_report.png) | ![Compare](AssetStore/Images/05_compare.png) |

## Requirements

- Unity 2022.3 or newer; tested on Unity 6.3 and 6.6.
- Building: any platform Unity builds for. Uploading: the Windows or macOS editor.
- **SteamCMD**, Valve's free command-line Steam client. It is not included; the tool offers to download it from Valve.
- A Steamworks partner account with upload rights for your app.
- Your Steam password and Steam Guard code are typed only into SteamCMD's own terminal. The tool never asks for, sees or stores them.
- Optional: a Steamworks Web API key, to list an app's past Steam builds. It is Valve's free service, used under Valve's terms ([Steam Web API Terms of Use](https://steamcommunity.com/dev/apiterms)). The key stays in your system's credential store, never in the project. Everything else works without it.

## Documentation

- [`Assets/BuildUploader/README.md`](Assets/BuildUploader/README.md): the full manual.
- [`Assets/BuildUploader/AGENTS.md`](Assets/BuildUploader/AGENTS.md): the scripting API, for CI and AI agents.
- [`Assets/BuildUploader/CHANGELOG.md`](Assets/BuildUploader/CHANGELOG.md): what changed in each version.

## This repository

It is the Unity project the tool is developed in (Unity 6.6). Only `Assets/BuildUploader` is the tool; `AssetStore/Images` holds the store screenshots.

## License

MIT; see [LICENSE](LICENSE). The copy on the Unity Asset Store comes under the Asset Store EULA instead.

The tool works with third-party software that is **not** included: SteamCMD (Valve Corporation, under Valve's terms), Steamworks.NET (MIT) and SteamManager.cs (public domain). See [`Third-Party Notices.txt`](Assets/BuildUploader/Third-Party%20Notices.txt).

## Trademarks

Steam, Steamworks and SteamCMD are trademarks and/or registered trademarks of Valve Corporation in the U.S. and/or other countries. Build Uploader for Steam is not made, endorsed or sponsored by Valve Corporation, nor affiliated with it.
