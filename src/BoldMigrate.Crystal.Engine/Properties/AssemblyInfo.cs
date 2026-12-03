using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("BoldMigrate.Crystal.Engine")]
[assembly: AssemblyDescription("Library for converting Crystal Reports (.rpt) files to RDL format")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("BoldReports")]
[assembly: AssemblyProduct("BoldMigrate.Crystal.Engine")]
[assembly: AssemblyCopyright("Copyright © BoldReports")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: ComVisible(false)]
[assembly: Guid("a1b2c3d4-e5f6-7890-abcd-ef1234567890")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

// The pipeline, mappers and checks are internal by design; the characterization
// suite and worker process exercise them directly rather than widening the public
// surface just to make them testable.
[assembly: InternalsVisibleTo("BoldMigrate.Crystal.Engine.Tests")]
[assembly: InternalsVisibleTo("BoldMigrate.Crystal.Worker.Tests")]
[assembly: InternalsVisibleTo("BoldMigrate.Workers.Crystal")]
[assembly: InternalsVisibleTo("BoldMigrate.Workers.Crystal.x86")]
