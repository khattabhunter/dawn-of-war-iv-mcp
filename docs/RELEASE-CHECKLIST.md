# Release checklist

This document is a maintainer checklist. It is not evidence that the checks have passed.

Current source is the **0.2.0-alpha.1 candidate**. Candidate validation or a local build does not mean this version is publicly released. Keep the existing public 0.1.0 release history distinct from new evidence; use [VALIDATION.md](VALIDATION.md) for the concrete tested scope.

## Build and validation

- [ ] The commit, version, game build, loader version, and protocol version are recorded.
- [ ] Server dependency installation uses the committed lockfile.
- [ ] Server type checking, automated tests, and MCP initialization/tool-call tests pass.
- [ ] Python research tests pass on the supported host platforms, including the real production Node/SDK transport with an isolated fake bridge.
- [ ] Plugin compiles against the intended loader/runtime dependencies.
- [ ] The plugin loads in the actual game, and a real MCP client reaches it.
- [ ] [Live smoke tests](SMOKE-TEST.md) are completed for every capability claimed in the release.
- [ ] Unsupported and untested actions remain explicitly labeled.
- [ ] Native observation bounds, visibility, unavailable fields and provenance are checked; scripted actions revalidate ownership, targeting, generation, pause and single-use handle behavior.
- [ ] A finite live research trajectory is inspected for request/result pairing, native ticks/generations, error handling and private data before any evidence is shared.
- [ ] Reset, deterministic stepping, a complete event stream and autonomous gameplay are not claimed without separate implementation and evidence.
- [ ] A clean install, upgrade, and removal procedure has been exercised.
- [ ] The archive's directory layout matches the installation instructions.
- [ ] SHA-256 checksums are generated for the exact downloadable archives.

## Artifact contents

- [ ] Include original plugin/server code or the corresponding source link, MIT license, and applicable dependency notices.
- [ ] Exclude game DLLs, metadata, generated game interop, saves, screenshots with private data, and the user's Cheat Engine table.
- [ ] Exclude the BepInEx Pack and other authors' Nexus files. List them as requirements instead.
- [ ] Exclude discovery documents, tokens, `.env` files, personal paths, and build-machine logs.
- [ ] Include only the explicit research source/example/README whitelist; exclude test fixtures, Python caches, recorded trajectories and model weights.
- [ ] Inspect the final archive itself, not just the staging directory.
- [ ] Keep release claims consistent across README, changelog, GitHub release, and Nexus description.

## GitHub

- [ ] Confirm the intended owner/repository and public visibility.
- [ ] Push the reviewed source tree and tag the exact tested commit.
- [ ] Add release archives, checksums, and the redacted live-validation results.
- [ ] Enable issue reporting and, if available, private vulnerability reporting.
- [x] Add the verified public Nexus page link to the README.

## Nexus Mods

Published on 3 December 2026: [Dawn of War IV MCP - Offline AI Bridge, mod 29](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/29), version **0.1.0-alpha.1**. File **80** contains the verified GitHub release ZIP, and the overview image was published. A later live check found file 80 **quarantined**; the reason and resolution were not confirmed. Do not label it available, cleared, or a proven false positive without a new site result. The 0.2.0 candidate has not yet been uploaded or published as part of this checklist update.

- [ ] Use the correct [Dawn of War IV game category](https://www.nexusmods.com/games/warhammer40000dawnofwariv).
- [ ] Add the [BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) as a requirement.
- [ ] Use an accurate category such as Utilities/Miscellaneous as available in the form.
- [ ] Apply **AI-Generated Content** for the AI-generated code. Apply **AI Media** if using this AI-written page description or AI-produced promotional content.
- [ ] State how AI was used and keep that disclosure accurate when updating.
- [ ] Complete the current reuse, fork, and AI-use fields consistently with the project's MIT license and separately licensed dependencies.
- [ ] Add the verified source-repository URL and release version.
- [ ] Upload a functioning release archive, relevant original media, and concise compatibility information.
- [ ] Remove every draft marker and unresolved publication placeholder from the pasted description.
- [ ] Keep an unfinished page unpublished/hidden. Publish only when a functioning scope and evidence exist.
- [ ] Verify the exact new archive hash, site scan/download state and public file version after upload; do not bypass a quarantine or treat upload completion as download availability.

Nexus requires truthful feature descriptions and does not permit public pages that only promise future functioning files. Its current AI classifications distinguish mostly AI-produced code from limited AI assistance. These points are based on the site's [File Submission Guidelines](https://help.nexusmods.com/article/28-file-) and [AI policy](https://help.nexusmods.com/article/180-ai-policy-changes-2026), checked on 4 December 2026. Recheck the upload form and policy before publishing a later update.

## Publication prerequisites

Publication needs an authenticated GitHub account with permission to create/write the chosen repository, an authenticated Nexus account able to upload a mod, a tested archive, and a truthful thumbnail or screenshot. Account sign-in, any platform challenge, and unresolved required form fields must be completed before final publication. Do not invent a successful upload or a public URL.
