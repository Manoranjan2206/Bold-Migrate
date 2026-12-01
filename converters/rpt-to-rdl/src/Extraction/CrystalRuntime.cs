using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Locates and loads the SAP Crystal Reports for Visual Studio runtime by reflection, so the tool
    /// builds without a compile-time reference and reports a clear error when the runtime is missing.
    /// </summary>
    internal sealed class CrystalRuntime
    {
        const string PublicKeyToken = "692fbea5521e1304";
        const string EngineAssemblyName = "CrystalDecisions.CrystalReports.Engine";

        // Viewer and designer UI only; they describe no part of the report itself.
        static readonly string[] UiAssemblyPrefixes =
        {
            "CrystalDecisions.Windows.Forms", "CrystalDecisions.Web", "CrystalDecisions.VSDesigner",
        };

        readonly string _probeDirectory;

        CrystalRuntime(Assembly engine, string probeDirectory)
        {
            Engine = engine;
            _probeDirectory = probeDirectory;
        }

        public Assembly Engine { get; }

        /// <summary>Every CrystalDecisions assembly loaded by <see cref="LoadAllAssemblies"/>.</summary>
        public List<Assembly> Assemblies { get; } = new List<Assembly>();

        /// <summary>Assemblies found but not loadable, with the reason.</summary>
        public List<string> LoadFailures { get; } = new List<string>();

        public Version Version => Engine.GetName().Version;

        public string Location => Engine.Location;

        public static CrystalRuntime TryLoad(string probeDirectory, out string error)
        {
            error = null;
            if (!string.IsNullOrEmpty(probeDirectory))
            {
                AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                {
                    string candidate = Path.Combine(probeDirectory, new AssemblyName(args.Name).Name + ".dll");
                    return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
                };

                string direct = Path.Combine(probeDirectory, EngineAssemblyName + ".dll");
                if (File.Exists(direct))
                {
                    return new CrystalRuntime(Assembly.LoadFrom(direct), probeDirectory);
                }
            }

            Version version = FindGacVersions().OrderByDescending(v => v).FirstOrDefault();
            if (version == null)
            {
                string bits = Environment.Is64BitProcess ? "64" : "32";
                error = "SAP Crystal Reports for Visual Studio runtime was not found in the GAC. Install the " + bits + "-bit " +
                        "runtime (CRRuntime_" + bits + "bit_13_0_*.msi).";
                return null;
            }

            try
            {
                return new CrystalRuntime(Assembly.Load(FullName(EngineAssemblyName, version)), null);
            }
            catch (Exception ex)
            {
                error = $"Failed to load {EngineAssemblyName} {version}: {ex.Message}";
                return null;
            }
        }

        /// <summary>The native print engine (crpe32.dll) of the installed runtime, or null.</summary>
        public static string NativeEngineLocation()
        {
            string platform = Environment.Is64BitProcess ? "win64_x64" : "win32_x86";
            foreach (string programFiles in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
            {
                if (string.IsNullOrEmpty(programFiles))
                {
                    continue;
                }
                string candidate = Path.Combine(programFiles, @"SAP BusinessObjects\Crystal Reports for .NET Framework 4.0\Common\SAP BusinessObjects Enterprise XI 4.0", platform, "crpe32.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        public object CreateReportDocument()
        {
            Type type = Engine.GetType("CrystalDecisions.CrystalReports.Engine.ReportDocument", throwOnError: true);
            return Activator.CreateInstance(type);
        }

        /// <summary>
        /// Loads every CrystalDecisions assembly of this runtime version (GAC or --crystal-dir), so the COM
        /// interfaces of the RAS model can be matched against live objects and the API coverage is complete.
        /// </summary>
        public void LoadAllAssemblies()
        {
            IEnumerable<string> names = _probeDirectory != null
                ? Directory.GetFiles(_probeDirectory, "CrystalDecisions.*.dll").Select(Path.GetFileNameWithoutExtension)
                : FindGacAssemblyNames(Version);

            foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                if (UiAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                try
                {
                    Assemblies.Add(_probeDirectory != null
                        ? Assembly.LoadFrom(Path.Combine(_probeDirectory, name + ".dll"))
                        : Assembly.Load(FullName(name, Version)));
                }
                catch (Exception ex)
                {
                    LoadFailures.Add($"{name}: {ObjectDumper.Describe(ex)}");
                }
            }
        }

        static string FullName(string name, Version version) =>
            $"{name}, Version={version}, Culture=neutral, PublicKeyToken={PublicKeyToken}";

        static IEnumerable<string> GacRoots() =>
            GacRoots(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", Environment.Is64BitProcess).Where(Directory.Exists);

        /// <summary>
        /// The GAC folders a process of the given bitness can load from: MSIL and its own native folder. The engine runs
        /// in both the x86 and the x64 console, and a runtime installed for the other bitness only must read as missing.
        /// </summary>
        internal static string[] GacRoots(string windir, bool is64BitProcess)
        {
            string native = is64BitProcess ? "GAC_64" : "GAC_32";
            return new[]
            {
                Path.Combine(windir, @"Microsoft.NET\assembly\GAC_MSIL"),
                Path.Combine(windir, @"Microsoft.NET\assembly", native),
                Path.Combine(windir, @"assembly\GAC_MSIL"),
                Path.Combine(windir, @"assembly", native),
            };
        }

        /// <summary>Versions in GAC folder names such as "v4.0_13.0.4000.0__692fbea5521e1304" or "13.0.2000.0__692fbea5521e1304".</summary>
        static IEnumerable<Version> VersionsIn(string assemblyFolder)
        {
            foreach (string dir in Directory.GetDirectories(assemblyFolder))
            {
                string[] parts = Path.GetFileName(dir).Split(new[] { "__" }, StringSplitOptions.None);
                if (parts.Length < 2 || !parts[1].Equals(PublicKeyToken, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string versionText = parts[0].StartsWith("v4.0_", StringComparison.Ordinal) ? parts[0].Substring(5) : parts[0];
                if (Version.TryParse(versionText, out Version version))
                {
                    yield return version;
                }
            }
        }

        static IEnumerable<Version> FindGacVersions() =>
            GacRoots()
                .Select(root => Path.Combine(root, EngineAssemblyName))
                .Where(Directory.Exists)
                .SelectMany(VersionsIn);

        static IEnumerable<string> FindGacAssemblyNames(Version version) =>
            GacRoots()
                .SelectMany(Directory.GetDirectories)
                .Where(dir => Path.GetFileName(dir).StartsWith("CrystalDecisions.", StringComparison.OrdinalIgnoreCase))
                .Where(dir => VersionsIn(dir).Contains(version))
                .Select(Path.GetFileName);
    }
}
