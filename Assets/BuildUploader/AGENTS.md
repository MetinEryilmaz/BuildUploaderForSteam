# Build Uploader for Steam: API for scripts and agents

Namespace BuildUploader, static class Api (editor only). Every call returns JSON, never opens a dialog,
and returns at once. Building, uploading and downloading carry on in the editor: poll Status() / UploadStatus() /
DownloadStatus().
Config arguments take an asset path or name; leave them out to use the project's config.

## Look
- Api.Status()                 config, apps and their depots by platform, build types, profiles (+problems), Steam
                               setup, batch, last upload, nextSteps. Read nextSteps first.
- Api.ListConfigs()            config assets in the project.
- Api.ListBuilds()             finished builds, newest first, and keptReports: deleted builds whose report was kept.
- Api.PreviewUpload("latest")  what an upload would send (depots, notes), what blocks it (canUpload, blocker), and
                               missing: the app's depots that no build goes to, each with an outcome (Kept, Lost,
                               Unknown, NoBranch) and a warning. Read it before every upload.
                               branch: "beta" previews it as set live on that beta branch.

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
    options: previewOnly: true (check without sending), endRunningSteamCmd: true, allowPasswordPrompt: true,
    branch: "beta" (set this upload live on that beta branch, in place of the app's own Set live branch; the config
    is not changed; "" sets nothing live; "default" and "public" are refused),
    requireAllDepots: true (refuse unless every depot of the app is in the upload or is known to be kept by Steam
    from the branch's build).
- An app has a depot per platform. Upload sends the build together with the same app's newest builds of the same
  version and build type for its other depots: one Steam build for Windows, macOS and Linux. together: false sends
  that build alone. A demo or playtest with its own App ID is another app and another upload.
- macOS and Linux builds uploaded from Windows lose their executable permission; Valve advises uploading those
  depots from a Mac or Linux machine. PreviewUpload notes it. Set such a build live on a beta branch first.
- Poll Api.UploadStatus() until last.state is Succeeded, Failed or Unconfirmed (last.buildIds on success, one per app;
  Unconfirmed: SteamCMD ended without an error but named no build, so a person checks the app's Steamworks Builds page).
  last.setLive is the branch each app's build went live on. last.mayBeMerged true: the build ID can be a build Steam
  merged from the upload and the branch's earlier build (see the next section).
  last.neverStarted true, with state Failed: SteamCMD never ran (its window did not open, or its script was gone).
  Nothing was sent to Steam, so call Api.Upload again.
- The upload is staged in a SteamUploaderTemp folder next to the build's folder; it is deleted when SteamCMD is done
  and the SteamPipe logs are kept in the build's "SteamBuildUploader DONT UPLOAD/upload logs" folder.
- An upload is not live until it is set live: on a beta branch by the app's Set live branch or the branch argument,
  or by a person on the Steamworks builds page for the default branch. Steam never lets SteamCMD set the default
  branch live.

## One platform now, the others from Steam
A Steam build holds one version of every depot. Upload only the macOS build and that Steam build has no Windows depot.
PreviewUpload lists such depots under missing. There are two ways to keep the other platform.

Way 1, the easy one: let Steam merge. When a build is set live on a branch, Steam makes a second, merged build: the new
build plus the depots that the branch's build had and the new build lacks. The merged build goes live, so the other
platform's players on that branch keep their files, and nothing is downloaded. This is what Steam has been seen to do;
Valve's documentation does not describe it. It happens when the upload sets a beta branch live (the branch argument, or
the app's Set live branch), and when a person sets the build live on the Steamworks Builds page, on any branch
including the default one: the Build Change Preview page there says that it will merge, before the person confirms.
Nothing can be merged when the branch's build lacks the depot too. A new branch has no build, so nothing to merge from.
- Api.ListSteamBuilds(refresh: true), then poll Api.ListSteamBuilds() until state is Ready: what each branch holds now.
  branches[] names the branches Steam's answer lists. A password-protected branch is not in it.
- Api.PreviewUpload("latest", branch: "beta"): each missing[] entry has outcome
    Kept      the branch's build holds the depot: Steam keeps it. Nothing to do.
    Lost      the branch's build has no such depot either: its players on that branch get no files. Use way 2.
    Unknown   the tool cannot see what the branch holds (Steam not asked yet, or the branch is not in its answer).
              Do not guess: a person looks at the branch's build on the Steamworks Builds page, or use way 2.
    NoBranch  the upload sets nothing live. Steam merges it when a person sets it live on Steamworks: the depot is
              kept if that branch's build holds it. Fine to upload; tell the person which platform it lacks.
- Api.Upload("latest", branch: "beta", requireAllDepots: true) uploads when every missing depot is Kept and refuses
  for Lost, Unknown and NoBranch. Without requireAllDepots it uploads anyway and its answer carries each warning in
  problems. Use that for Unknown only when the person has checked the branch themselves.
- UploadStatus then has last.mayBeMerged true: SteamCMD names the merged build, so last.buildId is that one and the
  upload itself is listed just under it on the Builds page.
- After an upload that was set live on a branch the tool forgets Steam's answer: ask again before the next preview.

Way 2: download the version of the depot that Steam already has and send it again with the build. Use it when no
branch is set live, when the branch lacks the depot, or when the tool cannot tell:
- Api.ListSteamBuilds(depotId: 481)  the versions of the app's depots on Steam: the build each branch holds now
                               (SteamCMD, with the saved login, no window), plus the app's last 10 builds when the person
                               saved a Steamworks Web API key on the Settings tab. Asking takes 10 to 60 seconds: the
                               first call (or refresh: true) starts it and returns state Fetching; call again every
                               5 seconds until state is Ready or Failed. versions[]: depotId, platform, manifestId,
                               buildId, branches ("public" is the default branch), description, at, size.
- Api.DownloadDepot(depotId: 481, manifestId: "<id>", forBuild: "latest", keep: false)
                               downloads that depot version into the builds folder with SteamCMD, in its own window.
                               Instead of manifestId: buildId: "<Steam build>" or branch: "public", from the list.
                               forBuild is the build it goes up with. keep: false deletes the folder once the upload
                               has gone up; true keeps it in the builds folder. ASK THE PERSON FIRST which version, and
                               keep or delete: a depot can be several GB. If that version is in the builds folder
                               already, nothing is downloaded.
- Poll Api.DownloadStatus() until last.state is Succeeded, Failed or Cancelled (last.progress: SteamCMD's last line and how much is on disk so far; SteamCMD prints nothing while it downloads).
  Api.CancelDownload() stops it; the same download later picks up where it stopped.
- Then Api.PreviewUpload("latest"): missing is empty and depots lists both. Api.Upload("latest", requireAllDepots: true).
- The download is listed by ListBuilds with fromSteam: true. It pairs only with the release it was fetched for
  (forBuild's version and build type), goes up as Steam has it (the project's left-out files and skipped folders do not
  apply to it), and Steam stores nothing new for it: identical files get the same manifest ID again.
- Without a Web API key only the builds that are live on a branch are listed. For an older one, the person copies the
  depot's manifest ID from the Steamworks Builds page and you pass it as manifestId.
- The Web API key is optional and typed only by the person, on the Settings tab. It is kept in the system's own store
  for secrets (Windows Credential Manager, macOS Keychain) or read from the STEAMWORKS_WEB_API_KEY environment
  variable, never in the project. No Api call takes it: never ask for it in chat.
- A macOS or Linux depot downloaded on Windows loses its executable permission, and so does the copy sent again. Do
  this for those depots on a Mac or Linux machine, or test the build on a beta branch before it goes to players.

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

## Skills for AI agents
- The package's Skills folder holds a SKILL.md per task: steam-setup, steam-build, steam-upload,
  steam-missing-platform, steam-build-reports, steam-delete-builds, steam-build-types.
- Api.InstallSkills()          copies them into .claude/skills in the project folder, where Claude Code reads a
                               project's skills. folder: another place (under the project folder, or a full path);
                               overwrite: false keeps a skill that is already there. Status().skills lists them.

## Calling it
- Unity MCP "run C#" tools or `unity command script eval`: return Api.Status(); etc.
- Command line: Unity -batchmode -projectPath <p> -executeMethod <your static method that calls Api.Build> (no -quit;
  quit from your method once Status() says the batch ended).

## Rules for agents
- Read nextSteps in Api.Status() before acting.
- Never ask a person for their Steam password, and never type it anywhere. Only SteamCMD's own window gets it.
- An upload goes to Steam for the app's team to see: ask the person before Api.Upload unless they asked for it.
- Read PreviewUpload's missing before every upload. Outcome Kept is fine. NoBranch is fine to upload, as it sets
  nothing live: tell the person which platform the upload lacks. Lost and Unknown need the person's word first: the
  upload itself would set a branch live that lacks that platform, or may lack it.
- Builds take minutes. Poll every 20 to 60 seconds.

Status values: steam.login is Saved, NotSaved or Unknown (on a Mac, opening the Steam app may clear a saved login). Upload last.state is Uploading, Succeeded, Failed or Unconfirmed.
Download last.state is Downloading, Succeeded, Failed or Cancelled. ListSteamBuilds state is None, Fetching, Ready or Failed.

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

## Example: upload the macOS build and keep Windows as it is on Steam

```csharp
// 1. What would go up? "missing" lists the depots with no build (here the Windows depot, 481)
return BuildUploader.Api.PreviewUpload("Release Mac");

// 2. Which versions of that depot does Steam hold? Repeat every 5 seconds until state is Ready
return BuildUploader.Api.ListSteamBuilds(depotId: 481);

// 3. Ask the person which version, and whether to keep the folder. Then download it
return BuildUploader.Api.DownloadDepot(depotId: 481, branch: "public", forBuild: "Release Mac", keep: false);

// 4. Repeat until last.state is Succeeded
return BuildUploader.Api.DownloadStatus();

// 5. Both depots are in the preview now; send them as one Steam build
return BuildUploader.Api.PreviewUpload("Release Mac");
return BuildUploader.Api.Upload("Release Mac", description: "0.4.1: macOS fix", requireAllDepots: true);
```

## Example: upload the macOS build to a beta branch and let Steam keep Windows

```csharp
// 1. Ask Steam what each branch holds. Repeat every 5 seconds until state is Ready
return BuildUploader.Api.ListSteamBuilds(refresh: true);
return BuildUploader.Api.ListSteamBuilds();

// 2. Would the branch keep the Windows depot? missing[0].outcome says Kept, Lost or Unknown
return BuildUploader.Api.PreviewUpload("Release Mac", branch: "beta");

// 3. Kept: upload. Steam merges it with the build "beta" had, and the merged build goes live on "beta"
return BuildUploader.Api.Upload("Release Mac", description: "0.4.1: macOS fix", branch: "beta", requireAllDepots: true);

// 4. Repeat until last.state is Succeeded; last.buildId is the merged build
return BuildUploader.Api.UploadStatus();
```
