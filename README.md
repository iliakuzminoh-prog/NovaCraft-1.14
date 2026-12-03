# NovaCraft 1.14

Windows launcher for Minecraft Java Edition. The current implementation is a C# WinForms application targeting .NET 8 (Windows x64).

## Implemented

### Reliability baseline — Stage A (2026-11-19)

- Canonical Minecraft offline UUID calculation matches Java UUID.nameUUIDFromBytes: MD5 with version 3 and RFC 4122 variant bits, without Guid byte-order conversion.
- One nickname validator enforces 3–16 ASCII characters from A–Z, a–z, 0–9 and underscore for profile creation, renaming and launch validation.
- Nicknames are no longer silently copied from the home field into the active profile; renaming is an explicit profile action.
- Local skin source files are keyed by profile ID under %LOCALAPPDATA%\\NovaCraft\\skins\\<profileId>.png and synchronized into the game directory before launch.
- Modrinth JAR/ZIP downloads and Skin Bridge downloads use a centralized verified download service with HTTPS/CDN host validation, filename/path checks, streaming SHA-512 verification, archive signatures, size limits, cancellation and atomic finalization.
- settings.json carries SchemaVersion; legacy skin paths are migrated to the profile-ID skin location when possible.
- Stage A xUnit tests cover the UUID control value, UUID version/variant bits, determinism and nickname validation.
- On first load, old `new Guid(MD5 bytes)` UUIDs are detected. The user can keep the previous UUID or switch to the canonical Minecraft UUID; the old value is retained in `LegacyUuid`, and the decision is saved to prevent repeated prompts.
- Launch sessions use the selected profile's stored username and UUID directly; the read-only home nickname field is not used to rewrite profile identity.
- Offline profile models, settings persistence, and UUID migration are kept in dedicated files under `Models/` and `Services/`; `Program.cs` no longer contains those declarations or migration logic.

### Interface and version catalog — first Stage C pass (2026-11-28)

- Replaced the old top-level navigation with six primary areas: Home, Builds, Catalog, Profiles & skins, Tools and Settings. Builds are a first-level area rather than a nested catalog tab.
- Secondary routes group Minecraft versions, saved build presets, mods, resource packs, shaders, datapacks, modpacks, Java, diagnostics, performance, servers, music, news and logs. Pages are created lazily where supported.
- Sub-pages are created when their tab is first opened rather than all being initialized at application startup.
- Added a client for Mojang's official version_manifest_v2.json. It retains every valid manifest entry, including releases, snapshots, old beta and old alpha versions; duplicate IDs are collapsed and entries are sorted by release time.
- The version page provides search by version ID and filtering by version type. The previous fixed 100-entry cutoff was removed.
- The version list uses WinForms virtual mode: the full manifest remains available for filtering, while list rows are created on demand for the visible area.
- The selected version is synchronized with the home quick-launch selector.
- The full official version catalog is cached atomically under `%LOCALAPPDATA%\\NovaCraft\\cache`; if Mojang's manifest endpoint is unreachable, the launcher loads the last valid cached catalog instead of losing the version list. Manifest requests have an 18-second timeout so a blocked endpoint does not stall startup for minutes.
- Selecting an old Alpha/Beta entry while a modern mod loader is active prompts the user to switch to Vanilla; presence in the official manifest is not treated as a guarantee of loader compatibility.
- The home page now uses a layout-based dashboard with a block-world illustration, quick version/loader selection, and navigation cards for profiles, the catalog and diagnostics. The header has persistent Play and profile-navigation actions.
- The embedded WebP hero banner is decoded by the MIT-licensed Imazen.WebP library with its Windows x64 runtime; a regression test decodes the actual embedded resource, so the home page does not depend on a Windows-installed image codec.
- Game directory, RAM and loader controls are initialized before lazy-loaded pages are opened, so the first launch does not depend on visiting Settings first.
- Added parser tests for historical version types, duplicate IDs, sorting and invalid manifest data.
- GitHub Actions now runs for feature/** branches as well as main, allowing feature work to be built before merging.

### Other existing functionality

- Self-contained Windows x64 executable. The installer allows choosing the installation folder, creates a Start Menu shortcut, optionally creates a desktop shortcut and supports uninstall.
- Minecraft game directory can be selected on any drive.
- Offline nickname session. Microsoft/Mojang account sign-in is intentionally not implemented.
- An unauthenticated local launch path is not provided. This project does not implement Microsoft account sign-in, and an offline nickname is not a substitute for an authorized Minecraft session; networked multiplayer and Realms are not supported.
- Loader installation code paths for Vanilla, Fabric, Forge and Quilt. Successful compilation does not prove runtime compatibility for every Minecraft version/loader combination; these combinations still require testing.
- Modrinth and CurseForge have separate source selectors in the Mods and Modpacks catalog pages. Results, project IDs, artwork and download metadata stay provider-specific.
- Modrinth mod downloads are restricted to the official HTTPS CDN and are checked against SHA-512 metadata. CurseForge mod downloads use the official API, the user's own API key, HTTPS CDN validation and the API-provided SHA-1. Hash verification confirms file integrity against provider metadata; it is not a malware scan and does not prove a mod is safe.
- Resource-pack and shader cards support ZIP installation into the active build. Their installed-content manager lists ZIPs and pack folders, reports approximate size and structure validation, and supports reversible disable/restore by moving entries to/from `.novacraft-disabled`. It validates archive paths, duplicate entries, links, entry counts and expanded size. It never permanently deletes packs or overwrites an existing entry. It does not edit Minecraft's selected-resource list or shader-mod-specific settings; re-enable a restored pack in Minecraft itself. Datapack cards install ZIPs into a user-selected world folder after checking for level.dat. These downloads use HTTPS from the official Modrinth CDN and SHA-512 verification.
- Modrinth `.mrpack` import/export is integrated into build profiles. Modrinth online modpack cards download and import compatible `.mrpack` files into a separate instance.
- CurseForge modpack cards have a separate provider selector and can download/import the official manifest ZIP into an isolated instance. Local CurseForge `.zip` archives can also be imported. CurseForge file references are resolved through its official API and downloaded files are checked against provider SHA-1 metadata; manifest overrides are path-validated and unpacked into a staging folder before the instance is populated.
- CurseForge cards prefer the project logo and fall back only to screenshots returned for the same project ID. The loader restricts image downloads to the official media CDN and leaves a generated initials tile when the provider supplies no usable artwork. Project galleries can be opened from their cards and load provider-returned images on demand with bounded memory and disk caching.
- CurseForge integration requires the user's own API key issued/approved for third-party use. The key is encrypted with Windows DPAPI for the current Windows account and is not stored in `settings.json` or logs. Without a key, the Modrinth catalog keeps working but CurseForge search/download/import stays unavailable.
- Build profiles are stored in `%LOCALAPPDATA%\\NovaCraft\\builds.json`; every profile has its own game folder for `mods`, `config`, `saves`, resource packs and shaders. Heavy libraries, versions, assets and Java runtime files are shared to avoid duplicate downloads.
- Launching a build synchronizes its Minecraft version, loader, RAM, FPS options and game path with the launch controls before starting the game. Manual version/loader changes resolve a matching isolated instance.
- Existing non-empty legacy game directories are adopted in place as `Старая основная папка`; files are not moved or deleted. Removing a build now removes its registry entry while preserving the game directory, mods and worlds; an active build is switched to another registered build or the default game directory.
- The build manager's `Копия...` action opens a selective-copy wizard for mods, configs, resource packs, shader packs, worlds/saves (including datapacks), screenshots, client settings and the optional `servers.dat` server list. It creates a separate instance folder, never changes the source, rejects symbolic links/junctions, and runs the copy in the background. Before copying, it estimates selected file count/size and checks free disk space with a safety reserve; the UI reports file/byte progress and supports cancellation. Partial destination data is cleaned up on cancellation or failure. World data, screenshots and server addresses are opt-in. A pending marker keeps interrupted copies out of normal build discovery; pending profiles stay hidden until validated recovery completes or an orphaned partial copy is removed.
- Build profile and instance metadata are validated on load/save: unsupported loaders and invalid IDs/paths are rejected rather than silently coerced. One damaged instance record is skipped by normal discovery so it does not block other builds.
- Each build card has a Worlds manager scoped to that build's `saves` directory. It lists worlds containing `level.dat`, shows approximate size and scan completeness, opens world folders, creates per-world ZIP backups with a SHA-256 manifest, verifies backups and restores them as a new world folder. Restore uses staging and refuses to overwrite an existing world. There is deliberately no world-delete action in this manager.
- Custom OGG background-music resource-pack generation. The generated pack uses a fixed pack format value of 34 (Minecraft 1.21.1), so compatibility with other game versions is not guaranteed. The user must enable the pack in Minecraft's Resource Packs menu.
- Local PNG skin selection, validation and preview. The selected PNG is stored by profile ID under %LOCALAPPDATA%\\NovaCraft\\skins\\<profileId>.png. It is not uploaded to a server.
- Optional SkinsRestorer command helper. Other players see the skin only on servers that support the relevant plugin/command and permit the player to use it.
- Settings for game directory, RAM limit, resolution, fullscreen, close-after-launch, auto-repair toggle and extra JVM arguments.
- Java Runtime Manager discovers installations from standard Windows folders, JAVA_HOME, PATH and supported registry locations. A selected java.exe/javaw.exe can be inspected with a bounded probe that reads Java version, vendor, architecture and data model. Minecraft metadata supplies the required Java major version when available; older runtimes are blocked, while newer or unknown compatibility requires confirmation. A verified Java path can be assigned to the active build profile, or the build can return to CmlLib's automatic runtime. A custom Java override is checked again before launch. The manager does not install arbitrary JDK distributions itself; CmlLib remains responsible for preparing the runtime it manages. It does not repair every Java, mod or runtime crash.
- The performance page can install Sodium for Fabric/Quilt or Embeddium for Forge only when the detected GPU/OpenGL meets the project's compatibility gate. These rendering mods are installed through the tracked Modrinth installer, with dependency resolution, CDN/SHA-512 verification and inclusion in the per-instance update manifest. If the modern renderer gate fails, the page offers a legacy OpenGL set (ImmediatelyFast, Entity Culling, FerriteCore and Lithium or ModernFix) only when Modrinth publishes a stable file for the exact Minecraft version and loader. Modrinth version metadata does not verify a specific GPU/driver, so this fallback is not a guarantee of FPS gains or complete graphics compatibility. The Legacy OpenGL graphics preset changes only the active instance's `options.txt`: it lowers render/simulation distance, particles, entity distance, clouds, shadows, mipmaps and graphics quality. It preserves unrelated options, creates a one-time `.novacraft-backup` beside the file and provides a restore action. If `options.txt` did not exist before the first application, a small marker records that state so Restore removes only the generated file. Directory and reparse-point paths are rejected rather than overwritten. It adapts option keys for older `1.x` and year-based `26.x` releases; it does not change drivers or promise a fixed FPS gain.

## Not implemented / not verified

- Stage B isolated instances and shared CmlLib storage are now integrated into the build-profile UI and launch path in this branch. An unauthenticated offline process-launch path is intentionally not included. Legitimate game runtime testing requires an authorized session; migration testing against a real user's existing folder still remains necessary.
- Stage C is partial. The shell's selected navigation item now has an active icon tint and accent marker, and catalog cards show provider artwork or a project-derived monogram when artwork is absent. Several older sub-pages still use fixed coordinates; the full component/theme migration and 100/125/150% DPI validation have not been completed.
- Stage D dependency and update management is partial. Required dependencies for selected Modrinth mods are resolved; CurseForge mod installation resolves required dependencies with a bounded dependency walk. Installed Modrinth JARs are tracked in a per-instance `novacraft-mods.json` manifest with SHA-512 verification. Modrinth update discovery and a transactional replacement path are implemented: the new file and required missing dependencies are verified in staging, the old JAR is backed up until the manifest commit, and failed replacement attempts roll back. CurseForge-installed JARs have a separate per-instance manifest with provider project/file IDs and SHA-1 verification; stable selected-file update checks and transactional replacement are implemented, with dependency blockers shown before applying an update. Manually copied JARs are not claimed or updated by either provider manager. Automatic background updates are not implemented. End-to-end live API behavior and broad real-pack compatibility still require manual testing.
- Import/export support is present for Modrinth `.mrpack`; the CurseForge integration imports CurseForge `.zip` manifests but does not export a CurseForge manifest.
- Stage F is partial. Java discovery, runtime inspection, compatibility evaluation and per-build custom Java selection are implemented; arbitrary standalone JDK download/installation and runtime repair are not. Per-build Worlds management supports listing, backup and restore-as-new with per-file SHA-256 checks. Resource-pack and shader-pack managers support listing, validation and reversible file disable/restore, but do not change Minecraft or shader-mod selection settings. A dedicated screenshots manager and automatic screenshot organisation are not implemented. Full repair polish remains incomplete.
- Presence in Mojang's manifest does not prove compatibility with every third-party loader or Java runtime.
- Microsoft/Mojang authentication and online account sessions are not implemented.
- The version catalog cache is a catalog fallback only; cached version presence does not guarantee that the corresponding game files can be downloaded or launched offline.
- A local skin is not guaranteed to be visible to other players on third-party or offline-mode servers.
- Automatic upload of a local skin PNG to a skin host is not implemented.
- Automatic enabling of the generated music resource pack is not implemented.
- Runtime testing of Vanilla, Fabric, Forge and Quilt across supported Minecraft versions remains incomplete.
- Full game-process crash analysis or guaranteed automatic repair is not implemented.
- The CurseForge integration has parser/path validation tests, but live API access, downloads with an approved key, end-to-end pack launch and compatibility across real CurseForge packs have not yet been manually verified.
- No independent security audit of CmlLib.Core, NuGet dependencies, Java, Minecraft downloads or third-party mods has been performed.

### Музыка

- Музыкальная страница включает встроенную оригинальную инструментальную тему NovaCraft: WAV создаётся локально при первом открытии раздела и сохраняется в папке приложения.
- Проигрыватель поддерживает локальные MP3/WAV, плейлист, переключение треков, паузу, продолжение и громкость. Пользовательские файлы не копируются и не отправляются в сеть.
- Генератор отдельного OGG-ресурс-пака для Minecraft 1.21.1 сохранён; его включение в игре остаётся ручным.

## Build and verification

GitHub Actions workflow .github/workflows/build.yml restores and builds the solution with warnings treated as errors, runs the xUnit tests, publishes a self-contained single-file Windows x64 executable, creates a portable ZIP and builds the Inno Setup installer. It also performs an installer install/uninstall smoke test and a short application-startup smoke test on a Windows runner.

A successful workflow confirms the build, tests and those limited smoke checks. It is not a substitute for manually testing Minecraft gameplay, all loader/version combinations, migration of an existing user's game folder or the 100/125/150% DPI layouts.

The executable is not padded with junk to reach an arbitrary file size.
