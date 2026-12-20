---
name: steam-setup
description: Set up Build Uploader for Steam in a Unity project. Covers the config (App ID, depots, output folder), SteamCMD, the Steam account, the one-time login and the optional Steamworks checks. Use when Api.Status() reports missing setup, when a teammate joins a project that is already set up, or when the person asks to connect the project to Steam.
---

# Set up Build Uploader for Steam

Do this once per project, and once per computer for SteamCMD and the login.

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## Steps

1. Run `Api.Status()` and read `nextSteps` and `steam`. Do only what they name.
2. No config yet: ask the person for the app name, the Steam App ID, the depot ID (0 means App ID + 1), the output folder and their Steam account name. Then run
   `Api.CreateConfig(appName: "My Game", appId: 480, depotId: 0, outputFolder: "Builds", steamAccount: "builder_account")`.
   `Api.OpenSetup()` opens the setup window instead, for the person to answer there.
3. `steam.steamCmdReady` is false: ask the person first, because it downloads files from Valve. Then `Api.InstallSteamCmd()` and poll `Api.Status()` until `steam.busy` is false.
   They already have SteamCMD (the Steamworks SDK's `tools/ContentBuilder/builder`): `Api.SetSteamCmdFolder("<folder>")`.
4. No account set: `Api.SetSteamAccount("builder_account")`.
5. `steam.login` is `NotSaved`: run `Api.OpenLogin()`. It opens SteamCMD in its own window. The person types the password and the Steam Guard code there. Poll `Api.Status()` until `steam.login` is `Saved`.

## More

- More apps (a demo, a playtest) and more depots (macOS, Linux) are added in the window: `Api.OpenWindow()`, Settings tab.
- `Api.ShareSteamCmd(true)` uses one SteamCMD and one login for every Unity project on this computer. Ask first: it affects the person's other projects.
- `Api.SteamworksStatus()` checks the game's own Steam code (Steamworks.NET, `steam_appid.txt`, SteamManager). It is optional: building and uploading work without it. Each problem names its fix, `Api.FixSteamworks("<fix>")`. Ask first for `get-steammanager`: it downloads a file.

## Rules

- Never ask for the Steam password or a Steam Guard code, and never type them. Only SteamCMD's own window gets them.
- Never read or print SteamCMD's `config` folder: it holds the saved login.
- Ask before anything that downloads files.
