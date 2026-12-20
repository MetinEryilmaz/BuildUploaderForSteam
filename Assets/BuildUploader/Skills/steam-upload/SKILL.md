---
name: steam-upload
description: Upload a finished Unity build to Steam with Build Uploader for Steam. Checks what would go up, sends it through SteamCMD and confirms the Steam build ID. Use when the person asks to upload, push or ship a build to Steam or to a beta branch, or to check what an upload would send.
---

# Upload a build to Steam

Uploading needs the Windows or macOS editor. An upload is visible to the app's team on Steamworks: ask the person before uploading unless they asked for it.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Steps

1. Run `Api.PreviewUpload("latest")`. A build is `"latest"`, a profile label, a folder name or a path.
2. Read the answer:
   - `canUpload` false: report `blocker` and stop.
   - `missing` not empty: the Steam build would lack a platform. Read each `warning` to the person. Do not upload until they decide: build that platform, use the `steam-missing-platform` skill, or upload anyway.
   - `notes` and `warnings`: tell the person anything that changes what players get.
3. Upload: `Api.Upload("latest", description: "0.4.0: new level")`.
4. Poll `Api.UploadStatus()` every 20 to 60 seconds until `last.state` is not `Uploading`.
5. Report the result:
   - `Succeeded`: give `last.buildIds` (one per app).
   - `Failed`: give `last.message`.
   - `Unconfirmed`: SteamCMD ended without an error but named no build. Ask the person to check the app's Steamworks Builds page.

## Options

- `previewOnly: true` runs SteamCMD's own check without sending anything.
- `requireAllDepots: true` refuses the upload when a depot of the app has no build in it. Use it whenever the person has not agreed to a build that lacks a platform.
- `together: false` sends only that build. By default the same app's builds of the same version and build type for its other depots go up with it, as one Steam build.
- `endRunningSteamCmd: true` ends a SteamCMD that is still running from an earlier login or upload.
- `allowPasswordPrompt: true` uploads even with no saved login. SteamCMD's window then waits for a person to type the password.

## Know

- One Steam build holds one version of every depot. A Steam build that lacks a depot gives that platform's players no files once it is live.
- macOS and Linux builds uploaded from Windows lose their executable permission. Valve advises uploading those from a Mac or Linux machine. Set such a build live on a beta branch first.
- An upload is not live until it is set live: on a beta branch by the app's "Set live branch" setting, or by a person on the Steamworks Builds page for the default branch.
- `steam.login` is `NotSaved`: a person logs in once with `Api.OpenLogin()`. Never ask for the password.
