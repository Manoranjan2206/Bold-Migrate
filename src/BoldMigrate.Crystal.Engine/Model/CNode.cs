using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace BoldReports.Convertor.CrystalReportToSSRS.Model
{
    /// <summary>
    /// One object of the extraction XML (a report, item, section, table, parameter...). Paths are '/'-separated keys:
    /// <c>FontColor/Font/Name</c> walks <c>Object key="FontColor"</c> &gt; <c>Object key="Font"</c> &gt; <c>Value key="Name"</c>.
    /// Reading with Take/Approx/None records the decision in the <see cref="Ledger"/>.
    /// </summary>
    internal sealed class CNode
    {
        readonly Ledger _ledger;

        public CNode(XElement element, Ledger ledger)
        {
            Element = element ?? throw new ArgumentNullException(nameof(element));
            _ledger = ledger;
        }

        public XElement Element { get; }

        public Ledger Ledger => _ledger;

        public string Name => (string)Element.Attribute("name") ?? Peek("Name");

        public string Kind => (string)Element.Attribute("kind") ?? Peek("Kind");

        /// <summary>The text of this node when it is a value (an item of a list of values).</summary>
        public string Text => Element.HasElements ? null : Element.Value;

        public XElement Find(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return Element;
            }
            XElement current = Element;
            foreach (string segment in path.Split('/'))
            {
                current = current.Elements().FirstOrDefault(e => (string)e.Attribute("key") == segment)
                          ?? current.Elements().FirstOrDefault(e => (string)e.Attribute("key") == null && e.Name.LocalName == segment);
                if (current == null)
                {
                    return null;
                }
            }
            return current;
        }

        public bool Has(string path) => Find(path) != null;

        /// <summary>Reads a value without recording anything.</summary>
        public string Peek(string path)
        {
            XElement e = Find(path);
            return e == null || e.HasElements ? null : e.Value;
        }

        public bool PeekBool(string path, bool fallback = false) =>
            bool.TryParse(Peek(path), out bool b) ? b : fallback;

        public double? PeekNumber(string path) =>
            double.TryParse(Peek(path), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;

        public string Take(string path, string target, string note = null) => Record(path, MapStatus.Mapped, target, note);

        public bool TakeBool(string path, string target, bool fallback = false, string note = null) =>
            bool.TryParse(Take(path, target, note), out bool b) ? b : fallback;

        public double? TakeNumber(string path, string target, string note = null) =>
            double.TryParse(Take(path, target, note), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;

        public string Approx(string path, string target, string note) => Record(path, MapStatus.Approximated, target, note);

        public string None(string path, string reason) => Record(path, MapStatus.NoEquivalent, null, reason);

        public string NotApplicable(string path, string reason) => Record(path, MapStatus.NotApplicable, null, reason);

        /// <summary>Records a decision for one value, or for every value under an object/list.</summary>
        public string Record(string path, MapStatus status, string target, string note)
        {
            XElement e = Find(path);
            if (e == null)
            {
                return null;
            }
            _ledger?.SetAll(e, status, target, note);
            return e.HasElements ? null : e.Value;
        }

        /// <summary>
        /// Records a decision that supersedes one already made for a single value. A ledger value otherwise keeps the
        /// status it is first recorded with, which is what makes the ledger trustworthy; this is for the few places
        /// where the mapping legitimately decides again, such as a textbox that is built and then replaced by a
        /// barcode item. Returns null when the value is not there to restate.
        /// </summary>
        public string Restate(string path, MapStatus status, string target, string note)
        {
            XElement e = Find(path);
            if (e == null || e.HasElements)
            {
                return null;
            }
            _ledger?.Set(e, status, target, note, overwrite: true);
            return e.Value;
        }

        /// <summary>Records a decision for every value under this node that has none yet.</summary>
        public void Rest(MapStatus status, string target, string note) => _ledger?.SetAll(Element, status, target, note);

        public CNode Obj(string path)
        {
            XElement e = Find(path);
            return e == null || !e.HasElements ? null : new CNode(e, _ledger);
        }

        /// <summary>The entries of a list: objects (Item) or values.</summary>
        public IEnumerable<CNode> Items(string path)
        {
            XElement list = Find(path);
            return list == null ? Enumerable.Empty<CNode>() : list.Elements().Select(e => new CNode(e, _ledger));
        }

        /// <summary>Child elements by tag (ReportItem, Section, Table, Parameter...).</summary>
        public IEnumerable<CNode> Children(string tag) => Element.Elements(tag).Select(e => new CNode(e, _ledger));

        /// <summary>The child element <paramref name="tag"/>/<paramref name="childTag"/> entries, for top-level lists.</summary>
        public IEnumerable<CNode> ListOf(string tag, string childTag) =>
            Element.Elements(tag).Elements(childTag).Select(e => new CNode(e, _ledger));

        /// <summary>A plain-text child element (RecordSelectionFormula and similar).</summary>
        public string TextElement(string tag) => Element.Element(tag)?.Value;

        public void RecordText(string tag, MapStatus status, string target, string note) =>
            _ledger?.SetAll(Element.Element(tag), status, target, note);

        /// <summary>Records a decision for every child key of an object not decided yet.</summary>
        public void RecordObject(string path, MapStatus status, string target, string note)
        {
            XElement e = Find(path);
            if (e != null)
            {
                _ledger?.SetAll(e, status, target, note);
            }
        }

        public override string ToString() => Element.Name.LocalName + " " + Name;
    }
}
