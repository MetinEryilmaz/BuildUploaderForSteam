---
name: steam-missing-platform
description: Upload one platform's build to Steam without losing the other platforms. Either set the upload live on a beta branch so Steam keeps the other depots that branch has, or download the missing depot's version from Steam and send it again in the same Steam build. Use when Api.PreviewUpload lists missing depots, when only a Mac or only a Windows build was made on this computer, or when the person asks to upload one platform and keep the others as they are on Steam.
---

# Upload one platform and keep the others

A Steam build holds one version of every depot. When only the macOS build is uploaded, that Steam build has no Windows depot. There are two ways to keep Windows:

- **Way 1, the easy one: let Steam merge.** When a build is set live on a branch, Steam makes a second, merged build: the new build, plus the depots the branch's build had that the new build lacks. The merged build goes live, and Windows players on that branch keep their files. Nothing is downloaded. It happens when the upload sets a beta branch live, and when a person sets the build live on the Steamworks Builds page, on any branch including the default one (the Build Change Preview page there says it will merge). This is what Steam has been seen to do; Valve's documentation does not describe it.
- **Way 2: send the Windows depot again.** Download the Windows depot's version that Steam already has, and send it, unchanged, with the macOS build. Steam already has those files, so sending them again adds next to nothing to the upload. Use it when the branch does not have the depot, when the tool cannot tell, or when the person wants one Steam build that holds every platform by itself.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Way 1: let Steam keep the depot

1. Ask Steam what each branch has: `Api.ListSteamBuilds(refresh: true)`, then poll `Api.ListSteamBuilds()` every 5 seconds until `state` is `Ready` or `Failed`.
2. Run `Api.PreviewUpload("latest", branch: "beta")` with the branch the person wants. `branch` is for this upload only: the config is not changed. Leave it out to use the app's own "Set live branch".
3. Read `outcome` of each entry in `missing`:
   - `Kept`: the branch's build holds the depot, so Steam keeps it. Nothing else to do.
   - `Lost`: the branch's build has no such depot either. Use way 2, or build that platform.
   - `Unknown`: the tool cannot see what the branch holds. A password-protected branch is not in Steam's answer, and neither is anything before Steam was asked. Do not guess. Ask the person to look at the branch's build on the Steamworks Builds page, or use way 2.
   - `NoBranch`: the upload sets nothing live. It is fine to upload: Steam merges it when a person sets it live on the Steamworks Builds page, and keeps the depot if that branch's build holds it. Tell the person which platform the upload lacks.
4. Upload with the `steam-upload` skill: `Api.Upload("latest", description: "...", branch: "beta", requireAllDepots: true)`.
   `requireAllDepots: true` uploads when every missing depot is `Kept` and refuses for `Lost`, `Unknown` and `NoBranch`. When the person has checked the branch on Steamworks themselves, upload without it.
5. After the upload, `Api.UploadStatus()` has `last.mayBeMerged` true: `last.buildId` is then the merged build, and the upload itself is listed just under it on the Builds page.

The default branch cannot be named: Steam only lets it be set live on the Steamworks site, and `branch: "default"` or `"public"` is refused. For the default branch, upload with no branch. The person sets the build live on the site, and Steam merges there.

## Way 2: send the depot again

1. Run `Api.PreviewUpload("latest")`. `missing` lists each depot with no build: `depotId`, `platform`, `outcome`, `warning`. Empty means nothing to do: upload normally.
2. Ask Steam which versions of the depot it holds: `Api.ListSteamBuilds(depotId: 481, refresh: true)`.
   Poll `Api.ListSteamBuilds(depotId: 481)` every 5 seconds until `state` is `Ready` or `Failed`. It takes 10 to 60 seconds.
3. Show the person the `versions` (branches, Steam build ID, description, date, size) and ask which one. The usual pick is the one live on the default branch (`branches` contains `public`).
   Also ask: keep the downloaded folder in the builds folder, or delete it after the upload.
4. Download it:
   `Api.DownloadDepot(depotId: 481, manifestId: "<manifest ID>", forBuild: "latest", keep: false)`
   `forBuild` is the build it goes up with. `keep: false` deletes the folder once the upload has gone up.
   Instead of `manifestId`, `buildId: "<Steam build ID>"` or `branch: "public"` picks a version from the list.
5. Poll `Api.DownloadStatus()` every 20 to 60 seconds until `last.state` is not `Downloading`. `last.progress` is SteamCMD's last line and how much is on disk so far.
6. Run `Api.PreviewUpload("latest")` again. `missing` is now empty and `depots` lists both. Then upload with the `steam-upload` skill:
   `Api.Upload("latest", description: "...", requireAllDepots: true)`.

## Know

- The download is real: a depot can be several GB on disk. `versions[].size` says how much. Ask the person before downloading.
- SteamCMD opens in its own window with the saved login. If it asks for a Steam Guard code, a person types it there.
- The list holds the build each branch has now. Older builds are listed only when the person saved a Steamworks Web API key on the Settings tab. Without one, the person can copy a depot's manifest ID from the Steamworks Builds page and you pass it as `manifestId`.
- The Web API key is typed only by the person, on the Settings tab. No call takes it. Never ask for it in chat.
- A macOS or Linux depot downloaded on Windows loses its executable permission, and so does the copy sent again. Do this for macOS and Linux depots on a Mac or Linux machine, or set the build live on a beta branch first and test it.
- A downloaded version pairs only with the release it was fetched for (`forBuild`'s version and build type). For another release, call `Api.DownloadDepot` again: when the folder is already there, nothing is downloaded.
- `Api.CancelDownload()` stops a download. What SteamCMD had fetched stays in its folder, so the same download picks up from there.
- A branch whose build lacks the depot has nothing to merge from. A new branch has no build at all, so the first build set live on it must hold every platform.
- After an upload that was set live on a branch, the tool forgets what Steam said: ask again with `Api.ListSteamBuilds(refresh: true)` before the next preview.
- Nothing here changes anything on Steam. Only the upload does.
