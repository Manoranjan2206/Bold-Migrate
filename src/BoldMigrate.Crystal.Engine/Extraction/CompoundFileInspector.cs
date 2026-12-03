using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenMcdf;

namespace BoldReports.Convertor.CrystalReportToSSRS.Extraction
{
    /// <summary>
    /// An .rpt file is an OLE compound document. This lists its storages and streams and decodes the
    /// standard summary property sets ([MS-OLEPS]). It needs no Crystal Reports runtime.
    /// </summary>
    internal static class CompoundFileInspector
    {
        static readonly Dictionary<uint, string> SummaryPropertyNames = new Dictionary<uint, string>
        {
            [1] = "CodePage", [2] = "Title", [3] = "Subject", [4] = "Author", [5] = "Keywords", [6] = "Comments",
            [7] = "Template", [8] = "LastAuthor", [9] = "RevisionNumber", [10] = "TotalEditingTime",
            [11] = "LastPrinted", [12] = "CreateTime", [13] = "LastSaveTime", [14] = "PageCount",
            [15] = "WordCount", [16] = "CharCount", [17] = "Thumbnail", [18] = "ApplicationName", [19] = "Security",
        };

        static readonly Dictionary<uint, string> DocumentSummaryPropertyNames = new Dictionary<uint, string>
        {
            [1] = "CodePage", [2] = "Category", [3] = "PresentationFormat", [14] = "Manager", [15] = "Company",
        };

        /// <summary>
        /// Writes the container inventory. Embedded OLE object streams ("Embedding n/CONTENTS": pictures and
        /// other inserted objects, which the runtime does not expose) are saved to <paramref name="assetDirectory"/>,
        /// one file per distinct content, and reported to <paramref name="limitations"/>.
        /// </summary>
        public static void Write(Utf8JsonWriter writer, string path, string assetDirectory, LimitationScanner limitations)
        {
            writer.WriteStartObject();
            try
            {
                using (RootStorage root = RootStorage.OpenRead(path))
                {
                    writer.WriteString("rootClsid", root.EntryInfo.CLSID.ToString());
                    writer.WritePropertyName("entries");
                    writer.WriteStartArray();
                    WriteStorage(writer, root, "", new EmbeddedObjectSaver(assetDirectory, limitations));
                    writer.WriteEndArray();

                    WriteProperties(writer, root, "\u0005SummaryInformation", "summaryInformation", SummaryPropertyNames);
                    WriteProperties(writer, root, "\u0005DocumentSummaryInformation", "documentSummaryInformation", DocumentSummaryPropertyNames);
                }
            }
            catch (Exception ex)
            {
                writer.WriteString("$error", ObjectDumper.Describe(ex));
            }
            writer.WriteEndObject();
        }

        static void WriteStorage(Utf8JsonWriter writer, Storage storage, string prefix, EmbeddedObjectSaver saver)
        {
            foreach (EntryInfo entry in storage.EnumerateEntries())
            {
                string name = prefix + "/" + Printable(entry.Name);
                writer.WriteStartObject();
                writer.WriteString("path", name);
                writer.WriteString("kind", entry.Type.ToString());
                if (entry.Type == EntryType.Stream)
                {
                    byte[] data = ReadStream(storage, entry.Name);
                    string sha256 = Sha256(data);
                    writer.WriteNumber("size", data.Length);
                    writer.WriteString("sha256", sha256);
                    if (IsEmbeddedObject(prefix, entry.Name))
                    {
                        writer.WriteString("format", ObjectDumper.FormatOf(data));
                        string saved = saver.Save(name, data, sha256);
                        if (saved != null)
                        {
                            writer.WriteString("savedAs", saved);
                        }
                    }
                }
                writer.WriteEndObject();

                if (entry.Type == EntryType.Storage)
                {
                    WriteStorage(writer, storage.OpenStorage(entry.Name), name, saver);
                }
            }
        }

        static bool IsEmbeddedObject(string storagePath, string streamName) =>
            storagePath.Substring(storagePath.LastIndexOf('/') + 1).StartsWith("Embedding", StringComparison.Ordinal) &&
            (streamName == "CONTENTS" || streamName == "\u0001Ole10Native" || streamName == "Package");

        sealed class EmbeddedObjectSaver
        {
            readonly string _directory;
            readonly LimitationScanner _limitations;
            readonly Dictionary<string, string> _savedBySha = new Dictionary<string, string>(StringComparer.Ordinal);

            public EmbeddedObjectSaver(string directory, LimitationScanner limitations)
            {
                _directory = directory;
                _limitations = limitations;
            }

            public string Save(string containerPath, byte[] data, string sha256)
            {
                if (_directory == null || data.Length == 0)
                {
                    return null;
                }
                if (!_savedBySha.TryGetValue(sha256, out string relative))
                {
                    Directory.CreateDirectory(_directory);
                    string file = $"embedded_{sha256.Substring(0, 12)}{ObjectDumper.ExtensionOf(data)}";
                    File.WriteAllBytes(Path.Combine(_directory, file), data);
                    relative = Path.GetFileName(_directory) + "/" + file;
                    _savedBySha[sha256] = relative;
                }
                _limitations?.Observe("(container)", "Container", containerPath, "Container", "CONTENTS",
                                      $"<{data.Length} bytes> {ObjectDumper.AssetMarker}{relative}");
                return relative;
            }
        }

        static void WriteProperties(Utf8JsonWriter writer, Storage root, string streamName, string jsonName, Dictionary<uint, string> names)
        {
            if (!root.ContainsEntry(streamName))
            {
                return;
            }

            writer.WritePropertyName(jsonName);
            writer.WriteStartObject();
            try
            {
                foreach (KeyValuePair<uint, object> property in ReadPropertySet(ReadStream(root, streamName)))
                {
                    string key = names.TryGetValue(property.Key, out string known) ? known : "Property" + property.Key;
                    writer.WriteString(key, Convert.ToString(property.Value, CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex)
            {
                writer.WriteString("$error", ObjectDumper.Describe(ex));
            }
            writer.WriteEndObject();
        }

        /// <summary>Reads the first section of a property set stream; unsupported value types are reported by type.</summary>
        static IEnumerable<KeyValuePair<uint, object>> ReadPropertySet(byte[] data)
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            reader.BaseStream.Position = 24;            // byte order, version, system id, CLSID
            if (reader.ReadUInt32() == 0)               // number of sections
            {
                yield break;
            }
            reader.BaseStream.Position += 16;           // FMTID of the first section
            long section = reader.ReadUInt32();

            reader.BaseStream.Position = section + 4;   // skip section size
            uint count = reader.ReadUInt32();
            var offsets = new List<KeyValuePair<uint, uint>>();
            for (int i = 0; i < count; i++)
            {
                offsets.Add(new KeyValuePair<uint, uint>(reader.ReadUInt32(), reader.ReadUInt32()));
            }

            Encoding ansi = Encoding.Default;
            foreach (KeyValuePair<uint, uint> entry in offsets)
            {
                if (entry.Key == 0)
                {
                    continue;   // property name dictionary, not a value
                }
                reader.BaseStream.Position = section + entry.Value;
                ushort type = reader.ReadUInt16();
                reader.ReadUInt16();
                object value;
                switch (type)
                {
                    case 2: value = reader.ReadInt16(); break;                                   // VT_I2
                    case 3: value = reader.ReadInt32(); break;                                   // VT_I4
                    case 11: value = reader.ReadInt16() != 0; break;                             // VT_BOOL
                    case 30: value = ansi.GetString(reader.ReadBytes(reader.ReadInt32())).TrimEnd('\0'); break; // VT_LPSTR
                    case 31: value = Encoding.Unicode.GetString(reader.ReadBytes(reader.ReadInt32() * 2)).TrimEnd('\0'); break; // VT_LPWSTR
                    case 64: value = FileTime(reader.ReadInt64(), entry.Key == 10); break;      // VT_FILETIME
                    case 71: value = $"<clipboard data, {reader.ReadInt32()} bytes>"; break;   // VT_CF (preview thumbnail)
                    default: value = $"<VT type {type}>"; break;
                }
                if (entry.Key == 1 && value is short codePage)
                {
                    ansi = SafeEncoding(codePage & 0xFFFF);
                }
                yield return new KeyValuePair<uint, object>(entry.Key, value);
            }
        }

        static object FileTime(long value, bool isDuration)
        {
            if (isDuration)
            {
                return TimeSpan.FromTicks(value);
            }
            return value <= 0 ? (object)"" : DateTime.FromFileTimeUtc(value).ToString("o");
        }

        static Encoding SafeEncoding(int codePage)
        {
            try
            {
                return Encoding.GetEncoding(codePage);
            }
            catch
            {
                return Encoding.Default;
            }
        }

        static byte[] ReadStream(Storage storage, string name)
        {
            using (CfbStream stream = storage.OpenStream(name))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        static string Printable(string name)
        {
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (char.IsControl(chars[i]))
                {
                    chars[i] = '?';
                }
            }
            return new string(chars);
        }

        public static string Sha256(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
