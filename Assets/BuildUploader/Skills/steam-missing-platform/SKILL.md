---
name: steam-missing-platform
description: Upload one platform's build to Steam without losing the other platforms, by downloading the missing depot's version from Steam and sending it again in the same Steam build. Use when Api.PreviewUpload lists missing depots, when only a Mac or only a Windows build was made on this computer, or when the person asks to upload one platform and keep the others as they are on Steam.
---

# Upload one platform and keep the others

A Steam build holds one version of every depot. When only the macOS build is uploaded, the Steam build has no Windows depot, and Windows players on that branch get no files. The fix: download the Windows depot's version that Steam already has, and send it again, unchanged, with the macOS build. Steam already has those files, so sending them again adds next to nothing to the upload.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Steps

1. Run `Api.PreviewUpload("latest")`. `missing` lists each depot with no build: `depotId`, `platform`, `warning`. Empty means nothing to do: upload normally.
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
- Nothing here changes anything on Steam. Only the upload does.
