using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using BoldReports.Convertor.CrystalReportToSSRS.Model;
using BoldReports.Convertor.CrystalReportToSSRS.Rdl;

namespace BoldReports.Convertor.CrystalReportToSSRS.Mapping
{
    /// <summary>How a field's value is shown: an RDL Format code and, where RDL has no format code for a Crystal option, a
    /// transform of the value expression.</summary>
    internal sealed class ValueFormat
    {
        public string Format;

        /// <summary>Wraps the value expression body (without '='); null when the value is shown as it is.</summary>
        public Func<string, string> Wrap;

        public bool HideDuplicates;

        /// <summary>RDL Calendar for a non-Gregorian Crystal date format, or null.</summary>
        public string Calendar;

        /// <summary>A culture whose separators match Crystal's custom thousand/decimal symbols, or null.</summary>
        public string Language;

        public bool Html;

        /// <summary>True when the field may show one line only (Crystal "maximum 1 line"): the textbox must not grow.</summary>
        public bool SingleLine;

        /// <summary>
        /// A fixed currency symbol (Crystal draws it at the field's left or right edge, apart from the number): the
        /// format leaves it out and the field gets a second textbox holding only the symbol.
        /// </summary>
        public string FixedSymbol;

        public bool FixedSymbolTrailing;

        /// <summary>
        /// Wraps a literal value (as a quoted VB string) when even fixed text must go through a conversion (RTF text);
        /// null when literal text is shown as it is.
        /// </summary>
        public Func<string, string> LiteralWrap;

        public void AddWrap(Func<string, string> next)
        {
            Func<string, string> previous = Wrap;
            Wrap = previous == null ? next : v => next(previous(v));
        }

        public string Apply(string expression)
        {
            if (LiteralWrap != null && expression != null && !R.IsExpression(expression))
            {
                return "=" + LiteralWrap(R.Quote(expression));
            }
            if (Wrap == null || expression == null || !R.IsExpression(expression))
            {
                return expression;
            }
            return "=" + Wrap(R.Body(expression));
        }
    }

    /// <summary>Crystal FieldFormat (numeric, date, time, date-time, boolean, string, common) → RDL.</summary>
    internal static class FormatMapper
    {
        const string Target = "Textbox/TextRun/Style/Format";

        [ThreadStatic]
        static bool CanGrow;

        /// <summary>
        /// Maps the format at <paramref name="path"/> of <paramref name="owner"/>. <paramref name="context"/> is the
        /// conversion's formula context: RTF text needs it to add its report-code converter (without it RTF text stays
        /// plain text).
        /// </summary>
        public static ValueFormat Map(CNode owner, string path, FormulaType type, FormulaContext context = null)
        {
            CanGrow = owner.PeekBool("Format/EnableCanGrow");
            var result = new ValueFormat();
            CNode format = owner.Obj(path);
            if (format == null)
            {
                return result;
            }

            // Common
            result.HideDuplicates = format.TakeBool("CommonFormat/EnableSuppressIfDuplicated", "Textbox/HideDuplicates");
            format.Take("CommonFormat/EnableSystemDefault", Target, "the format values below are what Crystal shows; they are written as an explicit format");

            switch (type)
            {
                case FormulaType.Number:
                    MapNumber(format, result);
                    break;
                case FormulaType.Date:
                    result.Format = NoBreak(DateFormat(format, includeTime: false, includeDate: true));
                    result.Calendar = Calendar(format.Peek("DateFormat/CalendarType"));
                    break;
                case FormulaType.Time:
                    result.Format = NoBreak(DateFormat(format, includeTime: true, includeDate: false));
                    break;
                case FormulaType.DateTime:
                    result.Format = NoBreak(DateTimeFormat(format));
                    result.Calendar = Calendar(format.Peek("DateFormat/CalendarType"));
                    break;
                case FormulaType.Boolean:
                    MapBoolean(format, result);
                    break;
            }

            MapString(format, result, type, context);

            // Formats for the other value types do not apply to this field. Condition formulas are handled by the caller.
            foreach (System.Xml.Linq.XElement leaf in format.Element.Descendants()
                         .Where(e => !e.HasElements && !e.Ancestors().Any(a => (string)a.Attribute("key") == "ConditionFormulas")))
            {
                format.Ledger?.Set(leaf, MapStatus.NotApplicable, null, "format for a value type this field does not have");
            }
            return result;
        }

        static void MapNumber(CNode format, ValueFormat result)
        {
            int decimals = (int)(format.TakeNumber("NumericFormat/NDecimalPlaces", Target) ?? 0);
            bool thousands = format.TakeBool("NumericFormat/ThousandsSeparator", Target);
            bool leadZero = format.TakeBool("NumericFormat/EnableUseLeadZero", Target, true);
            string thousandSymbol = format.Peek("NumericFormat/ThousandSymbol") ?? ",";
            string decimalSymbol = format.Peek("NumericFormat/DecimalSymbol") ?? ".";
            bool customSymbols = thousandSymbol != "," || decimalSymbol != ".";
            if (customSymbols)
            {
                result.Language = SeparatorCulture(thousandSymbol, decimalSymbol);
                if (result.Language != null)
                {
                    format.Take("NumericFormat/ThousandSymbol", "TextRun/Style/Language", result.Language + " uses these separators");
                    format.Take("NumericFormat/DecimalSymbol", "TextRun/Style/Language", result.Language + " uses these separators");
                }
                else
                {
                    format.Approx("NumericFormat/ThousandSymbol", "TextRun/Style/Language", "no culture uses these separators; RDL takes them from the report language");
                    format.Approx("NumericFormat/DecimalSymbol", "TextRun/Style/Language", "no culture uses these separators; RDL takes them from the report language");
                }
            }
            else
            {
                format.Take("NumericFormat/ThousandSymbol", Target);
                format.Take("NumericFormat/DecimalSymbol", Target);
            }

            string integer = thousands ? (leadZero || decimals == 0 ? "#,##0" : "#,###") : (leadZero || decimals == 0 ? "0" : "#");
            string number = integer + (decimals > 0 ? "." + new string('0', decimals) : string.Empty);

            string currencyFormat = format.Take("NumericFormat/CurrencySymbolFormat", Target) ?? string.Empty;
            string symbol = format.Peek("NumericFormat/CurrencySymbol") ?? "$";
            string position = format.Peek("NumericFormat/CurrencyPosition") ?? string.Empty;
            bool hasCurrency = currencyFormat.EndsWith("FixedSymbol", StringComparison.Ordinal) || currencyFormat.EndsWith("FloatingSymbol", StringComparison.Ordinal);
            bool fixedSymbol = hasCurrency && currencyFormat.EndsWith("FixedSymbol", StringComparison.Ordinal);
            if (fixedSymbol)
            {
                // The symbol is drawn at the field's edge by a second textbox; the number format has no symbol.
                result.FixedSymbol = symbol;
                result.FixedSymbolTrailing = position.IndexOf("Trailing", StringComparison.Ordinal) >= 0;
                format.Take("NumericFormat/CurrencySymbol", "Textbox (the symbol, at the field's edge)");
                format.Take("NumericFormat/CurrencyPosition", "Textbox (the symbol, at the field's edge)");
                format.Ledger?.Set(format.Find("NumericFormat/CurrencySymbolFormat"), MapStatus.Mapped, "Textbox (the symbol, at the field's edge)",
                    "a fixed symbol: a second textbox shows it at the field's " + (result.FixedSymbolTrailing ? "right" : "left") + " edge", overwrite: true);
                hasCurrency = false;
            }
            else if (hasCurrency)
            {
                format.Take("NumericFormat/CurrencySymbol", Target);
                format.Take("NumericFormat/CurrencyPosition", Target);
            }
            else if (!fixedSymbol)
            {
                format.Take("NumericFormat/CurrencySymbol", Target, "no currency symbol shown");
                format.Take("NumericFormat/CurrencyPosition", Target, "no currency symbol shown");
            }
            format.NotApplicable("NumericFormat/OneCurrencySymbolPerPage", "Crystal page-level printing option");

            bool trailingCurrency = position.IndexOf("Trailing", StringComparison.Ordinal) >= 0;
            bool outsideNegative = position.IndexOf("OutsideNegative", StringComparison.Ordinal) >= 0;
            string cur = hasCurrency ? "\"" + symbol.Replace("\"", "") + "\"" : string.Empty;
            string positive = trailingCurrency ? number + cur : cur + number;

            string negativeType = format.Take("NumericFormat/NegativeFormat", Target) ?? "crNegativeTypeLeadingMinus";
            string negative;
            string Wrap(string open, string close) =>
                hasCurrency && outsideNegative
                    ? (trailingCurrency ? open + number + close + cur : cur + open + number + close)
                    : open + positive + close;
            switch (negativeType.Replace("crNegativeType", string.Empty))
            {
                case "NotNegative":
                    negative = positive;
                    break;
                case "TrailingMinus":
                    negative = Wrap(string.Empty, "-");
                    break;
                case "Bracketed":
                    negative = Wrap("(", ")");
                    break;
                default:
                    negative = Wrap("-", string.Empty);
                    break;
            }
            result.Format = positive + ";" + negative;

            if (format.TakeBool("NumericFormat/DisplayReverseSign", "Textbox/TextRun/Value", note: "value negated"))
            {
                result.AddWrap(v => "-(" + v + ")");
            }

            // Crystal rounds the displayed value; a rounding coarser than the decimals shown changes the value.
            int? roundDigits = RoundingDigits(format.Take("NumericFormat/RoundingFormat", "Textbox/TextRun/Value"));
            if (roundDigits.HasValue && roundDigits.Value < decimals)
            {
                int digits = roundDigits.Value;
                result.AddWrap(v => digits >= 0
                    ? "Round(CDbl(" + v + "), " + digits.ToString(CultureInfo.InvariantCulture) + ", MidpointRounding.AwayFromZero)"
                    : "Math.Round(CDbl(" + v + ") / 1E" + (-digits).ToString(CultureInfo.InvariantCulture) + ", MidpointRounding.AwayFromZero) * 1E" + (-digits).ToString(CultureInfo.InvariantCulture));
            }

            string zero = format.Take("NumericFormat/ZeroValueString", "Textbox/TextRun/Value");
            if (format.TakeBool("NumericFormat/EnableSuppressIfZero", "Textbox/TextRun/Value", note: "zero shown as blank"))
            {
                result.AddWrap(v => "IIf(CDbl(" + v + ") = 0, Nothing, " + v + ")");
            }
            else if (zero != null && zero != "<Default Format>")
            {
                result.AddWrap(v => "IIf(CDbl(" + v + ") = 0, " + R.Quote(zero) + ", " + v + ")");
            }
        }

        static int? RoundingDigits(string rounding)
        {
            switch ((rounding ?? string.Empty).Replace("crRoundingTypeRoundTo", string.Empty))
            {
                case "TenBillionth": return 10;
                case "Billionth": return 9;
                case "HundredMillionth": return 8;
                case "TenMillionth": return 7;
                case "Millionth": return 6;
                case "HundredThousandth": return 5;
                case "TenThousandth": return 4;
                case "Thousandth": return 3;
                case "Hundredth": return 2;
                case "Tenth": return 1;
                case "Unit": return 0;
                case "Ten": return -1;
                case "Hundred": return -2;
                case "Thousand": return -3;
                case "TenThousand": return -4;
                case "HundredThousand": return -5;
                case "Million": return -6;
                default: return null;
            }
        }

        static string DateTimeFormat(CNode format)
        {
            string order = format.Take("DateTimeFormat/DateTimeOrder", Target) ?? "crDateTimeOrderDateThenTime";
            string separator = format.Take("DateTimeFormat/DateTimeSeparator", Target) ?? " ";
            bool system = format.PeekBool("CommonFormat/EnableSystemDefault");
            string dateSystem = format.Peek("DateFormat/SystemDefaultType") ?? string.Empty;
            if (system && dateSystem.EndsWith("UseShortDate", StringComparison.Ordinal) && order.EndsWith("DateThenTime", StringComparison.Ordinal))
            {
                // Crystal prints the short date, two spaces and the time with the designator attached
                // ("1/6/2024  3:35:00AM"); Bold Reports writes "G" without the designator and drops a midnight time.
                string pattern = SystemDateTimePattern();
                format.RecordObject("DateFormat", MapStatus.Mapped, Target, "system default date and time → \"" + pattern + "\"");
                format.RecordObject("TimeFormat", MapStatus.Mapped, Target, "system default date and time → \"" + pattern + "\"");
                return pattern;
            }
            switch (order.Replace("crDateTimeOrder", string.Empty))
            {
                case "DateOnly":
                    return DateFormat(format, includeTime: false, includeDate: true);
                case "TimeOnly":
                    return DateFormat(format, includeTime: true, includeDate: false);
                case "TimeThenDate":
                    return DateFormat(format, true, false) + Literal(separator) + DateFormat(format, false, true);
                default:
                    return DateFormat(format, false, true) + Literal(separator) + DateFormat(format, true, false);
            }
        }

        /// <summary>The system short date and long time as Crystal prints them together (the designator follows the seconds).</summary>
        static string SystemDateTimePattern()
        {
            DateTimeFormatInfo culture = CultureInfo.CurrentCulture.DateTimeFormat;
            string time = culture.LongTimePattern.Replace(" tt", "tt");
            return culture.ShortDatePattern + "  " + time;
        }

        /// <summary>A .NET date/time format for the date part or the time part of a Crystal format.</summary>
        static string DateFormat(CNode format, bool includeTime, bool includeDate)
        {
            if (includeDate)
            {
                string system = format.Take("DateFormat/SystemDefaultType", Target) ?? string.Empty;
                if (system.EndsWith("UseShortDate", StringComparison.Ordinal))
                {
                    format.RecordObject("DateFormat", MapStatus.Mapped, Target, "system short date → \"d\"");
                    return "d";
                }
                if (system.EndsWith("UseLongDate", StringComparison.Ordinal))
                {
                    format.RecordObject("DateFormat", MapStatus.Mapped, Target, "system long date → \"D\"");
                    return "D";
                }

                string year = Pick(format.Take("DateFormat/YearFormat", Target), ("ShortYear", "yy"), ("LongYear", "yyyy"), ("NoYear", ""));
                string month = Pick(format.Take("DateFormat/MonthFormat", Target), ("LeadingZeroNumericMonth", "MM"), ("NumericMonth", "M"),
                                    ("ShortMonth", "MMM"), ("LongMonth", "MMMM"), ("NoMonth", ""));
                string day = Pick(format.Take("DateFormat/DayFormat", Target), ("LeadingZeroNumericDay", "dd"), ("NumericDay", "d"), ("NoDay", ""));
                string first = format.Take("DateFormat/DateFirstSeparator", Target) ?? "/";
                string second = format.Take("DateFormat/DateSecondSeparator", Target) ?? "/";
                string prefix = format.Take("DateFormat/DatePrefixSeparator", Target) ?? string.Empty;
                string suffix = format.Take("DateFormat/DateSuffixSeparator", Target) ?? string.Empty;
                string order = format.Take("DateFormat/DateOrder", Target) ?? "crDateOrderMonthDayYear";
                string[] parts;
                switch (order.Replace("crDateOrder", string.Empty))
                {
                    case "YearMonthDay": parts = new[] { year, month, day }; break;
                    case "DayMonthYear": parts = new[] { day, month, year }; break;
                    default: parts = new[] { month, day, year }; break;
                }
                var date = new List<string>();
                string[] separators = { first, second };
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].Length == 0)
                    {
                        continue;
                    }
                    if (date.Count > 0)
                    {
                        date.Add(Literal(separators[Math.Min(date.Count / 2, 1)]));
                    }
                    date.Add(parts[i]);
                }
                string text = Literal(prefix) + string.Concat(date) + Literal(suffix);

                // crDayOfWeekTypeShort, crDayOfWeekTypeLong, crDayOfWeekTypeNoDayOfWeek
                string dayOfWeek = Pick(format.Take("DateFormat/DayOfWeekType", Target), ("NoDayOfWeek", ""), ("Short", "ddd"), ("Long", "dddd"),
                                        ("ShortDayOfWeek", "ddd"), ("LongDayOfWeek", "dddd"));
                if (dayOfWeek.Length > 0)
                {
                    string dowSeparator = format.Take("DateFormat/DayOfWeekSeparator", Target) ?? ", ";
                    string enclosure = format.Take("DateFormat/DayOfWeekEnclosure", Target) ?? string.Empty;
                    string open = enclosure.EndsWith("Parentheses", StringComparison.Ordinal) ? "(" : enclosure.EndsWith("Brackets", StringComparison.Ordinal) ? "[" : string.Empty;
                    string close = open == "(" ? ")" : open == "[" ? "]" : string.Empty;
                    string dow = Literal(open) + dayOfWeek + Literal(close);
                    bool trailing = (format.Take("DateFormat/DayOfWeekPosition", Target) ?? string.Empty).EndsWith("Trailing", StringComparison.Ordinal);
                    text = trailing ? text + Literal(dowSeparator) + dow : dow + Literal(dowSeparator) + text;
                }
                else
                {
                    format.Take("DateFormat/DayOfWeekPosition", Target, "no day of week shown");
                    format.Take("DateFormat/DayOfWeekSeparator", Target, "no day of week shown");
                    format.Take("DateFormat/DayOfWeekEnclosure", Target, "no day of week shown");
                }

                string era = format.Peek("DateFormat/EraType") ?? "crDateEraTypeNoEra";
                if (era.EndsWith("NoEra", StringComparison.Ordinal))
                {
                    format.Take("DateFormat/EraType", Target);
                }
                else
                {
                    format.Approx("DateFormat/EraType", Target, "era written as \" g\"");
                    text += " g";
                }
                string calendar = format.Peek("DateFormat/CalendarType") ?? "crDateCalendarTypeGregorianCalendar";
                if (calendar.EndsWith("GregorianCalendar", StringComparison.Ordinal))
                {
                    format.Take("DateFormat/CalendarType", Target);
                }
                else
                {
                    format.Take("DateFormat/CalendarType", "TextRun/Style/Calendar", Calendar(calendar));
                }
                if (!includeTime)
                {
                    return text;
                }
            }

            if (includeTime)
            {
                bool twelve = (format.Take("TimeFormat/TimeBase", Target) ?? "crTimeBase12Hour").EndsWith("12Hour", StringComparison.Ordinal);
                string hourFormat = format.Take("TimeFormat/HourFormat", Target) ?? "crHourFormatNumericHour";
                string minuteFormat = format.Take("TimeFormat/MinuteFormat", Target) ?? "crMinuteFormatNumericMinute";
                string secondFormat = format.Take("TimeFormat/SecondFormat", Target) ?? "crSecondFormatNumericSecond";
                string hm = format.Take("TimeFormat/HourMinuteSeparator", Target) ?? ":";
                string ms = format.Take("TimeFormat/MinuteSecondSeparator", Target) ?? ":";
                string ampm = format.Take("TimeFormat/AMPMFormat", Target) ?? "crAMPMFormatAfter";
                string am = format.Take("TimeFormat/AMString", Target) ?? "AM";
                string pm = format.Take("TimeFormat/PMString", Target) ?? "PM";

                // crHourFormatNumericHour (leading zero), crHourFormatNoLeadingZeroNumericHour, crHourFormatNoHour; the
                // same for minutes and seconds.
                string h = twelve ? "h" : "H";
                string hour = hourFormat.EndsWith("NoHour", StringComparison.Ordinal) ? string.Empty
                    : hourFormat.IndexOf("NoLeadingZero", StringComparison.Ordinal) >= 0 ? h : h + h;
                string minute = minuteFormat.EndsWith("NoMinute", StringComparison.Ordinal) ? string.Empty
                    : minuteFormat.IndexOf("NoLeadingZero", StringComparison.Ordinal) >= 0 ? "m" : "mm";
                string second = secondFormat.EndsWith("NoSecond", StringComparison.Ordinal) ? string.Empty
                    : secondFormat.IndexOf("NoLeadingZero", StringComparison.Ordinal) >= 0 ? "s" : "ss";
                string time = hour;
                if (minute.Length > 0)
                {
                    time += (time.Length > 0 ? Literal(hm) : string.Empty) + minute;
                }
                if (second.Length > 0)
                {
                    time += (time.Length > 0 ? Literal(ms) : string.Empty) + second;
                }
                if (twelve)
                {
                    // .NET writes the culture's AM/PM designator; Crystal's strings are usually the same words.
                    bool standard = am.Trim().Equals("AM", StringComparison.OrdinalIgnoreCase) && pm.Trim().Equals("PM", StringComparison.OrdinalIgnoreCase);
                    string space = am.StartsWith(" ", StringComparison.Ordinal) || ampm.EndsWith("Before", StringComparison.Ordinal) ? " " : string.Empty;
                    string designator = standard ? "tt" : Literal(am.Trim()) ;
                    if (!standard)
                    {
                        format.Approx("TimeFormat/AMString", Target, "custom AM/PM strings: RDL uses the report language's designators");
                        designator = "tt";
                    }
                    time = ampm.EndsWith("Before", StringComparison.Ordinal) ? designator + space + time : time + space + designator;
                }
                return time;
            }
            return string.Empty;
        }

        static void MapBoolean(CNode format, ValueFormat result)
        {
            string output = format.Take("BooleanFormat/OutputFormat", "Textbox/TextRun/Value") ?? "crBooleanOutputFormatTrueOrFalse";
            string yes, no;
            switch (output.Replace("crBooleanOutputFormat", string.Empty))
            {
                case "TOrF": yes = "T"; no = "F"; break;
                case "YesOrNo": yes = "Yes"; no = "No"; break;
                case "YOrN": yes = "Y"; no = "N"; break;
                case "OneOrZero": yes = "1"; no = "0"; break;
                default: return; // VB shows True/False
            }
            result.AddWrap(v => "IIf(IsNothing(" + v + "), Nothing, IIf(CBool(" + v + "), " + R.Quote(yes) + ", " + R.Quote(no) + "))");
        }

        static void MapString(CNode format, ValueFormat result, FormulaType type, FormulaContext context)
        {
            string textFormat = format.Peek("StringFormat/TextFormat") ?? "crTextFormatStandardText";
            bool text = type == FormulaType.Text || type == FormulaType.Unknown;
            // RTF text becomes HTML at run time (report code); a value of another type, or a mapping without a
            // conversion's context to hold the code, keeps the plain-text fallback.
            bool rtf = textFormat.EndsWith("RTFText", StringComparison.Ordinal) && text && context != null;
            bool rtfOneLine = false;
            if (textFormat.EndsWith("HTMLText", StringComparison.Ordinal))
            {
                format.Take("StringFormat/TextFormat", "Textbox/TextRun/MarkupType", "HTML");
                result.Html = true;
            }
            else if (rtf)
            {
                result.Html = true;
            }
            else if (textFormat.EndsWith("RTFText", StringComparison.Ordinal))
            {
                format.None("StringFormat/TextFormat", "RTF text: RDL renders plain text or HTML only; shown as plain text");
            }
            else
            {
                format.Take("StringFormat/TextFormat", "Textbox/TextRun/MarkupType", "None");
            }
            if (format.PeekBool("StringFormat/EnableWordWrap", true))
            {
                format.Take("StringFormat/EnableWordWrap", "Textbox", "RDL wraps text in a textbox");
            }
            else if (rtf)
            {
                // Replacing the spaces of the HTML would break its tags: the converter makes the text's spaces
                // non-breaking itself.
                rtfOneLine = true;
                format.Take("StringFormat/EnableWordWrap", "Textbox/TextRun/Value", "spaces of the RTF text made non-breaking by the report-code converter: the text stays on one line, as in Crystal");
            }
            else if (text)
            {
                // Crystal clips text that does not fit on one line; RDL wraps at spaces, so the spaces are made
                // non-breaking (the text then runs on and is cut at the textbox edge).
                result.AddWrap(v => "Replace(CStr(" + v + "), \" \", ChrW(160))");
                format.Take("StringFormat/EnableWordWrap", "Textbox/TextRun/Value", "spaces made non-breaking: the text stays on one line, as in Crystal");
            }
            else
            {
                format.Take("StringFormat/EnableWordWrap", "Textbox", "a number or date does not wrap");
            }
            if (rtf)
            {
                string function = RtfToHtmlCode.Register(context);
                string oneLine = rtfOneLine ? ", True" : string.Empty;
                Func<string, string> convert = v => "Code." + function + "(" + v + oneLine + ")";
                result.AddWrap(convert);
                result.LiteralWrap = convert;
                format.Approx("StringFormat/TextFormat", "Textbox/TextRun/MarkupType (HTML), Value = Code." + function + "(value)",
                    "RTF converted to HTML at run time: paragraphs, line breaks, tabs, bold, italic, underline, strikethrough, " +
                    "font size and colour are carried; font names, paragraph alignment, indents and spacing, tables (cells become " +
                    "tabs), pictures, list numbering and highlighting are not; \\'hh escapes are read as Windows-1252");
            }
            double spacing = format.PeekNumber("StringFormat/CharacterSpacing") ?? 0;
            if (spacing == 0)
            {
                format.Take("StringFormat/CharacterSpacing", "Textbox/TextRun/Style", "default spacing");
            }
            else
            {
                format.None("StringFormat/CharacterSpacing", "RDL has no character spacing");
            }
            double lines = format.PeekNumber("StringFormat/MaxNumberOfLines") ?? 0;
            if (lines == 0)
            {
                format.Take("StringFormat/MaxNumberOfLines", "Textbox/CanGrow", "no line limit");
            }
            else if (!CanGrow)
            {
                format.NotApplicable("StringFormat/MaxNumberOfLines", "the field cannot grow, so the line limit has no effect");
            }
            else if (lines == 1)
            {
                result.SingleLine = true;
                format.Take("StringFormat/MaxNumberOfLines", "Textbox/CanGrow (false)", "one line only: the textbox does not grow");
            }
            else
            {
                format.Approx("StringFormat/MaxNumberOfLines", "Textbox/CanGrow", "the textbox grows without the " + lines + "-line limit");
            }
            string reading = format.Peek("StringFormat/ReadingOrder") ?? string.Empty;
            format.Take("StringFormat/ReadingOrder", "Textbox/Style/Direction", reading.EndsWith("RightToLeft", StringComparison.Ordinal) ? "RTL" : "LTR");
            format.RecordObject("StringFormat/IndentAndSpacingFormat", MapStatus.Mapped, "Paragraph/Style (indents, line height)", "applied by the item mapper");
        }

        /// <summary>Crystal CrDateCalendarTypeEnum → RDL Calendar; null for the default Gregorian calendar.</summary>
        static string Calendar(string crystal)
        {
            switch ((crystal ?? string.Empty).Replace("crDateCalendarType", string.Empty))
            {
                case "GregorianUSCalendar": return "GregorianUSEnglish";
                case "JapaneseCalendar": return "Japanese";
                case "TaiwaneseCalendar": return "Taiwan";
                case "KoreanCalendar": return "Korea";
                case "HijriCalendar": return "Hijri";
                case "ThaiCalendar": return "ThaiBuddhist";
                case "HebrewCalendar": return "Hebrew";
                case "GregorianMEFrenchCalendar": return "GregorianMiddleEastFrench";
                case "GregorianArabicCalendar": return "GregorianArabic";
                case "GregorianXlitEnglishCalendar": return "GregorianTransliteratedEnglish";
                case "GregorianXlitFrenchCalendar": return "GregorianTransliteratedFrench";
                default: return null;
            }
        }

        /// <summary>A culture whose number separators are the given thousand and decimal symbols, or null.</summary>
        static string SeparatorCulture(string thousand, string decimalSymbol)
        {
            foreach (string name in new[] { "de-DE", "fr-FR", "de-CH", "it-IT", "es-ES", "pt-BR", "nl-NL", "sv-SE", "pl-PL", "ru-RU", "en-IN", "hi-IN" })
            {
                NumberFormatInfo n = CultureInfo.GetCultureInfo(name).NumberFormat;
                string group = n.NumberGroupSeparator.Replace('\u00a0', ' ').Replace('\u202f', ' ');
                if (group == thousand.Replace('\u00a0', ' ') && n.NumberDecimalSeparator == decimalSymbol)
                {
                    return name;
                }
            }
            return null;
        }

        static string Pick(string value, params (string suffix, string result)[] choices)
        {
            value = value ?? string.Empty;
            foreach ((string suffix, string result) in choices)
            {
                if (value.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return result;
                }
            }
            return choices[0].result;
        }

        /// <summary>Literal text inside a .NET format string.</summary>
        static string Literal(string text) => string.IsNullOrEmpty(text) ? string.Empty : "'" + text.Replace("'", "\\'") + "'";

        /// <summary>
        /// Crystal does not wrap a date or time in a field too narrow for it (the end is cut off); Bold Reports wraps
        /// it at a space and shows only the first line. The format's spaces become no-break spaces, so it stays on one
        /// line as in Crystal.
        /// </summary>
        static string NoBreak(string format) => format == null || format.Length <= 1 ? format : format.Replace(' ', ' ');
    }

    /// <summary>
    /// The report-code function that shows Crystal RTF text (StringFormat/TextFormat = RTF) in a text run with
    /// MarkupType HTML: it converts the RTF value to the HTML subset Bold Reports renders.
    /// </summary>
    internal static class RtfToHtmlCode
    {
        /// <summary>The function's name in the report code before it is made unique.</summary>
        internal const string Name = "RtfToHtml";

        /// <summary>Adds the function to the report code once and returns its name.</summary>
        public static string Register(FormulaContext context) => context.RegisterCodeFunction(Name, Source, null);

        /// <summary>The VB.NET source of the function (and its two private helpers) for a given name.</summary>
        internal static string Source(string name) => Template.Replace("$NAME$", name);

        const string Template =
@"    ' Crystal RTF text as the HTML a text run with MarkupType HTML shows: paragraphs, line breaks, tabs, bold,
    ' italic, underline, strikethrough, font size and colour. A value that is not RTF is shown as plain text.
    ' oneLine makes the text's spaces non-breaking (Crystal's word wrap off).
    Public Function $NAME$(ByVal value As Object, Optional ByVal oneLine As Boolean = False) As String
        If value Is Nothing OrElse IsDBNull(value) Then Return Nothing
        Dim rtf As String = CStr(value)
        Dim html As New System.Text.StringBuilder()
        If Not rtf.TrimStart().StartsWith(""{\rtf"", StringComparison.Ordinal) Then
            For Each ch As Char In rtf.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf)
                If ch = ChrW(10) Then
                    html.Append(""<br>"")
                Else
                    html.Append($NAME$_Escape(ch, oneLine))
                End If
            Next
            Return html.ToString()
        End If
        ' The formatting in force: 0 inside a destination that is not text, 1 bold, 2 italic, 3 underline,
        ' 4 strikethrough, 5 font size (half-points, 0 when not set), 6 colour index, 7 characters after \u to skip,
        ' 8 inside the colour table. Each group { } restores the formatting of its parent when it ends.
        Dim st As Integer() = New Integer() {0, 0, 0, 0, 0, 0, 0, 1, 0}
        Dim runSt As Integer() = CType(st.Clone(), Integer())
        Dim stack As New System.Collections.Generic.List(Of Integer())()
        Dim colors As New System.Collections.Generic.List(Of String)()
        ' Windows-1252 characters 128-159 (\'hh escapes).
        Dim cp1252 As Integer() = New Integer() {8364, 129, 8218, 402, 8222, 8230, 8224, 8225, 710, 8240, 352, 8249, 338, 141, 381, 143, _
            144, 8216, 8217, 8220, 8221, 8226, 8211, 8212, 732, 8482, 353, 8250, 339, 157, 382, 376}
        Dim para As New System.Text.StringBuilder()
        Dim run As New System.Text.StringBuilder()
        Dim paragraphs As Integer = 0
        Dim skip As Integer = 0
        Dim red As Integer = -1
        Dim green As Integer = -1
        Dim blue As Integer = -1
        Dim n As Integer = rtf.Length
        Dim i As Integer = 0
        While i < n
            Dim c As Char = rtf(i)
            Dim text As String = Nothing
            Dim brk As Integer = 0
            Dim skipAfter As Integer = -1
            i += 1
            If c = ""{""c Then
                stack.Add(CType(st.Clone(), Integer()))
            ElseIf c = ""}""c Then
                If stack.Count > 0 Then
                    st = stack(stack.Count - 1)
                    stack.RemoveAt(stack.Count - 1)
                End If
            ElseIf c = ChrW(13) OrElse c = ChrW(10) Then
                ' Line ends in the RTF source are not text.
            ElseIf c <> ""\""c Then
                text = c
            ElseIf i < n Then
                Dim d As Char = rtf(i)
                If (d >= ""a""c AndAlso d <= ""z""c) OrElse (d >= ""A""c AndAlso d <= ""Z""c) Then
                    ' A control word: letters, an optional signed number, an optional space.
                    Dim start As Integer = i
                    While i < n AndAlso ((rtf(i) >= ""a""c AndAlso rtf(i) <= ""z""c) OrElse (rtf(i) >= ""A""c AndAlso rtf(i) <= ""Z""c))
                        i += 1
                    End While
                    Dim word As String = rtf.Substring(start, i - start)
                    Dim sign As Integer = i
                    If i < n AndAlso rtf(i) = ""-""c Then i += 1
                    Dim digits As Integer = i
                    While i < n AndAlso rtf(i) >= ""0""c AndAlso rtf(i) <= ""9""c
                        i += 1
                    End While
                    If i = digits Then i = sign
                    Dim hasParam As Boolean = i > sign
                    Dim param As Integer = 0
                    If hasParam Then
                        Dim number As Long = 0
                        Long.TryParse(rtf.Substring(sign, i - sign), number)
                        param = CInt(Math.Max(Math.Min(number, 1000000000L), -1000000000L))
                    End If
                    If i < n AndAlso rtf(i) = "" ""c Then i += 1
                    Dim onOff As Integer = 1
                    If hasParam AndAlso param = 0 Then onOff = 0
                    If word = ""bin"" Then
                        i = Math.Min(n, i + Math.Max(param, 0))
                    ElseIf st(0) = 1 Then
                        ' Inside a destination that is not text.
                    ElseIf st(8) = 1 Then
                        If word = ""red"" Then red = param
                        If word = ""green"" Then green = param
                        If word = ""blue"" Then blue = param
                    Else
                        Select Case word
                            Case ""fonttbl"", ""stylesheet"", ""info"", ""pict"", ""object"", ""nonshppict"", ""footnote"", ""header"", ""headerl"", _
                                 ""headerr"", ""headerf"", ""footer"", ""footerl"", ""footerr"", ""footerf"", ""listtable"", ""listoverridetable"", _
                                 ""rsidtbl"", ""generator"", ""xmlnstbl"", ""themedata"", ""colorschememapping"", ""latentstyles"", ""datastore"", _
                                 ""filetbl"", ""revtbl""
                                st(0) = 1
                            Case ""colortbl""
                                st(8) = 1
                                red = -1
                                green = -1
                                blue = -1
                            Case ""b""
                                st(1) = onOff
                            Case ""i""
                                st(2) = onOff
                            Case ""ul"", ""uld"", ""uldb"", ""uldash"", ""uldashd"", ""uldashdd"", ""ulhwave"", ""ulldash"", ""ulth"", ""ulthd"", _
                                 ""ulthdash"", ""ulthdashd"", ""ulthdashdd"", ""ulthldash"", ""ululdbwave"", ""ulw"", ""ulwave""
                                st(3) = onOff
                            Case ""ulnone""
                                st(3) = 0
                            Case ""strike"", ""striked""
                                st(4) = onOff
                            Case ""fs""
                                st(5) = 24
                                If hasParam Then st(5) = Math.Max(param, 0)
                            Case ""cf""
                                st(6) = Math.Max(param, 0)
                            Case ""plain""
                                For k As Integer = 1 To 6
                                    st(k) = 0
                                Next
                            Case ""uc""
                                st(7) = Math.Max(param, 0)
                            Case ""u""
                                skip = 0
                                If param < 0 Then param += 65536
                                If param >= 0 AndAlso param <= 65535 Then text = ChrW(param)
                                skipAfter = st(7)
                            Case ""par"", ""sect"", ""page"", ""row""
                                brk = 1
                            Case ""line""
                                brk = 2
                            Case ""tab"", ""cell""
                                text = ChrW(9)
                            Case ""emdash""
                                text = ChrW(8212)
                            Case ""endash""
                                text = ChrW(8211)
                            Case ""bullet""
                                text = ChrW(8226)
                            Case ""lquote""
                                text = ChrW(8216)
                            Case ""rquote""
                                text = ChrW(8217)
                            Case ""ldblquote""
                                text = ChrW(8220)
                            Case ""rdblquote""
                                text = ChrW(8221)
                            Case ""emspace""
                                text = ChrW(8195)
                            Case ""enspace""
                                text = ChrW(8194)
                        End Select
                    End If
                Else
                    ' A control symbol: a backslash and one character.
                    i += 1
                    Select Case d
                        Case ""\""c, ""{""c, ""}""c
                            text = d
                        Case ""'""c
                            Dim code As Integer = 0
                            If i + 2 <= n AndAlso Integer.TryParse(rtf.Substring(i, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, code) Then
                                i += 2
                                If code >= 128 AndAlso code < 160 Then code = cp1252(code - 128)
                                text = ChrW(code)
                            End If
                        Case ""~""c
                            text = ChrW(160)
                        Case ""_""c
                            text = ""-""
                        Case ""*""c
                            st(0) = 1
                        Case ChrW(13), ChrW(10)
                            brk = 1
                    End Select
                End If
            End If
            If brk <> 0 AndAlso st(0) = 0 AndAlso st(8) = 0 Then
                If run.Length > 0 Then
                    para.Append($NAME$_Run(run.ToString(), runSt, colors))
                    run.Length = 0
                End If
                If brk = 2 Then
                    para.Append(""<br>"")
                Else
                    If paragraphs > 0 Then html.Append(""<br>"")
                    html.Append(para.ToString())
                    para.Length = 0
                    paragraphs += 1
                End If
            ElseIf text IsNot Nothing AndAlso st(0) = 0 Then
                If st(8) = 1 Then
                    If text = "";"" Then
                        If red < 0 AndAlso green < 0 AndAlso blue < 0 Then
                            colors.Add(Nothing)
                        Else
                            colors.Add(""#"" & Math.Max(red, 0).ToString(""X2"") & Math.Max(green, 0).ToString(""X2"") & Math.Max(blue, 0).ToString(""X2""))
                        End If
                        red = -1
                        green = -1
                        blue = -1
                    End If
                ElseIf skip > 0 Then
                    skip -= 1
                Else
                    Dim same As Boolean = True
                    For k As Integer = 1 To 6
                        If st(k) <> runSt(k) Then same = False
                    Next
                    If Not same Then
                        If run.Length > 0 Then
                            para.Append($NAME$_Run(run.ToString(), runSt, colors))
                            run.Length = 0
                        End If
                        runSt = CType(st.Clone(), Integer())
                    End If
                    For Each ch As Char In text
                        run.Append($NAME$_Escape(ch, oneLine))
                    Next
                End If
            End If
            If skipAfter >= 0 Then skip = skipAfter
        End While
        If run.Length > 0 Then para.Append($NAME$_Run(run.ToString(), runSt, colors))
        If para.Length > 0 Then
            If paragraphs > 0 Then html.Append(""<br>"")
            html.Append(para.ToString())
        End If
        Return html.ToString()
    End Function

    ' One run of RTF text in its formatting.
    Private Function $NAME$_Run(ByVal text As String, ByVal st As Integer(), ByVal colors As System.Collections.Generic.List(Of String)) As String
        Dim style As String = """"
        If st(5) > 0 Then style = style & ""font-size:"" & (st(5) / 2).ToString(System.Globalization.CultureInfo.InvariantCulture) & ""pt;""
        If st(6) > 0 AndAlso st(6) < colors.Count AndAlso colors(st(6)) IsNot Nothing Then style = style & ""color:"" & colors(st(6)) & "";""
        If st(4) <> 0 Then style = style & ""text-decoration:line-through;""
        Dim open As String = """"
        Dim close As String = """"
        If style.Length > 0 Then
            open = ""<span style="" & ChrW(34) & style.TrimEnd("";""c) & ChrW(34) & "">""
            close = ""</span>""
        End If
        If st(1) <> 0 Then
            open = open & ""<b>""
            close = ""</b>"" & close
        End If
        If st(2) <> 0 Then
            open = open & ""<i>""
            close = ""</i>"" & close
        End If
        If st(3) <> 0 Then
            open = open & ""<u>""
            close = ""</u>"" & close
        End If
        Return open & text & close
    End Function

    ' One character of text, HTML-escaped.
    Private Function $NAME$_Escape(ByVal ch As Char, ByVal oneLine As Boolean) As String
        If ch = ""&""c Then Return ""&amp;""
        If ch = ""<""c Then Return ""&lt;""
        If ch = "">""c Then Return ""&gt;""
        If ch = "" ""c AndAlso oneLine Then Return ChrW(160)
        Return ch
    End Function";
    }
}
