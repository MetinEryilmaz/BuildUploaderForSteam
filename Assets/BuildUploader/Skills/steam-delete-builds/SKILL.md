---
name: steam-delete-builds
description: Delete old Unity build folders made by Build Uploader for Steam, keeping or dropping their size reports. Use when the person asks to delete builds, clean up the builds folder, or free disk space taken by old builds.
---

# Delete builds

Deleting cannot be undone. Ask the person first, every time, and name the exact folders.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Steps

1. Run `Api.ListBuilds()`. `builds` is newest first: `folder`, `version`, `buildType`, `platform`, `builtAt`. `fromSteam` true marks a depot version downloaded from Steam.
2. Show the person the folders you would delete and ask. Keep the newest build of each profile unless they say otherwise.
3. For each one they approved: `Api.DeleteBuild("<folder name>", keepReport: true)`.
4. Report what was deleted and what was kept.

## Know

- `keepReport: true` deletes the build but keeps its size report (well under 1 MB in most projects). It is then listed under `keptReports` and can still be compared with.
- `keepReport: false` deletes the whole folder.
- A kept report is deleted the same way, by its folder name.
- `"latest"` is refused: pass a folder name or a path.
- Never delete a folder by hand or with shell commands. `Api.DeleteBuild` checks that the folder is one of the tool's builds.
- A build that is being uploaded or downloaded must not be deleted: check `Api.UploadStatus()` and `Api.DownloadStatus()` first.
