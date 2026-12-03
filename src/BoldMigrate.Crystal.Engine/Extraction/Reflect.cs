using System;
using System.Globalization;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// Late-bound member access that works for both the managed Engine object model and the COM-based
    /// RAS object model, where live objects are often plain System.__ComObject wrappers.
    /// </summary>
    internal static class Reflect
    {
        static readonly object Gate = new object();
        static Type[] _comInterfaces = new Type[0];
        static int _crystalAssemblyCount = -1;
        static readonly Dictionary<Type, PropertyInfo[]> PropertiesByType = new Dictionary<Type, PropertyInfo[]>();

        public static bool IsCom(object value) => value != null && Marshal.IsComObject(value);

        static readonly Dictionary<Type, Type[]> InterfacesByWrapperType = new Dictionary<Type, Type[]>();
        static readonly Dictionary<string, Type[]> InterfacesByClassName = new Dictionary<string, Type[]>(StringComparer.Ordinal);

        /// <summary>
        /// Every Crystal COM interface the object answers QueryInterface for. Typed RCW classes are cached per
        /// class; plain System.__ComObject wrappers are probed each time. RAS interop repeats some interfaces in
        /// several assemblies (ISCRField in CommonControls and DataDefModel), and all of them are included.
        /// </summary>
        public static Type[] AllComInterfacesOf(object comObject)
        {
            Type runtime = comObject.GetType();
            if (runtime.FullName == "System.__ComObject")
            {
                // Plain wrappers carry no type, but every RAS object reports its coclass in ClassName
                // ("CrystalReports.Table"); objects of one coclass implement the same interfaces.
                string className = null;
                try
                {
                    className = runtime.InvokeMember("ClassName", BindingFlags.GetProperty, null, comObject, null, CultureInfo.InvariantCulture) as string;
                }
                catch
                {
                    // Not a RAS object with ClassName: probe uncached.
                }
                if (className == null)
                {
                    return AllComInterfaces().Where(t => t.IsInstanceOfType(comObject)).ToArray();
                }
                lock (Gate)
                {
                    if (!InterfacesByClassName.TryGetValue(className, out Type[] byClass))
                    {
                        byClass = AllComInterfaces().Where(t => t.IsInstanceOfType(comObject)).ToArray();
                        InterfacesByClassName[className] = byClass;
                    }
                    return byClass;
                }
            }
            lock (Gate)
            {
                if (!InterfacesByWrapperType.TryGetValue(runtime, out Type[] cached))
                {
                    cached = AllComInterfaces().Where(t => t.IsInstanceOfType(comObject))
                                               .Concat(runtime.GetInterfaces().Where(IsCrystalType))
                                               .Distinct().ToArray();
                    InterfacesByWrapperType[runtime] = cached;
                }
                return cached;
            }
        }

        /// <summary>The same-named property on every interface the object implements, for coverage accounting.</summary>
        public static IEnumerable<PropertyInfo> EquivalentProperties(object comObject, string name) =>
            AllComInterfacesOf(comObject).SelectMany(WithBaseInterfaces).Distinct()
                .Select(t => t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .Where(p => p != null);

        /// <summary>Most-derived Crystal COM interfaces implemented by a COM object.</summary>
        public static Type[] ComInterfacesOf(object comObject)
        {
            // RAS interop interfaces often do not declare their bases, so several unrelated-looking interfaces
            // match; the one with the most properties (e.g. CommandTable over ISCRObject) describes the object best.
            Type[] set = AllComInterfacesOf(comObject);
            return set.Where(t => !set.Any(other => other != t && t.IsAssignableFrom(other)))
                      .OrderByDescending(t => PropertiesOfType(t).Length)
                      .ThenBy(t => t.FullName, StringComparer.Ordinal)
                      .ToArray();
        }

        /// <summary>Readable, non-indexed public properties, most-derived declarations first.</summary>
        public static PropertyInfo[] PropertiesOf(object value)
        {
            if (!IsCom(value))
            {
                return PropertiesOfType(value.GetType());
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<PropertyInfo>();
            foreach (Type iface in ComInterfacesOf(value))
            {
                foreach (PropertyInfo property in PropertiesOfType(iface))
                {
                    if (seen.Add(property.Name))
                    {
                        result.Add(property);
                    }
                }
            }
            return result.ToArray();
        }

        public static string TypeNameOf(object value)
        {
            if (!IsCom(value))
            {
                return value.GetType().FullName;
            }

            Type[] interfaces = ComInterfacesOf(value);
            return interfaces.Length == 0 ? "System.__ComObject" : string.Join(" + ", interfaces.Select(t => t.FullName));
        }

        /// <summary>
        /// Resolves a dotted path such as "DataDefController.Database" or "PrintOutputController.GetPrintOptions()".
        /// </summary>
        public static object GetPath(object root, string path)
        {
            object current = root;
            foreach (string segment in path.Split('.'))
            {
                if (current == null)
                {
                    return null;
                }
                current = segment.EndsWith("()", StringComparison.Ordinal)
                    ? Invoke(current, segment.Substring(0, segment.Length - 2))
                    : Get(current, segment);
            }
            return current;
        }

        public static object Get(object target, string name)
        {
            PropertyInfo property = PropertiesOf(target).FirstOrDefault(p => p.Name == name);
            if (property != null)
            {
                return property.GetValue(target, null);
            }
            if (IsCom(target))
            {
                return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null, CultureInfo.InvariantCulture);
            }
            throw new MissingMemberException(TypeNameOf(target), name);
        }

        public static object Invoke(object target, string name, params object[] args)
        {
            IEnumerable<Type> types = IsCom(target) ? ComInterfacesOf(target).SelectMany(WithBaseInterfaces) : new[] { target.GetType() };
            foreach (Type type in types)
            {
                // The overload whose parameter types accept the arguments (SetParameterValue has
                // (string, object) and (int, object)); by-ref "out" parameters accept null.
                MethodInfo method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => m.Name == name && m.GetParameters().Length == args.Length)
                    .FirstOrDefault(m => m.GetParameters().Select((p, i) => Accepts(p.ParameterType, args[i])).All(ok => ok));
                if (method != null)
                {
                    return method.Invoke(target, args);
                }
            }
            if (IsCom(target))
            {
                return target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);
            }
            throw new MissingMethodException(TypeNameOf(target), name);
        }

        static bool Accepts(Type parameterType, object argument)
        {
            Type type = parameterType.IsByRef ? parameterType.GetElementType() : parameterType;
            return argument == null ? !type.IsValueType || parameterType.IsByRef : type.IsInstanceOfType(argument);
        }

        public static bool TryGet(object target, string name, out object value)
        {
            try
            {
                value = Get(target, name);
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }

        public static IEnumerable<object> Items(object collection)
        {
            if (collection is IEnumerable enumerable && !(collection is string))
            {
                foreach (object item in enumerable)
                {
                    yield return item;
                }
                yield break;
            }

            // COM collections that do not expose an enumerator: zero-based Count/Item, as RAS uses.
            if (collection != null && TryGet(collection, "Count", out object countValue) && countValue != null)
            {
                int count = Convert.ToInt32(countValue, CultureInfo.InvariantCulture);
                PropertyInfo indexer = IndexerOf(collection);
                for (int i = 0; i < count; i++)
                {
                    yield return indexer != null ? indexer.GetValue(collection, new object[] { i }) : Invoke(collection, "get_Item", i);
                }
            }
        }

        public static bool IsCollection(object value)
        {
            if (value is string)
            {
                return false;
            }
            if (value is IEnumerable)
            {
                return true;
            }
            return IsCom(value) && IndexerOf(value) != null && PropertiesOf(value).Any(p => p.Name == "Count");
        }

        /// <summary>
        /// Collections indexed by a type rather than a position, such as RAS ConditionFormulas
        /// (one conditional formula per formattable property). Returns the readable entries by key.
        /// </summary>
        public static bool TryGetKeyedItems(object collection, out List<KeyValuePair<string, object>> entries)
        {
            entries = null;
            if (collection == null || collection is string || !IsCom(collection) ||
                TypeNameOf(collection).IndexOf("ConditionFormulas", StringComparison.Ordinal) < 0)
            {
                return false;
            }

            PropertyInfo indexer = EnumIndexersOf(collection).FirstOrDefault();
            if (indexer == null)
            {
                return false;
            }
            entries = EnumIndexedValues(collection, indexer);
            return true;
        }

        /// <summary>
        /// Properties indexed by an enum on an ordinary object, such as per-locale names (CeLocale) on RAS fields
        /// and parameters. Their values are written alongside the object's normal properties.
        /// </summary>
        public static IEnumerable<PropertyInfo> EnumIndexersOf(object value) =>
            IndexersOf(value).Where(p => p.CanRead && p.GetIndexParameters()[0].ParameterType.IsEnum)
                             .GroupBy(p => p.Name).Select(g => g.First());

        public static List<KeyValuePair<string, object>> EnumIndexedValues(object target, PropertyInfo indexer)
        {
            var entries = new List<KeyValuePair<string, object>>();
            foreach (object key in Enum.GetValues(indexer.GetIndexParameters()[0].ParameterType))
            {
                if (TryIndex(target, indexer, key, out object item))
                {
                    entries.Add(new KeyValuePair<string, object>(key.ToString(), item));
                }
            }
            return entries;
        }

        static bool TryIndex(object collection, PropertyInfo indexer, object key, out object item)
        {
            try
            {
                item = indexer.GetValue(collection, new[] { key });
                return item != null;
            }
            catch
            {
                item = null;
                return false;
            }
        }

        /// <summary>Key/value entries of a RAS PropertyBag (PropertyIDs plus a string indexer).</summary>
        public static IEnumerable<KeyValuePair<string, object>> BagEntries(object bag)
        {
            object ids;
            if (bag == null || !TryGet(bag, "PropertyIDs", out ids))
            {
                yield break;
            }
            foreach (object id in Items(ids))
            {
                object value;
                try
                {
                    value = Invoke(bag, "get_Item", id);
                }
                catch (Exception ex)
                {
                    value = "$error: " + ObjectDumper.Describe(ex);
                }
                yield return new KeyValuePair<string, object>(Convert.ToString(id, CultureInfo.InvariantCulture), value);
            }
        }

        public static bool IsPropertyBag(object value) => IsCom(value) && PropertiesOf(value).Any(p => p.Name == "PropertyIDs");

        /// <summary>A RAS ByteArray (picture data and similar) as plain bytes, so it is written as binary data.</summary>
        public static object UnwrapByteArray(object value)
        {
            if (IsCom(value) && PropertiesOf(value).Any(p => p.Name == "ByteArray" && p.PropertyType == typeof(byte[])))
            {
                return TryGet(value, "ByteArray", out object bytes) ? bytes : null;
            }
            return value;
        }

        /// <summary>Positional indexer: "Item", or RAS "InternalItem" (ISCRConditionFormulas and similar).</summary>
        static PropertyInfo IndexerOf(object value) =>
            IndexersOf(value)
                .Where(p =>
                {
                    Type key = p.GetIndexParameters()[0].ParameterType;
                    return (p.Name == "Item" || p.Name == "InternalItem") && key != typeof(string) && !key.IsEnum;
                })
                .OrderBy(p => p.Name == "Item" ? 0 : 1)
                .FirstOrDefault();

        /// <summary>
        /// Single-parameter indexed properties. RAS names them variously: Item, InternalItem, and the typed
        /// Formula[Cr...ConditionFormulaTypeEnum] of each condition-formula collection.
        /// </summary>
        static IEnumerable<PropertyInfo> IndexersOf(object value)
        {
            IEnumerable<Type> types = IsCom(value) ? ComInterfacesOf(value).SelectMany(WithBaseInterfaces) : new[] { value.GetType() };
            return types
                .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                .Where(p => p.GetIndexParameters().Length == 1);
        }

        static PropertyInfo[] PropertiesOfType(Type type)
        {
            lock (Gate)
            {
                if (PropertiesByType.TryGetValue(type, out PropertyInfo[] cached))
                {
                    return cached;
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                var result = new List<PropertyInfo>();
                IEnumerable<Type> declaringTypes = type.IsInterface ? WithBaseInterfaces(type) : new[] { type };
                foreach (Type declaring in declaringTypes)
                {
                    foreach (PropertyInfo property in declaring.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                 .OrderBy(p => p.MetadataToken))
                    {
                        if (property.CanRead && property.GetIndexParameters().Length == 0 && seen.Add(property.Name))
                        {
                            result.Add(property);
                        }
                    }
                }

                PropertiesByType[type] = result.ToArray();
                return PropertiesByType[type];
            }
        }

        static IEnumerable<Type> WithBaseInterfaces(Type iface) => new[] { iface }.Concat(iface.GetInterfaces());

        static bool IsCrystalType(Type type) =>
            type.FullName != null && type.FullName.StartsWith("CrystalDecisions.", StringComparison.Ordinal);

        static Type[] AllComInterfaces()
        {
            lock (Gate)
            {
                Assembly[] crystal = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name.StartsWith("CrystalDecisions.", StringComparison.Ordinal))
                    .ToArray();
                if (crystal.Length != _crystalAssemblyCount)
                {
                    _crystalAssemblyCount = crystal.Length;
                    _comInterfaces = crystal
                        .SelectMany(SafeExportedTypes)
                        .Where(t => t.IsInterface && t.IsImport)
                        .ToArray();
                }
                return _comInterfaces;
            }
        }

        static IEnumerable<Type> SafeExportedTypes(Assembly assembly)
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
