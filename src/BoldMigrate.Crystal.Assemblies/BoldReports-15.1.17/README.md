# BoldReports.Web 15.1.17 (net462)

Taken from the `BoldReports.Web` 15.1.17 NuGet package, `lib/net462`. Consumed on `net48` by
`BoldMigrate.Crystal.Engine` and `BoldMigrate.Workers.Crystal` for the RDL object model that phase 6
("RDL confirmation") reads the written RDL back through.

It replaces the pinned `../BoldReports.WPF.dll` (5.3460.16.0) for those two projects, so the RDL is
confirmed against **the same engine version `BoldMigrate.Api` ships (15.1.17)** rather than a much older
one. Previously a report could pass phase 6 here and still be rejected by a customer's server.

## Why a file rather than a PackageReference

`BoldReports.Web` declares Syncfusion, SSH.NET and `Microsoft.SqlServer.TransactSql.ScriptDom`
dependencies that these projects never call. Referencing it as a package pulls that graph into a `net48`
app and makes MSBuild regenerate its binding redirects — the generated `System.ValueTuple` redirect
pointed at 4.0.5.0, which `net48` does not have, and the worker died on startup before doing any work.
`ExcludeAssets="all"` does not help: the dependency graph still drives redirect generation, and turning
`AutoGenerateBindingRedirects` off is not an option either, because it contributes six redirects that
`App.config` does not carry.

Only the RDL DOM types are used here, and they need none of those dependencies. This matches how every
other third-party assembly in this folder is already referenced.

## Updating it

Match whatever version `BoldMigrate.Api.csproj` uses, then re-run the conversion and check the RDL
hashes against `D:\CrystalConvertedRDL\baseline-ada7224\rdl-hashes.csv`. The object model takes no part
in building the RDL, so every hash must still match; a changed hash means something else moved.

## Why BoldRender still uses the 5.3460 `BoldReports.WPF.dll`

`BoldReports.Web` cannot do the rendering job on `net48`, so do not try to move
`BoldMigrate.Crystal.Tools/BoldRender` onto it. It was tried and measured: the report converts to a
byte-identical RDL, but every expression comes back a render error and the conversion rate drops
(AIAG_LABEL 99.9% -> 96.0%), with

    TypeLoadException: Could not load type 'System.Object' from assembly
    'System.Private.CoreLib, Version=10.0.0.0' because the parent does not exist.
        at BoldReports.Base.Utils.ReportUtil.GetLicenseValidation()

`System.Private.CoreLib` is .NET Core's core library and does not exist on .NET Framework, so that
licence check cannot pass on `net48`. Shipping the matching `Bold.Licensing` 15.1.17 does not help.
The engine is unaffected because it only deserializes the RDL object model and never calls the writer.

`BoldReports.WPF` is published at 15.1.17 as well, with `net462`, `net8.0`, `net9.0` and `net10.0`
builds -- "WPF" is the package name for the desktop writer, not a statement about the dependency. So
version-matching the renderer is possible along one of two routes, neither of them a free swap:

- `BoldReports.WPF` 15.1.17 `net462`, which keeps `net48` and both bitnesses but moves Syncfusion from
  20.2.0.36 to 33.1.44, and still keeps the WPF package.
- one of its `net8.0`+ builds, which would drop WPF for real, but needs `BoldRender` retargeted. Note
  that `PdfRaster.cs` rasterises through WinRT (`Windows.Data.Pdf`), so that port is not free either.

Either way the previews feed the phase 7 comparison, so re-run the full set and check the rates before
believing it: the rate drop above is exactly what an unverified swap looks like.
