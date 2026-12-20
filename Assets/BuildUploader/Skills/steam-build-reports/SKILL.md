---
name: steam-build-reports
description: Read and compare Unity build size reports with Build Uploader for Steam. Shows what a build uploads, its biggest files and assets, and what grew or shrank between two builds. Use when the person asks how big a build is, why a build got bigger, what changed between two builds, or what takes the most space.
---

# Build size reports

## How to call the tool

Every call is a static method on `BuildUploader.Api` in the Unity editor. It returns JSON, opens no dialog and returns at once.

- Unity MCP: its "run C#" tool, with `return BuildUploader.Api.Status();`
- Unity CLI: put the statement in a `.cs` file, then `unity command script eval --project-path <project> --file <file.cs>`

`BuildUploader.Api.Help()` returns the whole reference. Config arguments can be left out: the project's config is used.

## One build

`Api.BuildReport("latest", top: 10)` returns the build's upload size, its files by group (game content, code, engine, plugins), its source assets by type (textures, models, audio) when the batch saved them, and its largest files and assets. `top` is how many of the largest to list.

## Two builds

`Api.CompareBuilds("latest", compareWith: "")` returns what changed: upload size, file counts, sizes by group and asset type, and the files, player data and source assets that grew, shrank, came or went, biggest first.

- `compareWith` empty compares with the build before it (same app and profile).
- Otherwise it is a folder name, a profile label or a path. A kept report is named by its folder name.
- `top` is the number of changes per list. 0 lists all.
- A plus means the first build is bigger.

## Know

- `Api.ListBuilds()` lists the builds, newest first, and `keptReports`: deleted builds whose report was kept. Kept reports can be compared with, not uploaded.
- A build is `"latest"`, a profile label (its newest build), a folder name or a path.
- Sizes in GiB and MiB count in 1024s. Steam's builds page shows GB and MB in 1000s.
- Lead with the answer the person asked for: the total, or the three biggest changes. Do not paste the whole report.
