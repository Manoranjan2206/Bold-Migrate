## Context

> **Updated 2026-11-22:** the keys file is now `.env` (JSON, `{ "licenseKey": "", "isOfflineKey": false }`, written by the `GenerateLicenseFile` target from `console/.env` or the template `console/.env.example`); it replaced the JSON `BoldLicense.txt`, which the console still reads for one release. References in this change were updated to `.env`.

The console project (`console/CrystalReportToSSRSConverter.csproj`) currently produces its primary outputs into `bin\Debug\` or `bin\Release\` next to all of its dependency DLLs (the engine library `CrystalReportToSSRSConverterEngine.dll`, third-party libraries such as `BoldReports.WPF.dll`, `Bold.Licensing.dll`, `Newtonsoft.Json.dll`, and a long tail of OpenTelemetry / Microsoft.Extensions.* / System.* runtime DLLs). The build also already includes an `AfterTargets="Build"` target (`GenerateLicenseFile`) that copies `.env` into the output root and creates the `OTel-logs` directory.

The release layout visible in `console\bin\Release\Dependencies\` is currently produced only by manual organization (a post-build copy outside MSBuild), not by the project itself. We want to make this layout the default for every configuration/platform so the deliverable is consistent and self-organizing.

The runtime is .NET Framework 4.8 (`net48` / `v4.8`). The CLR on .NET Framework honors `<probing privatePath="..." />` in `<runtime><assemblyBinding>` of the EXE's `.config` file, which is the standard, code-free mechanism to add subdirectories of the EXE base directory to the assembly search path. We will rely on this rather than introducing a custom `AppDomain.AssemblyResolve` hook.

## Goals / Non-Goals

**Goals:**

- Move every `.dll` (and accompanying `.pdb` for Debug) into `bin\<Configuration>\Dependencies\` as part of the build.
- Keep `.env`, the produced EXE, the EXE's `.config`, and the `OTel-logs` directory in `bin\<Configuration>\`.
- Make the layout identical across `Debug`/`Release` and `AnyCPU`/`x86`/`x64`.
- Add CLR probing for the `Dependencies` subfolder via the EXE's `.config` so the EXE can load relocated dependencies without any code change.
- Operate automatically inside MSBuild so no manual file movement is required.

**Non-Goals:**

- Changing the `src` library project (`src/CrystalReportToSSRSConverterEngine.csproj`) — its output DLL is moved by the console project's post-build step.
- Modifying the build matrix (no new Configurations or Platforms).
- Producing a single-file or self-contained publish output — this is for regular build output, not `dotnet publish`.
- Changing NuGet package versions, references, or binding redirects beyond adding the probing path.
- Removing or rewriting the existing `GenerateLicenseFile` target — it is reused (chained) by the new target so `.env` and `OTel-logs` continue to be created.

## Decisions

### Decision 1: Implement the move as an MSBuild `AfterBuild` target in the console `.csproj`

Add a new target `OrganizeBuildOutput` wired to `AfterBuild` (after `Build` and after the existing `GenerateLicenseFile` target) in `console/CrystalReportToSSRSConverter.csproj`. The target runs `RemoveDir`/`MakeDir`/item-move operations declaratively in MSBuild so it works identically from `dotnet msbuild`, `msbuild`, and the IDE's Build command.

**Why MSBuild and not a PowerShell/.bat post-build step:**

- Keeps the layout definition next to the project that owns the output, so it travels with the `.csproj`.
- Runs from inside the existing build pipeline (no extra tool to install on a build agent).
- Works for all five `Configuration|Platform` combos the console `.csproj` already defines without per-config duplication.
- Can be unit-tested by inspecting the output folder after a build.

**Alternatives considered:**

- *Custom MSBuild `.targets` file imported by the `.csproj`*: possible, but the logic is small and project-specific, so inlining in the `.csproj` keeps it discoverable.
- *PowerShell post-build script*: would require shipping a script and an extra `Exec` task, and would be harder to verify in CI.
- *Changing `OutputPath` of the referenced `src` project to `bin\<Configuration>\Dependencies\`*: would change the library's own output layout and create a circular-looking structure; also, the engine output is referenced from `..\src\bin\$(Configuration)\net48\` in the console `.csproj`, so relocating it in `src` would mean updating the HintPath. That is more invasive and conflates "library output" with "deployment packaging."

### Decision 2: Use an `ItemGroup` driven by `@(ReferencePath)` / `@(AllItemsInProject)` to identify DLLs to move

The target enumerates `*.dll` and `*.pdb` files in `$(OutputPath)` (excluding the EXE, the EXE's `.config`, `.env`, and the existing `Dependencies\` subfolder itself), then issues `<Move>` tasks into `$(OutputPath)Dependencies\`. Using a glob over `$(OutputPath)` is robust: it covers the engine DLL, third-party DLLs referenced via `HintPath`, and the NuGet package payloads regardless of which one introduced them, and it does not require the `.csproj` to enumerate them.

**Why a glob and not a curated list:**

- The list of dependency DLLs already grew long (28+ files in `bin\Release\Dependencies\`). Hand-maintaining a list in the `.csproj` would rot every time a NuGet package is added or removed.
- A glob over `$(OutputPath)` always reflects the *actual* runtime closure of the build, so the build can never "forget" to move a newly added dependency.

**Exclusions (handled by the glob filter, not by a deny list):**

- The produced EXE: kept in the root by virtue of not matching `*.dll`/`*.pdb`.
- The EXE's `.config`: not matched.
- `.env`: not matched.
- `OTel-logs\`: excluded because we only glob top-level files in `$(OutputPath)`, not subdirectories, and we run *after* the existing `GenerateLicenseFile` target has placed the license file. The `Dependencies` subfolder itself is also excluded (we ensure it exists with `MakeDir` *before* the move and exclude `$(OutputPath)Dependencies\*` from the glob).
- Any file that is already inside `Dependencies\`: filtered out by the glob pattern.

### Decision 3: Resolve dependencies via `<probing>` in the EXE `.config`, not via code

Add a `<runtime><assemblyBinding><probing privatePath="Dependencies" /></assemblyBinding></runtime>` block to both `App.config` (used by `AnyCPU`/`x64`) and `App.x86.config` (used by `x86`). The CLR resolves the `privatePath` relative to the EXE's base directory, so the relocated dependencies are found automatically.

**Why `<probing>` and not `AppDomain.AssemblyResolve`:**

- The CLR's standard mechanism; no application code required, so no perf cost on startup and no risk of leaking a handler.
- The handler-free approach is also the only one that works for native dependencies that the CLR probes by name (e.g., CrystalDecisions native interop), because those rely on the same probing chain.
- Works for both x64 and x86 because both `.config` files will be updated in lockstep.

**Why not a `<codeBase>` element:**

- `<codeBase>` requires an absolute path or a URL; an absolute path to `$(OutputPath)Dependencies\` would not be portable across machines, and a `<probing>` path is portable because it is relative to the EXE base directory.

### Decision 4: Keep the `GenerateLicenseFile` target as the predecessor of the new target

The existing `GenerateLicenseFile` target (`AfterTargets="Build"`) is what copies `.env` and creates the `OTel-logs` directory. The new `OrganizeBuildOutput` target must run *after* it, otherwise `.env` could be moved into `Dependencies\` if it happened to be touched again. We make `OrganizeBuildOutput` depend on `GenerateLicenseFile` by setting `AfterTargets="GenerateLicenseFile"` (or chaining explicitly via `<MSBuild Targets="...">`). This is a small, well-understood MSBuild pattern.

### Decision 5: Do not change the `src` library's `OutputPath` or its references

The console project references `..\src\bin\$(Configuration)\net48\…` DLLs by `HintPath`. We leave that path alone and let the console's `OrganizeBuildOutput` target move the engine DLL after it is copied into the console's `bin\<Configuration>\`. This keeps the library project self-contained and makes the "deployment layout" a concern of the consuming EXE project, which matches the requirement.

## Risks / Trade-offs

- **Risk: A new build output file (non-DLL, non-PDB) is added and ends up in the wrong place.**
  - *Mitigation:* The glob in `OrganizeBuildOutput` only matches `*.dll` and `*.pdb`. Anything else (logs, additional `.txt` artifacts, `OTel-logs\*`) is left in the root. The requirement explicitly lists the files that must remain in the root, and the implementation respects that allow-list via the file extension filter.

- **Risk: A new dependency DLL is referenced by something other than the EXE and is not relocated by the post-build step (e.g., a `Content` item that is referenced via `$(OutputPath)` in code).**
  - *Mitigation:* The glob enumerates the final `$(OutputPath)` after the build completes, so any file the build itself deposits there will be moved. Only files placed by external tooling *after* the build (e.g., a manual drop into `bin\Release\`) would escape. The requirement is to "automatically" reorganize what the build produces, which this satisfies.

- **Risk: `<probing privatePath="Dependencies" />` does not redirect native (mixed-mode) dependency probing on the user's machine.**
  - *Mitigation:* The .NET Framework CLR applies the same probing path to native dependency resolution for mixed-mode assemblies. We document this and, if a user reports a native load failure from a relocated assembly, we can add an `AppDomain.AssemblyResolve` fallback as a follow-up without changing the spec.

- **Risk: PDBs for the engine library are produced in `src/bin/$(Configuration)/net48/`. The console `.csproj` does not explicitly bring them across, so they may or may not be present in the console `bin\<Configuration>\`.**
  - *Mitigation:* The glob is `$(OutputPath)\**\*.pdb`, scoped to top-level for predictability. We also include the matching engine `.pdb` if MSBuild copies it; if it is not copied, the move is a no-op for that file and the spec is still satisfied (the requirement is about DLLs, with PDBs as a "follow-DLLs" courtesy).

- **Risk: Idempotency — running the build twice must not error or duplicate files.**
  - *Mitigation:* The target uses `MakeDir` (no error if it exists) for the `Dependencies` folder, and the glob explicitly excludes `$(OutputPath)Dependencies\` so the move is a no-op on the second pass.

- **Trade-off: The console project is now responsible for moving DLLs that originate from referenced projects and NuGet packages. If a future contributor adds a new reference without rebuilding, they may not realize the layout is "automated but not magic."**
  - *Mitigation:* Document the target in a comment block at the top of the `<Target>` element so the intent is discoverable from the `.csproj` alone.

## Migration Plan

There is no runtime migration: the executable continues to load from its own base directory, just one level deeper. The only artifact change is the on-disk layout. Steps:

1. Apply the change to `console/CrystalReportToSSRSConverter.csproj` and the two `.config` files.
2. Delete (or accept overwrite of) the manually populated `console\bin\Release\Dependencies\` directory and the DLLs sitting in `bin\Release\`.
3. Run `dotnet msbuild console/CrystalReportToSSRSConverter.csproj -property:Configuration=Debug` (or `Release`) once to regenerate the layout.
4. Verify the spec scenarios by inspecting the output folder and by launching the EXE.
5. Rollback: revert the `.csproj` and `.config` edits; the previous layout is restored on the next build because the post-build step is the only thing producing the new layout.

## Open Questions

_None._ The approach is fully constrained by the requirement (EXE/config/license in root, DLLs under `Dependencies`, runtime must still load) and the .NET Framework `<probing>` mechanism is the canonical solution. No spec-level or design-level ambiguity remains.
