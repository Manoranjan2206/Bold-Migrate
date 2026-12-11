using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    internal sealed partial class ItemMapper
    {
        /// <summary>
        /// Crystal draws a barcode as an ordinary field or text object in a barcode font, so the object is mapped as
        /// a textbox first and every one of its properties is recorded in the ledger as usual. This then replaces
        /// that textbox with a Bold Reports barcode item when the object turns out to be a barcode, keeping its
        /// position, value and visibility. Returns <paramref name="mapped"/> unchanged when it is not one.
        /// </summary>
        XElement BarcodeOrOriginal(CNode item, SectionSlot slot, XElement mapped)
        {
            if (mapped == null || mapped.Name != R.Ns + "Textbox")
            {
                return mapped;
            }

            string font = item.Peek("FontColor/Font/Name");
            string source = item.Peek("DataSource") ?? item.Peek("DataSourceName");
            string formulaBody = FormulaBodyOf(source);
            BarcodeKind kind = Barcodes.Detect(font, item.Name, source, formulaBody);
            if (kind == null)
            {
                return mapped;
            }

            string value = ValueOf(mapped);

            // The IDAutomation Native Barcode Generator returns a string that only draws as bars in its own font.
            // Bold Reports encodes the value itself, so the generator's argument is what must be encoded; passing its
            // output would encode an already-encoded string.
            string unwrapped = Barcodes.UnwrapGeneratorCall(value, IsGeneratorFunction);
            bool viaGenerator = unwrapped != null;
            string encode;
            if (unwrapped == null
                && Barcodes.TryReadGeneratorCall(value, IsGeneratorFunction, out string generator, out List<string> callArguments))
            {
                // More than one argument: the converter handed the formula the Crystal fields its body reads, so the
                // value to encode is whatever the body makes of them. The generator's own source says what that is.
                unwrapped = Barcodes.ReadEncodedValue(_ctx.Context?.CodeFunctionSource(generator), callArguments);
                viaGenerator = unwrapped != null;
            }

            if (unwrapped == null && Barcodes.IsGeneratorCall(value, IsGeneratorFunction))
            {
                // The generator's own value cannot be recovered: what the item shows is the encoded string its font
                // draws as bars, and encoding that again would put the wrong data in the barcode. The textbox keeps
                // the value the report produced, and the ledger says the barcode itself did not carry over.
                RecordBarcode(item, MapStatus.Approximated, "Textbox",
                    "a " + kind.BarcodeType + " barcode (" + kind.Evidence +
                    ") whose encoded value cannot be read back from its generator formula: left as text");
                return mapped;
            }
            // CustomProperty/Value is an expression only when it starts with "=", and unwrapping drops the one the
            // textbox value carried.


            encode = unwrapped == null ? value
                : unwrapped.StartsWith("=", StringComparison.Ordinal) ? unwrapped : "=" + unwrapped;

            if (IsEmptyValue(encode))
            {
                // Nothing to encode, because the value or the generator's argument did not translate. A barcode item
                // with no value draws an error where the textbox at least keeps the report loadable and shows why.
                RecordBarcode(item, MapStatus.Approximated, "Textbox",
                    "a " + kind.BarcodeType + " barcode (" + kind.Evidence + ") whose value did not translate: left as text");
                return mapped;
            }

            // The textbox is replaced, not kept, so the barcode takes over its name. The design comparison matches
            // Crystal objects to RDL items by name, and a fresh name would read as the object having gone missing.
            var barcode = R.E("CustomReportItem", new XAttribute("Name", (string)mapped.Attribute("Name") ?? item.Name),
                R.E("Type", kind.ItemType),
                R.E("CustomProperties",
                    Property("BarcodeValue", encode),
                    Property("BarcodeType", kind.BarcodeType),
                    Property("DisplayBarcodeText", "false")));

            // Position comes from the textbox so the barcode sits exactly where Crystal drew the text.
            foreach (string name in new[] { "Top", "Left", "Height", "Width", "ZIndex" })
            {
                XElement placed = mapped.Element(R.Ns + name);
                if (placed != null)
                {
                    barcode.Add(new XElement(placed));
                }
            }

            XElement visibility = mapped.Element(R.Ns + "Visibility");
            if (visibility != null)
            {
                barcode.Add(new XElement(visibility));
            }

            XElement toolTip = mapped.Element(R.Ns + "ToolTip");
            if (toolTip != null)
            {
                barcode.Add(new XElement(toolTip));
            }

            // Only the box styling carries over. The font was the barcode's encoding, not its appearance, and a
            // barcode item draws its own bars.
            XElement style = mapped.Element(R.Ns + "Style");
            if (style != null)
            {
                var carried = R.E("Style", style.Elements()
                    .Where(e => e.Name == R.Ns + "Border" || e.Name == R.Ns + "BackgroundColor"
                             || e.Name.LocalName.EndsWith("Border", StringComparison.Ordinal))
                    .Select(e => new XElement(e)));
                if (carried.HasElements)
                {
                    barcode.Add(carried);
                }
            }

            string how = viaGenerator
                ? "the value encoded by " + kind.Evidence + " is encoded by the barcode item instead"
                : "drawn by the barcode item instead of " + kind.Evidence;
            RecordBarcode(item, MapStatus.Mapped, "CustomReportItem (" + kind.ItemType + ", " + kind.BarcodeType + ")", how);
            return barcode;
        }

        /// <summary>
        /// Records what became of a barcode. Crystal has no barcode object, so there is no property of its own to
        /// record this against: the decision is restated on the values the mapping has already written for the
        /// textbox it built first, which is where a reader of the ledger would look for it.
        /// </summary>
        static void RecordBarcode(CNode item, MapStatus status, string target, string note)
        {
            if (item.Restate("Kind", status, target, note) == null)
            {
                item.Record("Kind", status, target, note);
            }
            // The value moved with the item, so where it went is no longer what the textbox mapping recorded.
            item.Restate("DataSource", status, target, note);
            item.Restate("DataSourceName", status, target, note);
        }

        /// <summary>True when an expression carries no value to encode, however it was written.</summary>
        static bool IsEmptyValue(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return true;
            }

            string body = expression.TrimStart('=').Trim();
            return body.Length == 0
                || string.Equals(body, "Nothing", StringComparison.OrdinalIgnoreCase)
                || body == "\"\""
                || expression == VisibleFormulaMarkerValue;
        }

        static XElement Property(string name, string value) =>
            R.E("CustomProperty", R.E("Name", name), R.E("Value", value));

        /// <summary>The textbox's single value expression, or null when it has none.</summary>
        static string ValueOf(XElement textbox) =>
            textbox.Descendants(R.Ns + "TextRun").Select(run => run.Element(R.Ns + "Value")?.Value).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        /// <summary>The Crystal source of the formula a data source like <c>{@NAME}</c> refers to.</summary>
        string FormulaBodyOf(string dataSource)
        {
            if (string.IsNullOrWhiteSpace(dataSource))
            {
                return null;
            }

            string name = dataSource.Trim();
            if (name.StartsWith("{@", StringComparison.Ordinal) && name.EndsWith("}", StringComparison.Ordinal))
            {
                name = name.Substring(2, name.Length - 3);
            }
            return _ctx.Context?.GetFormulaText(name);
        }

        /// <summary>True when the generated function named is the IDAutomation Native Barcode Generator.</summary>
        bool IsGeneratorFunction(string generatedName)
        {
            const string prefix = "Formula_";
            if (generatedName == null || !generatedName.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            string body = _ctx.Context?.GetFormulaText(generatedName.Substring(prefix.Length));
            return body != null && Barcodes.Detect(null, null, null, body) != null;
        }
    }
}
