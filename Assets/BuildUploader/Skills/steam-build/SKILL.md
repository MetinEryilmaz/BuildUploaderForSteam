---
name: steam-build
description: Build a Unity game for Steam with Build Uploader for Steam. Runs the build profiles (Release, Demo, Playtest, per platform), sets the version and waits for the batch. Use when the person asks to build the game, make a Steam build, build a profile, or bump the version before building.
---

# Build for Steam

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Steps

1. Run `Api.Status()`. Read `nextSteps`, then `profiles`: each has `label`, `enabled`, `platform`, `problems` and `warnings`.
2. Set the version when the person gave one: `Api.SetVersion("1.2.0")`.
3. Start the batch:
   - `Api.Build()` builds every profile that is on.
   - `Api.Build("Release,Demo")` builds those profiles by label, on or not.
4. Poll `Api.Status()` every 20 to 60 seconds until `batch.running` is false. Scripts may reload during a batch: keep polling, it carries on.
5. Read `batch.last.succeeded`, `batch.last.message` and `batch.last.builds` (the build folders). Tell the person the result.

## Know before building

- A profile with `problems` is not built unless `force: true` is passed. Report the problems instead of forcing, unless the person says to force.
- `warnings` do not stop a build. Tell the person first when one says a macOS build is being made off a Mac: it will most likely not start on a Mac.
- Open scenes with unsaved changes are saved first. Pass `saveOpenScenes: false` to refuse instead.
- `Api.Cancel()` stops the batch and puts the project back.
- `Api.SetProfileEnabled("Demo", false)` turns a profile off for `Api.Build()`.
- Builds take minutes. Do not start a second batch while `batch.running` is true.

## After the build

Upload it with the `steam-upload` skill: `Api.PreviewUpload("latest")`, then `Api.Upload("latest", description: "...")`.
