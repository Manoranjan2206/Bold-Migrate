using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Lists every public readable property of every loaded CrystalDecisions type and whether extraction
    /// reached it in any report, so gaps in coverage are visible instead of assumed.
    /// </summary>
    internal static class ApiCoverage
    {
        public static string Key(PropertyInfo property) => property.DeclaringType?.FullName + "." + property.Name;

        public static (int Reached, int Total) Write(string csvPath, IEnumerable<Assembly> assemblies, HashSet<string> reached,
                                                     Dictionary<string, string> omitted)
        {
            int total = 0, reachedCount = 0;
            Assembly[] all = assemblies.ToArray();
            Dictionary<string, List<Type>> reachedTypesByProperty = ReachedTypesByProperty(all, reached);
            using (var csv = new CsvWriter(csvPath, "Assembly", "Type", "TypeKind", "Property", "PropertyType", "Reached"))
            {
                foreach (Assembly assembly in all.OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
                {
                    foreach (Type type in ExportedTypes(assembly).Where(IsDescribable).OrderBy(t => t.FullName, StringComparer.Ordinal))
                    {
                        PropertyInfo[] properties = type
                            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                            .Where(p => p.CanRead && (p.GetIndexParameters().Length == 0 ||
                                                      (p.GetIndexParameters().Length == 1 && p.GetIndexParameters()[0].ParameterType.IsEnum)))
                            .ToArray();
                        foreach (PropertyInfo property in properties)
                        {
                            string status = reached.Contains(Key(property)) ? "yes"
                                : ReadThroughEquivalent(type, property.Name, reachedTypesByProperty) ? "yes (via identical interface or subclass)"
                                : omitted.TryGetValue(Key(property), out string reason) ? "yes (not repeated: " + reason + ")"
                                : "no";
                            total++;
                            if (status.StartsWith("yes", StringComparison.Ordinal))
                            {
                                reachedCount++;
                            }
                            csv.WriteRow(assembly.GetName().Name, type.FullName, type.IsInterface ? "interface" : "class",
                                         property.Name, property.PropertyType.FullName ?? property.PropertyType.Name, status);
                        }
                    }
                }
            }
            return (reachedCount, total);
        }

        /// <summary>For each reached property name, the types it was read through.</summary>
        static Dictionary<string, List<Type>> ReachedTypesByProperty(Assembly[] assemblies, HashSet<string> reached)
        {
            var typesByName = assemblies.SelectMany(ExportedTypes)
                                        .Where(t => t.FullName != null)
                                        .GroupBy(t => t.FullName)
                                        .ToDictionary(g => g.Key, g => g.First());
            var result = new Dictionary<string, List<Type>>(StringComparer.Ordinal);
            foreach (string key in reached)
            {
                int dot = key.LastIndexOf('.');
                if (dot > 0 && typesByName.TryGetValue(key.Substring(0, dot), out Type type))
                {
                    string property = key.Substring(dot + 1);
                    if (!result.TryGetValue(property, out List<Type> types))
                    {
                        result[property] = types = new List<Type>();
                    }
                    types.Add(type);
                }
            }
            return result;
        }

        /// <summary>
        /// A property counts as read when it was read through a subclass that overrides it, or through an
        /// identically named interface in another assembly (RAS interop repeats interfaces such as ISCRField).
        /// </summary>
        static bool ReadThroughEquivalent(Type type, string property, Dictionary<string, List<Type>> reachedTypesByProperty) =>
            reachedTypesByProperty.TryGetValue(property, out List<Type> types) &&
            types.Any(t => t != type && (type.IsAssignableFrom(t) || (t.IsInterface && type.IsInterface && t.Name == type.Name)));

        // COM coclass wrappers (FieldObjectClass, ...) duplicate their interfaces, which the walker reads instead.
        static bool IsDescribable(Type type) =>
            (type.IsInterface || type.IsClass || (type.IsValueType && !type.IsEnum)) &&
            !(type.IsClass && type.IsImport) &&
            !typeof(Delegate).IsAssignableFrom(type) &&
            !typeof(Attribute).IsAssignableFrom(type) &&
            !typeof(Exception).IsAssignableFrom(type);

        static IEnumerable<Type> ExportedTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetExportedTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(t => t != null && t.IsPublic);
            }
            catch
            {
                return Enumerable.Empty<Type>();
            }
        }
    }
}
