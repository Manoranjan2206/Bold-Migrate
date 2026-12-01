## 1. Update App.config and App.x86.config to add the Dependencies probing path

- [x] 1.1 Add `<runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"><probing privatePath="Dependencies" /></assemblyBinding></runtime>` to `console/App.config`, keeping the existing `<startup>` and `<dependentAssembly>` block intact.
- [x] 1.2 Add the same `<probing privatePath="Dependencies" />` element to `console/App.x86.config`, keeping the existing `<startup>` and `<dependentAssembly>` block intact.

## 2. Add the OrganizeBuildOutput MSBuild target to the console project

- [x] 2.1 In `console/CrystalReportToSSRSConverter.csproj`, after the existing `GenerateLicenseFile` target, add a new `<Target Name="OrganizeBuildOutput" AfterTargets="GenerateLicenseFile">` element.
- [x] 2.2 Inside the target, add a `<MakeDir Directories="$(OutputPath)Dependencies" />` call so the subfolder exists (idempotent — does not error if it already exists).
- [x] 2.3 Inside the target, build an `ItemGroup` named `DependenciesToMove` that globs `$(OutputPath)\*.dll` and `$(OutputPath)\*.pdb`, excluding the produced EXE (`$(AssemblyName).exe` / `$(AssemblyName).x86.exe`) and any file already under `$(OutputPath)Dependencies\*`.
- [x] 2.4 Add `<Move SourceFiles="@(DependenciesToMove)" DestinationFiles="@(DependenciesToMove->'$(OutputPath)Dependencies\%(Filename)%(Extension)')" OverwriteReadOnlyFiles="true" />` to relocate the items into the subfolder.
- [x] 2.5 Add a comment block above the target explaining the layout contract and the dependency on `GenerateLicenseFile` having run first.

## 3. Verify Debug and Release builds produce the correct layout

- [x] 3.1 Run `dotnet msbuild console/CrystalReportToSSRSConverter.csproj -property:Configuration=Debug` (clean `bin\Debug\` first) and confirm `bin\Debug\` contains only the EXE, EXE config, `BoldLicense.txt`, the `Dependencies\` subfolder, and the `OTel-logs\` subfolder, and `bin\Debug\Dependencies\` contains the engine DLL and all third-party runtime DLLs.
- [x] 3.2 Repeat step 3.1 for `Release`.
- [x] 3.3 Run the x86 platform build (`-property:Platform=x86`) for both `Debug` and `Release` and confirm `CrystalReportToSSRSConverter.x86.exe` and `CrystalReportToSSRSConverter.x86.exe.config` are the executables in the output root, and that `Dependencies\` is populated identically.
- [x] 3.4 Run the build twice in a row without cleaning and confirm the second run is a no-op for the move (no duplicate files, no errors).

## 4. Verify runtime resolution from the Dependencies subfolder

- [x] 4.1 Launch `bin\Release\CrystalReportToSSRSConverter.exe` and confirm it starts without `FileNotFoundException` / `IOException` (use a no-argument or `--help` invocation if one is supported; otherwise launch with a sample `.rpt` from `rpt_report/`). (Note, T-068: `rpt_report/` has since been removed; the console now supports `--help` and starts interactively without arguments.)
- [x] 4.2 Repeat with `bin\Release\CrystalReportToSSRSConverter.x86.exe` on an x86-capable host.
- [x] 4.3 Enable Fusion logging (`FusionLog` registry or `FusionEnableLog`) for one launch to confirm the `Dependencies` subfolder is in the probed path list.
- [x] 4.4 Confirm binding redirects declared in `App.config` and `App.x86.config` (CrystalDecisions.*, Microsoft.Extensions.Logging*, System.Text.Json, System.Text.Encodings.Web) are still applied when loading the relocated assemblies.

## 5. Clean up the previously manually organized output (optional, only for cleanliness)

- [x] 5.1 If desired, delete the existing `console\bin\Release\Dependencies\` directory so the new build repopulates it from scratch.
- [x] 5.2 If desired, delete the DLLs currently in `console\bin\Release\` so the new build relocates them into the `Dependencies\` subfolder.
