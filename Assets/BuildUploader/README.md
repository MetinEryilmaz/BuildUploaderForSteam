# Build Uploader for Steam

Build your Unity game in one or more configurations and upload a build to Steam, from one editor window.

*An independent tool, not made or endorsed by Valve. See **Trademarks** at the end.*
Open it with **Tools > Build Uploader for Steam**. On Unity 6.3 and newer it also has a main toolbar button: right-click the toolbar and tick **Build Uploader for Steam** to show it. The first time, a short setup walks through connecting to Steam and makes the config.

Two big buttons sit on top of every tab: **Build** builds every profile that is on, and **Upload to Steam** opens the newest build on the Upload tab. The **▾** beside **Build** ticks which profiles it builds, or builds one on its own; the **▾** beside **Upload to Steam** picks another of the latest builds (a new batch goes back to the newest). Next to them, one line says what to do next, with a button that goes there. Cards with detail most builds never need start folded; click a card's title to open it.

- **Build**: a batch builds every profile that is on (a development build, a demo, the release…), each into its own dated folder.
- **Builds**: every finished build in the output folder, with its version, build type, platform, size and Steam app. **Delete, keep report** deletes a build but keeps its size report, which waits under **Kept reports** at the bottom (folded away) and stays in the **Reports** pickers. **Steamworks builds** opens the app's Builds page on Steamworks, where uploads are set live.
- **Upload**: everything an upload will send and do, laid out before you press Upload: every platform of a version goes up together as one Steam build. SteamCMD then runs in its own window. **Set live on** names the beta branch this upload goes live on. When a platform has no build on this computer, the tab says what becomes of it: Steam keeps that platform's depot from the branch the upload is set live on, or its players would get no files. **Get it from Steam…** downloads that platform's depot as Steam has it and sends it along.
- **Reports**: **One build**, picked at the top: its upload size, key numbers and what it is made of (game content, code, engine… and textures, models, audio…) as coloured bars, then its largest files and source assets. **Compare two**: two builds picked side by side, then **Compare**: the two facing each other with the verdict, where each is heavier, their specs as paired bars, a breakdown by group and asset type, and every change, filtered to what grew, shrank, was added or removed, and saved as text.
- **Actions**: call your own methods before and after the batch and around each build, picked like a UI Button's On Click.
- **Settings**: SteamCMD, your Steam account, the Steam apps and their depots, the build types, what never ships, and whether the game's own Steamworks setup is ready. Once an app's App ID is in, buttons open its **Depots**, **Launch options**, **Builds** and app page on Steamworks; **All apps** opens the list of your apps.

Scripts, CI jobs and AI agents can do all of it through `BuildUploader.Api` (see `AGENTS.md`).

## Requirements

- Building: any platform Unity builds for.
- Uploading: the Windows or macOS editor. SteamCMD runs in a console window on Windows and in Terminal on macOS (see **macOS** below).
- A Steamworks app you can upload to, and a Steam account with the *Edit App Metadata* and *Publish App Changes* permissions on it.
- **SteamCMD**, Valve's command-line Steam client, for uploading. It is not in the package: the tool downloads it from Valve when you press **Install SteamCMD** (Settings tab) or **Download SteamCMD** (setup). See `Third-Party Notices.txt`.
- Optional, for your game's own Steam features: **Steamworks.NET** (MIT license), which you add through Package Manager. The tool only checks for it.
- Optional, to list an app's past Steam builds: a **Steamworks Web API key**. It is Valve's service, free of charge, and used under Valve's terms (your Steamworks agreement and the [Steam Web API Terms of Use](https://steamcommunity.com/dev/apiterms)). Everything else works without it. See **Steam build history and the Web API key**.
- Made and tested on Unity 6. Written to compile on Unity 2021.3 and newer; Unity 6 Build Profiles are used when present.

## Installing from GitHub with Package Manager

Instead of importing the package into `Assets`, you can add it from its GitHub repository:

1. Open **Window > Package Manager**, press **+**, and pick **Install package from git URL…**
2. Paste `https://github.com/MetinEryilmaz/BuildUploaderForSteam.git?path=/Assets/BuildUploader#v1.6.0` (the part after `#` picks the version; leave it out to always get the newest).
3. If the project already has `Assets/BuildUploader`, delete that folder, but move `Assets/BuildUploader/SteamCMD~` to `UserSettings/SteamBuildUploader/SteamCMD` first to keep your Steam login.

A package from a git URL is read-only, so SteamCMD goes in `UserSettings/SteamBuildUploader/SteamCMD` (see **Where files go**). Your config asset, settings and builds stay as they are.

## Updating from 1.1 (Steam Build Uploader)

Version 1.2 renamed the tool and its folder. Before importing it:

1. In Unity's Project window, delete the `Editor` folder inside `Assets/SteamBuildUploader`.
2. Rename `Assets/SteamBuildUploader` to `BuildUploader`.
3. Import the new package.

Your config, settings, builds and Steam login stay. Importing without these steps leaves two copies of some files, and Unity reports errors.

## First upload, step by step

1. **Setup**: it opens by itself the first time the package is in a project with no config, and takes about five minutes. Open it again with **Tools > Build Uploader for Steam Setup…**, or **New…** in the main window's header to make another config.
   1. **Welcome**: what the tool does; **See everything it does** lists it all.
   2. **Connect to Steam**: what the tool depends on. **SteamCMD**, Valve's uploader, is needed to upload: **Download SteamCMD** gets it (about 3 MB) into the tool's own `SteamCMD~` folder. Once it is there, **Log in to Steam** appears inside it: type the account name, press **Log in…**, and type the password and Steam Guard code in SteamCMD's own window, which is Valve's software. SteamCMD keeps the login; later uploads do not ask. **Steamworks in your game** is the game's own dependency, not the tool's: it says whether the game has Steamworks, and **Get Steamworks.NET…** opens its install guide.
   3. **Where builds go**, and whether Unity can build: the platform's Build Support module, and scenes in the Scene List.
   4. **Your game on Steam**: name, App ID and Windows depot (App ID + 1 is filled in); **+ macOS depot**, **+ Linux depot** and **+ Another app** (a demo, a playtest) add more. Each gets a profile that builds it.
   5. **Done**: what is left to do once on the Steamworks site, each with a link: the launch option, the depots in the store package, publishing, and setting the first build live.

   The config is saved as `Assets/SteamBuildConfig.asset`. Commit it: it holds nothing personal.
2. **Build** on top builds every profile that is on.
3. **Upload to Steam** on top opens the newest build. Read the Upload tab, add a description, press **Upload**.
4. When SteamCMD finishes, a popup says how it went, with a button to the app's **Builds** page on Steamworks. Set the build live there on the default branch. For a beta branch, give the app a *Set live branch* on the Settings tab, or type one under **Set live on** on the Upload tab for that upload only, to have that done for you.

Anything the setup left open is on **Settings > Steam setup on this machine**, and the line next to the big buttons points to it.

**Joining a project that is already set up** (cloned from a teammate's repository, say): the config came with the project, so the setup asks only for this computer's part, **Connect to Steam**: SteamCMD, and your own Steam login. It opens by itself the first time the project is opened on a computer without them, and **Tools > Build Uploader for Steam Setup…** opens it again. Logins never travel with the project: everyone uploads with their own Steam account, which needs upload permission on the app in Steamworks.

Your account name is kept per user, in `UserSettings/SteamBuildUploader.asset`, which Unity's standard .gitignore leaves out, and remembered for your other projects on the same machine. Your password never passes through Unity.

**Several projects on one machine:** each project keeps its own SteamCMD, and so logs in once of its own. To log in once for all of them, press **Share with my other projects…** on the Settings tab: SteamCMD and its saved login move to a folder outside every project (`%LOCALAPPDATA%\BuildUploader\SteamCMD` on Windows, `~/Library/Application Support/BuildUploader/SteamCMD` on macOS), and every project on the machine uses it. **Stop sharing** gives each project its own again.

## Where files go

```
Assets/BuildUploader/SteamCMD~/        SteamCMD and the login it keeps (made by Install SteamCMD)
<your output folder>/
    MyGame_v1.2.3 MAIN/                     a build
    SteamUploaderTemp/                      only while an upload runs
        content/<depot id>/                 each depot's files, minus the folders that never ship
        scripts/                            the app and depot scripts for SteamCMD
        output/                             SteamPipe's logs
```

- **SteamCMD~**: Unity skips folders whose names end in `~`, so none of SteamCMD's files are imported or built into your game, and they are not exported with the package. A `.gitignore` inside keeps them, and the saved login, out of git. If the package sits somewhere read-only (installed from a registry or git URL), SteamCMD goes in `UserSettings/SteamBuildUploader/SteamCMD` instead. Already have SteamCMD, such as the Steamworks SDK's `tools/ContentBuilder`? **Use your own SteamCMD…** on the Settings tab.
- **SteamUploaderTemp**: made next to the build when an upload starts and deleted for good (not to the recycle bin) when SteamCMD is done. Files are hard-linked from the build rather than copied, so staging is instant and takes no extra disk space; deleting the links leaves the build untouched. The SteamPipe logs are kept in the build's `SteamBuildUploader DONT UPLOAD/upload logs` folder.

## macOS

- **Install SteamCMD** downloads Valve's macOS SteamCMD (`steamcmd_osx.tar.gz`). The login and every upload run `steamcmd.sh` in a Terminal window; type the password and Steam Guard code there, as on Windows.
- SteamCMD for macOS keeps its login in `~/Library/Application Support/Steam`, not in its own folder, and shares that settings file with the Steam app. Opening the Steam app may clear SteamCMD's saved login; the Settings tab then says no login is saved, and you log in once more. Its log stays in its own folder.
- macOS may ask whether Terminal can use the folder your builds are in (Desktop, Documents). Allow it, or SteamCMD cannot read the build.
- If Terminal says `Bad CPU type in executable`, install Rosetta: `softwareupdate --install-rosetta`.
- If macOS says `steamcmd` cannot be opened because its developer cannot be verified, press **Open Anyway** in System Settings > Privacy & Security, then log in again.
- To use the Steamworks SDK's SteamCMD, pick its `tools/ContentBuilder` folder in **Use your own SteamCMD…**; the tool uses the `builder_osx` folder inside.

## Steamworks in the game

Building and uploading need no Steamworks SDK. A game that uses Steam (achievements, the overlay, multiplayer, or making sure players start it through Steam) does. The **Steamworks in the game** card on the Settings tab checks the project for [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET) and offers a fix for each problem:

| Check | Fix |
| --- | --- |
| Steamworks.NET is in the project | **Get Steamworks.NET** opens its install guide and copies its git URL: in Package Manager, press **+ › Install package from git URL**, paste and press **Install** |
| `steam_appid.txt` in the project root holds your App ID (Steam reads it in play mode) | **Write** it. Restart Unity before testing: Steam keeps the App ID it started with |
| Something starts Steam: SteamManager in a scene of the build, or a script of your own that calls `SteamAPI.Init` | **Add SteamManager** downloads it into `Assets/Scripts/Steamworks.NET/`; **Add to** puts it in the build's first scene |
| `SteamAPI.RestartAppIfNecessary` gets your App ID, not `AppId_t.Invalid` | **Set to** your App ID, in the calls that pass a number; a call that passes a variable is left to you |

Each fix asks first. The App ID is the config's first Steam app. Facepunch.Steamworks is recognised, but these checks are for Steamworks.NET. Scripts and agents: `Api.SteamworksStatus()` and `Api.FixSteamworks("...")`.

## Steam apps and depots

On Steam, the game, its demo and a playtest are separate apps, each with its own App ID. An app holds one depot per platform: Windows, macOS, Linux (or one depot for any platform). Add them on the Settings tab under **Steam apps**, with the depot IDs from Steamworks (**SteamPipe > Depots**).

- A profile picks an app; the depot follows from the platform it builds. A profile whose app has no depot for its platform says so.
- An upload sends the picked build together with the same app's newest builds of the same version and build type for its other depots, as one Steam build. The **Depots in this upload** card on the Upload tab lists them; untick one to leave it out.
- The demo is its own app, so it gets its own Steam build. When a batch with **Upload the builds when done** built both, they go up in one SteamCMD run.
- Build the macOS version on a Mac. Made on Windows, the app loses its executable flag and cannot be code-signed, and Apple silicon Macs refuse unsigned apps; Unity also builds IL2CPP for macOS only on a Mac with Xcode. A macOS profile in a Windows or Linux editor shows a **build on a Mac** badge, and **Build** asks first.
- macOS and Linux builds uploaded from Windows lose their executable permission, and players may not be able to start them. Valve's advice is to upload those depots with SteamCMD on a Mac or Linux machine. The Upload tab warns about this; set such a build live on a beta branch and check it first.

A config made before 1.2 is updated when it is opened: each app gets one depot for the platform its profiles build, apps entered twice with the same App ID become one app with two depots, and each profile gets a build type.

## Uploading one platform and keeping the others

A Steam build holds one version of each depot. If you upload only the macOS build, that Steam build has no Windows depot. This happens when each platform is built on its own computer. There are two ways to keep Windows as it is on Steam.

### The easy way: let Steam merge it

When a build is set live on a branch, Steam does not put it there as it is. It makes a second build, named "Merged build … into build …" on the Steamworks Builds page: the new build, plus the depots that the branch's build had and the new build lacks. That merged build goes live. Windows players on the branch keep the files they have, and nothing is downloaded.

It happens both ways a build is set live:

- **By the upload**, on a beta branch: the steps below.
- **By you, on the Steamworks Builds page**, on any branch including the default one. Leave **Set live on** empty, upload, and set the build live there. The Build Change Preview page says that the two builds will be merged, before you confirm.

To set it live with the upload:

1. On the Upload tab, type the beta branch under **Set live on**. It starts as the app's own *Set live branch* and changes this upload only.
2. Read the note on the missing depot:
   - **Steam keeps Windows from beta**: the branch's build holds the Windows depot. Press **Upload**.
   - **Windows players on beta would get no files**: the branch's build has no Windows depot either, so Steam has nothing to keep. Use **Get it from Steam…** below.
   - **Windows: kept only if beta has it**: the tool cannot see what the branch holds. Press **Ask Steam**, or look at the branch's build on the Steamworks Builds page.
3. After the upload, the build ID in the result is the merged build's. The upload itself is listed just under it on the Builds page.

Good to know:

- This is what Steam has been seen to do. Valve's documentation does not describe it, so check the branch on the Builds page after the first time.
- Nothing can be merged when the branch's build lacks that depot too. A new branch has no build yet, so the first build you set live on it must hold every platform.
- The default branch cannot be set live by an upload: Steam only allows that on the Steamworks site. Setting a build live there merges the same way.
- **Ask Steam** reads what each branch holds with your saved SteamCMD login. A password-protected branch is not in Steam's answer, so the tool says it cannot tell for those. It never guesses.
- When no branch is set live and Steam has answered, the missing depot offers a button for each branch that holds it, such as **Set live on beta: keeps Windows**.
- Scripts: `Api.PreviewUpload("latest", branch: "beta")` gives each missing depot an `outcome` (`Kept`, `Lost`, `Unknown`, `NoBranch`), and `Api.Upload("latest", branch: "beta", requireAllDepots: true)` uploads only when every missing depot is kept.

### The sure way: send the other depot again

The Upload tab lists the missing depot in **Depots in this upload**, and **Upload** asks first when the upload would set a branch live that lacks the depot, or that the tool cannot see. To send the other platform's depot again, as it is on Steam:

1. On the Upload tab, press **Get it from Steam…** on the missing depot.
2. Pick a version from the list: the build each branch holds now, with its branch, Steam build ID, description, date and size. Or paste a manifest ID from the Steamworks Builds page.
3. Tick **Delete it after the upload** if you do not want to keep the folder, and press **Download**. SteamCMD downloads the depot in its own window, with your saved login.
4. The download appears in **Depots in this upload**. Press **Upload**: both depots go up as one Steam build.

Good to know:

- The download goes up exactly as Steam has it. Steam already holds those files, so it stores nothing new: the depot gets the same manifest ID again and the upload takes seconds. The rules under **What ships** do not apply to it.
- The folder is listed on the Builds tab with a **from Steam** badge. It pairs only with the release it was downloaded for. Kept, the same version is not downloaded twice. Pick another version for the same release and that one goes up instead; the earlier folder stays until you delete it.
- A download you cancel picks up where it stopped when you start the same version again.
- SteamCMD prints nothing while it downloads. The Upload tab shows how much is on disk so far.
- The download is as large as the depot (the list shows the size), and needs that much free space.
- A macOS or Linux depot downloaded on Windows loses its executable permission, like a build uploaded from Windows does. Download and upload those depots on a Mac or Linux machine, or check the build on a beta branch first.
- Nothing is changed on Steam until you press **Upload**.

## Steam build history and the Web API key

Without any key, **Get it from Steam…** lists the build each branch holds now. SteamCMD reads that with your saved login. This covers the usual case: keep what is live.

For an older build, either paste the depot's manifest ID from the Steamworks Builds page, or save a **Steamworks Web API key** under **Settings > Steam build history**: the list then also holds the app's last 10 builds.

- The key is Valve's and free. A Steamworks admin makes it under **Users & Permissions > Manage Groups > (your group) > Create WebAPI Key**. Using it means accepting Valve's terms: your Steamworks agreement and the [Steam Web API Terms of Use](https://steamcommunity.com/dev/apiterms).
- **Where it is kept:** only on your computer, in the operating system's own store for secrets: Windows Credential Manager, or the macOS Keychain. On a build machine it can come from the `STEAMWORKS_WEB_API_KEY` environment variable instead. It is never written to the project, the config asset, `UserSettings`, EditorPrefs, a log or a build, so it cannot end up in version control or in your game.
- **Where it is sent:** only to Valve's `partner.steam-api.com`, over HTTPS, in a request header, to read the build list (`ISteamApps/GetAppBuilds`). The tool changes nothing on Steam with it.
- Only you type it in. `BuildUploader.Api` has no call that takes or returns it, so scripts and AI agents never handle it.
- **Remove the key** deletes it from the store. A publisher key gives access to your app's data, so treat it like a password and give it only the permissions it needs.
- The Web API code is in `Editor/WebApi`. Delete that folder to have none of it in your project; the rest of the tool works the same.

## Build types

The game often needs to know what it is: the release, the demo, a playtest. Each profile has a **build type**. They come from a list on the Settings tab (Release, Demo, Playtest, Dev to begin with) or from an enum the game already has.

- **Make BuildInfo.cs** writes `Assets/BuildUploader Generated/BuildInfo.cs` with `enum BuildType` and `class BuildInfo`. Each build stamps its values into a small data file, so builds of different types need no recompile:

  ```csharp
  if (BuildInfo.BuildType == BuildType.Demo) ShowWishlistButton();
  SteamAPI.RestartAppIfNecessary(new AppId_t(BuildInfo.AppId));
  ```

  `BuildInfo` also has `Version`, `Platform`, `DepotId`, `Profile`, `IsDevelopment`, `BuiltAt` and `IsBuild`. If the game already has a type named `BuildType` or `BuildInfo`, the card says so: give the generated ones a namespace.
- **Play mode acts as** on the Build tab picks what the editor plays as: `BuildInfo` says it, and `steam_appid.txt` in the project root gets that build type's App ID. Restart Unity before testing Steam: it keeps the App ID it started with.
- **Define `BUILD_<TYPE>`** also gives each build a scripting define, such as `BUILD_DEMO`, for code that must not ship in other builds.
- **Your own config**: pick **An enum in my project** to use the game's own enum (such as an `appBuildType` in an `AppConfig` script). Under **Each build also sets**, link a build value (build type, App ID, depot, version, platform, profile name, development) to a field initialiser in a script or a property on an asset. Each build writes it and the batch puts it back. Scripts recompile; assets do not. Build actions get the build type and App ID in their `BuildActionContext` too.

## Profiles

Each profile is one build of a batch:

- **Label** and **Suffix**: the names it is listed under; the suffix goes in the folder name.
- **Build Type**: what the build is; the game reads it from `BuildInfo.BuildType` or your own config.
- **Steam App**: which app it uploads to. The line under it shows the depot its platform goes to.
- **Build Profile** (Unity 6) or **Target** and **Options**: what Unity builds.
- **Source overrides**: rewrite a field's initialiser in a C# script for this build only, such as `IsDemo = true`.
- **Asset overrides**: set a serialized property on an asset for this build only.
- **Before this build / After this build**: actions for this profile only.

Overrides are put back when the batch ends, even if it fails or the editor reloads scripts in between.

Folder names come from a template with tokens: `{product}`, `{version}`, `{label}`, `{suffix}`, `{buildtype}`, `{platform}`, `{app}` (App ID), `{appname}`, `{date}`, `{time}`.

## Build actions

Like a UI Button's On Click list:

1. Press **Add** on the list.
2. Drop a **C# script** to call one of its *public static* methods, or an **asset** (ScriptableObject, prefab, a component on a prefab) to call one of its *public* methods.
3. Pick the method; fill in its parameters.

Parameters can be `string`, `bool`, `int`, `long`, `float`, `double`, enums, `Vector2`, `Vector3`, `Color`, any `UnityEngine.Object`, and `BuildActionContext`, which is filled in for you:

```csharp
using BuildUploader;

public static class MyBuildSteps
{
    // Return false (or throw) to stop the batch.
    public static bool StampBuildInfo(BuildActionContext context, string channel)
    {
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(context.BuildFolder, "channel.txt"),
            $"{channel} {context.Version}");
        return true;
    }
}
```

Order in a batch: Before batch → for each profile: Before each build → the profile's Before → **build** → the profile's After → After each build → After batch.
**Run** next to an action calls it now with sample values, to try it.

## What ships

- Folders whose names contain a *skip marker* (by default `DONT UPLOAD`, `DO NOT SEND`, `DoNotShip`, `DontShipItWithYourGame`, `BackUpThisFolder_ButDontShip`) are not copied and not uploaded. Unity's Burst and IL2CPP debug folders match these.
- *Depot file exclusions* (by default `*.pdb` and `steam_appid.txt`) are left out by Steam.
- Each build gets a `SteamBuildUploader DONT UPLOAD` folder with its manifest and size report. It is never uploaded.

`steam_appid.txt` is written next to the executable so the game starts outside Steam while you test. Leave it out of uploads: shipped, it stops `SteamAPI.RestartAppIfNecessary` from relaunching the game through Steam.

## Skills for AI agents

The `Skills` folder holds a skill per task, as plain text: `steam-setup`, `steam-build`, `steam-upload`, `steam-missing-platform`, `steam-build-reports`, `steam-delete-builds` and `steam-build-types`. A skill tells an AI coding agent when to use the tool and which `BuildUploader.Api` calls to make, in order.

**Settings > Scripts and AI agents > Install Claude Code skills** copies them into `.claude/skills` in your project folder, where Claude Code reads a project's skills. That folder is next to `Assets`, not in it, so Unity does not import the copies and nothing goes into a build. Commit it to share the skills with your team. After updating the tool, the button says **Update the skills**. Scripts: `Api.InstallSkills()`; pass `folder` for an agent that reads skills from somewhere else.

`AGENTS.md` is the full API reference the skills draw on.

## Command line and CI

```csharp
// Called with: Unity -batchmode -projectPath <project> -executeMethod MyCi.Build
public static class MyCi
{
    public static void Build()
    {
        UnityEngine.Debug.Log(BuildUploader.Api.Build("Release"));
        UnityEditor.EditorApplication.update += WaitForBatch;
    }

    private static void WaitForBatch()
    {
        if (BuildUploader.SteamBuildRunner.IsRunning) return;
        UnityEditor.EditorApplication.update -= WaitForBatch;
        bool ok = BuildUploader.SteamBuildRunner.LastResult?.Succeeded == true;
        UnityEditor.EditorApplication.Exit(ok ? 0 : 1);
    }
}
```

Do not pass `-quit`: the batch runs across editor updates.

## Files

| Folder | What is in it |
| --- | --- |
| `Editor/Window` | The window and its tabs |
| `Editor/Build` | The batch runner, overrides, build actions, size reports |
| `Editor/Upload` | SteamCMD install and login, staging, the app and depot scripts, the upload watcher, the depot versions on Steam and their download |
| `Editor/WebApi` | Optional: the app's past builds from the Steamworks Web API, and the key's storage. Can be deleted |
| `Editor/Skills` | Copies the skills into a project |
| `Skills` | The skills for AI agents: a `SKILL.md` per task |
| `Editor/Steamworks` | The checks of the game's Steamworks.NET setup, and their fixes |
| `Editor/Config` | The config asset, per-user settings, build action data |
| `Editor/UI` | The window's style sheet, element builders and icons |
| `Editor/Api.cs` | The API for scripts and agents |
| `Third-Party Notices.txt` | The third-party software the tool works with (none of it is in the package), and its licenses |

Everything is editor-only: nothing is added to your game's builds, unless you turn on **Make BuildInfo.cs**, which puts its script and a small data file in `Assets/BuildUploader Generated`.

## Trademarks

Build Uploader for Steam is an independent tool. It is not made, endorsed or sponsored by Valve Corporation, nor affiliated with it. Steam, Steamworks and SteamCMD are trademarks and/or registered trademarks of Valve Corporation in the U.S. and/or other countries.

The tool uses no Valve logos. It runs Valve's SteamCMD, which it downloads from Valve when you ask, and works with the Steamworks.NET library, which is not made by Valve.
