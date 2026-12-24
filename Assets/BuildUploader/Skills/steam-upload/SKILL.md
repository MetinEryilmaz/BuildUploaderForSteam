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
   - `missing` not empty: no build goes to those depots. Look at each `outcome`.
     - `Kept`: Steam keeps that depot from the branch the upload is set live on. Nothing to do.
     - `NoBranch`: the upload sets nothing live. Tell the person which platform it lacks, then upload. Steam merges it when they set it live on Steamworks.
     - `Lost` or `Unknown`: read the `warning` to the person and do not upload until they decide: build that platform, use the `steam-missing-platform` skill, or upload anyway.
   - `notes` and `warnings`: tell the person anything that changes what players get.
3. Upload: `Api.Upload("latest", description: "0.4.0: new level")`.
4. Poll `Api.UploadStatus()` every 20 to 60 seconds until `last.state` is not `Uploading`.
5. Report the result:
   - `Succeeded`: give `last.buildIds` (one per app). When `last.mayBeMerged` is true, say that this can be the build Steam merged from the upload and the branch's earlier build.
   - `Failed`: give `last.message`.
   - `Unconfirmed`: SteamCMD ended without an error but named no build. Ask the person to check the app's Steamworks Builds page.

## Options

- `previewOnly: true` runs SteamCMD's own check without sending anything.
- `branch: "beta"` sets this upload live on that beta branch, in place of the app's own "Set live branch". The config is not changed. `branch: ""` sets nothing live. `"default"` and `"public"` are refused.
- `requireAllDepots: true` refuses the upload unless every depot of the app is in it or is known to be kept by Steam from the branch's build. Use it whenever the person has not agreed to a build that lacks a platform.
- `together: false` sends only that build. By default the same app's builds of the same version and build type for its other depots go up with it, as one Steam build.
- `endRunningSteamCmd: true` ends a SteamCMD that is still running from an earlier login or upload.
- `allowPasswordPrompt: true` uploads even with no saved login. SteamCMD's window then waits for a person to type the password.

## Know

- One Steam build holds one version of every depot. A build that is set live on a branch is merged by Steam with the build that branch had: depots the new build lacks are kept from it. This holds when the upload sets the branch live and when a person does it on the Steamworks Builds page. That platform's players get no files only when the branch's build lacks the depot too.
- macOS and Linux builds uploaded from Windows lose their executable permission. Valve advises uploading those from a Mac or Linux machine. Set such a build live on a beta branch first.
- An upload is not live until it is set live: on a beta branch by the app's "Set live branch" setting or the `branch` argument, or by a person on the Steamworks Builds page for the default branch.
- `steam.login` is `NotSaved`: a person logs in once with `Api.OpenLogin()`. Never ask for the password.
