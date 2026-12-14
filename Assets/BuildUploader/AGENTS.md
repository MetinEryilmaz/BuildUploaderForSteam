# Build Uploader for Steam: API for scripts and agents

Namespace BuildUploader, static class Api (editor only). Every call returns JSON, never opens a dialog,
and returns at once. Building and uploading carry on in the editor: poll Status() / UploadStatus().
Config arguments take an asset path or name; leave them out to use the project's config.

## Look
- Api.Status()                 config, apps and their depots by platform, build types, profiles (+problems), Steam
                               setup, batch, last upload, nextSteps. Read nextSteps first.
- Api.ListConfigs()            config assets in the project.
- Api.ListBuilds()             finished builds, newest first, and keptReports: deleted builds whose report was kept.
- Api.PreviewUpload("latest")  what an upload would send (depots, missingDepots, notes), and what blocks it
                               (canUpload, blocker).

## Build
- Api.Build()                  builds the profiles that are on. A profile's warnings (Status().profiles[].warnings)
                               do not stop it: a macOS build made off a Mac will most likely not start on a Mac.
                               Tell the person before building one there.
- Api.Build("Release,Demo")    builds those profiles (labels, comma-separated), on or not.
    options: force: true (build despite problems), saveOpenScenes: false (refuse if scenes are modified).
- Poll Api.Status() until batch.running is false; batch.last.succeeded, batch.last.message, batch.last.builds.
    Scripts may reload during a batch (a profile can override source code): keep polling, it carries on.
- Api.Cancel()                 stops the batch and puts the project back.
- Api.SetVersion("1.2.0"), Api.SetProfileEnabled("Demo", false).

## Upload (Windows or macOS editor)
- Api.Upload("latest", description: "what changed")  a build: "latest", a profile label, a folder name or a path.
    options: previewOnly: true (check without sending), endRunningSteamCmd: true, allowPasswordPrompt: true.
- An app has a depot per platform. Upload sends the build together with the same app's newest builds of the same
  version and build type for its other depots: one Steam build for Windows, macOS and Linux. together: false sends
  that build alone. A demo or playtest with its own App ID is another app and another upload.
- macOS and Linux builds uploaded from Windows lose their executable permission; Valve advises uploading those
  depots from a Mac or Linux machine. PreviewUpload notes it. Set such a build live on a beta branch first.
- Poll Api.UploadStatus() until last.state is Succeeded, Failed or Unconfirmed (last.buildIds on success, one per app;
  Unconfirmed: SteamCMD ended without an error but named no build, so a person checks the app's Steamworks Builds page).
- The upload is staged in a SteamUploaderTemp folder next to the build's folder; it is deleted when SteamCMD is done
  and the SteamPipe logs are kept in the build's "SteamBuildUploader DONT UPLOAD/upload logs" folder.
- An upload is not live until it is set live: on a beta branch by the app's Set live branch, or by a person on the
  Steamworks builds page for the default branch.

## Reports
- Api.BuildReport("latest")    one build's size: upload, files by group (game content, code, engine, plugins…),
                               source assets by type (textures, models, audio…), largest files and assets.
- Api.CompareBuilds("latest", compareWith: "")  what changed between two builds: upload size, file counts, sizes by
                               group and asset type, and the
                               build files, player data and source assets that grew, shrank, came or went, biggest
                               first. compareWith empty = the build before it (same app and profile); otherwise a
                               folder name, profile label or path; kept reports by folder name. top: changes
                               listed per list (0 = all). A plus means the first build is bigger.
- Api.DeleteBuild("<folder name>", keepReport: true)  deletes a build for good. keepReport keeps only its size
                               report (well under 1 MB in most projects), listed under keptReports by ListBuilds and
                               still comparable; false deletes the whole folder. A kept report is deleted the same way.
                               ASK THE PERSON FIRST: it cannot be undone. Needs the folder name or path, not "latest".

## One-time setup (Status().steam says what is missing)
- Api.CreateConfig(appName: "Space Shooter", appId: 480, depotId: 0, outputFolder: "Builds", steamAccount: "name")
                               makes the project's config from the setup's answers (depotId 0 = App ID + 1).
                               More depots and apps (a demo) are added in the window or the setup.
                               Ask the person for these; Api.OpenSetup() lets them answer in the setup window.
- Api.InstallSteamCmd()        downloads SteamCMD from Valve into the tool's own SteamCMD~ folder (no SDK needed).
                               Ask the person first: it downloads files. SteamCMD updates itself every time it runs.
- Api.SetSteamCmdFolder("<folder with steamcmd.exe, or steamcmd.sh on macOS>") uses your own SteamCMD instead; empty goes back to the tool's.
- Api.SetSteamAccount("builder_account").  Also remembered for the person's other projects on this machine.
- Api.ShareSteamCmd(true)      one SteamCMD, and one login, for every Unity project on this machine; moves this
                               project's SteamCMD there if none is shared yet. false gives each project its own again.
                               Off unless turned on. Ask the person first: it affects their other projects.
- Api.OpenLogin()              opens SteamCMD to log in. A PERSON must type the password and Steam Guard code;
                               after that SteamCMD keeps the login and uploads need nobody. Never ask for or
                               handle the password yourself.
- Apps and their depots, build types, profiles and build actions are edited in the window: Api.OpenWindow().

## Build types (Release, Demo, Playtest… the game tells them apart)
- Each profile has a build type. They are the config's list, or the values of an enum the game already has.
- Api.BuildTypes()             where they come from, the names, whether BuildInfo.cs is made and up to date, what
                               play mode acts as, the values each build writes into the game's own config, problems.
- Api.SetPlayMode("Demo")      play mode acts as that build type: BuildInfo says it in the editor, and steam_appid.txt
                               in the project root gets its app's ID. Steam keeps the App ID it started with until
                               Unity restarts.
- Api.GenerateBuildInfo()      turns on and writes Assets/BuildUploader Generated/BuildInfo.cs (enum BuildType,
                               class BuildInfo) and its data file. ASK THE PERSON FIRST: it writes code into the
                               project, and the editor compiles. Each build stamps its own values, so builds of
                               different types need no recompile.
- Game code: BuildInfo.BuildType, BuildTypeName, AppId, DepotId, Version, Platform, Profile, IsDevelopment, IsBuild.
- A game with its own config script or asset links build values to its fields in the window (Settings, Build types,
  Each build also sets); each build writes them and the batch puts them back.

## Steamworks in the game (optional: building and uploading work without it)
- Api.SteamworksStatus()       whether the game can use Steam through Steamworks.NET: the SDK, steam_appid.txt in the
                               project root, what starts Steam (SteamManager or the game's own SteamAPI.Init), and the
                               App ID passed to SteamAPI.RestartAppIfNecessary. Each check that needs work names its fix.
- Api.FixSteamworks("appid-file")      writes the config's App ID into steam_appid.txt in the project root.
- Api.FixSteamworks("restart-appid")   puts the App ID into RestartAppIfNecessary calls that pass AppId_t.Invalid or
                                       another number; calls that pass a variable are left alone.
- Api.FixSteamworks("add-to-scene")    adds SteamManager to the build's first scene and saves the scene.
- Api.FixSteamworks("install")     opens Steamworks.NET's install guide in the browser and copies its Package Manager
                               git URL; a person adds the package (Asset Store tools may not add packages themselves).
- Api.FixSteamworks("get-steammanager") downloads SteamManager.cs from GitHub: ask the person first. Poll
                               SteamworksStatus() until busy is false.

## Calling it
- Unity MCP "run C#" tools or `unity command script eval`: return Api.Status(); etc.
- Command line: Unity -batchmode -projectPath <p> -executeMethod <your static method that calls Api.Build> (no -quit;
  quit from your method once Status() says the batch ended).

## Rules for agents
- Read nextSteps in Api.Status() before acting.
- Never ask a person for their Steam password, and never type it anywhere. Only SteamCMD's own window gets it.
- An upload goes to Steam for the app's team to see: ask the person before Api.Upload unless they asked for it.
- Builds take minutes. Poll every 20 to 60 seconds.

Status values: steam.login is Saved, NotSaved or Unknown. Upload last.state is Uploading, Succeeded, Failed or Unconfirmed.

## Example: build the release and upload it

```csharp
// 1. Where things stand, and what to do next
return BuildUploader.Api.Status();

// 2. Build one profile
return BuildUploader.Api.Build("Release");

// 3. Repeat until batch.running is false; batch.last.succeeded says how it went
return BuildUploader.Api.Status();

// 4. Check the upload, then send it
return BuildUploader.Api.PreviewUpload("Release");
return BuildUploader.Api.Upload("Release", description: "0.4.0: new level");

// 5. Repeat until upload.last.state is Succeeded, Failed or Unconfirmed
return BuildUploader.Api.UploadStatus();
```
