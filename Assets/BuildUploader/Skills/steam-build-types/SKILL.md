---
name: steam-build-types
description: Work with build types in Build Uploader for Steam, such as Release, Demo and Playtest, which the game tells apart at run time. Covers the generated BuildInfo class and which build type play mode acts as. Use when the person asks to test the demo in the editor, switch play mode to another app, read the build type or App ID from game code, or add a build type.
---

# Build types and play mode

Each build profile has a build type. The game reads it at run time to tell a demo from the full game.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Look

`Api.BuildTypes()` returns where the build types come from (the config's list, or an enum the game already has), their names, whether `BuildInfo.cs` is made and up to date, what play mode acts as, the values each build writes into the game's own config, and problems.

## Play mode as another build type

`Api.SetPlayMode("Demo")` makes play mode act as that build type: `BuildInfo` says so in the editor, and `steam_appid.txt` in the project root gets that app's ID.

Steam keeps the App ID it started with until Unity restarts. Tell the person to restart Unity when the App ID changed and they test Steam features.

## BuildInfo in game code

`Api.GenerateBuildInfo()` turns on and writes `Assets/BuildUploader Generated/BuildInfo.cs` (enum `BuildType`, class `BuildInfo`) and its data file. Ask the person first: it writes code into the project and the editor compiles.

Game code then reads `BuildInfo.BuildType`, `BuildTypeName`, `AppId`, `DepotId`, `Version`, `Platform`, `Profile`, `IsDevelopment` and `IsBuild`. Each build stamps its own values, so builds of different types need no recompile.

## Know

- Adding or renaming a build type, and linking build values to fields of the game's own config asset, is done in the window: `Api.OpenWindow()`, Settings tab, Build types.
- A demo or playtest with its own App ID is another Steam app: it has its own depots and its own upload.
- `Api.Status().profiles[].buildType` says which type each profile builds.
