namespace WordToRDL
{
    using BoldReports.RDL.DOM;
    using Syncfusion.DocIO.DLS;
    using Syncfusion.Linq;
    using System;
    using System.Collections.Generic;
    using System.Drawing;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Text;
    using System.Xml.Serialization;

    using RdlDOM = BoldReports.RDL.DOM;

    internal class RDLHelper
    {
        internal ReportDefinition reportDef = null;
        string fileName = string.Empty;
        int itemCount = 1;
        internal float headerHeight = 0;
        internal float footerHeight = 0;
        internal string lastCreatedTextBoxNameInsideTable = string.Empty;
        float bodyHeight = 0;
        string csvFileName = string.Empty;
        string csvFilePath = string.Empty;
        string connectionString = string.Empty;
        string dataProvider = string.Empty;

        List<string> fieldNames = new List<string>();
        internal Dictionary<string, bool> unremoveTextBox = new Dictionary<string, bool>();

        public RDLHelper()
        {
        }

        public RDLHelper(string wordFileName, string connectionString, string dataProvider, string csvFilePath, bool isDBPresent)
        {
            reportDef = CreateReportDefinition();
            if (csvFilePath != string.Empty && dataProvider != string.Empty)
            {
                this.dataProvider = dataProvider;
                this.csvFilePath = csvFilePath;
                this.csvFileName = Path.GetFileNameWithoutExtension(csvFilePath);
            }

            if (isDBPresent && connectionString != string.Empty && dataProvider != string.Empty && dataProvider.ToLower() != "csv")
                this.connectionString = connectionString;

            if (isDBPresent && connectionString != string.Empty)
                CreateDatasourceDataset(connectionString);
            this.fileName = wordFileName;
        }

        public MemoryStream ConvertToRDL(string wordFilePath, string dataProvider, string connectionString, string csvFilePath, bool isDBPresent)
        {
            MemoryStream stream = new MemoryStream();
            try
            {
                AppDomain.CurrentDomain.AssemblyResolve += CurrencyDomain_AssemblyResolve;
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

                WordDocument document = new WordDocument(wordFilePath);
                document.UpdateBoundsForRDL();
                WordToRdlConverter wordToRdlConverter = new WordToRdlConverter();
                stream = wordToRdlConverter.Convert(document, Path.GetFileNameWithoutExtension(wordFilePath), dataProvider, connectionString, csvFilePath, isDBPresent);
                Dispose();
                document.Close();
            }
            catch (Exception ex)
            {
                stream = null;
                LoggerManager.ConfigureLogging();
                LoggerManager.Log.Error("Word path is not found / The word doc is opened in another process" + ex.Message);
            }
            return stream;
        }

        private static Assembly CurrencyDomain_AssemblyResolve(object sender, ResolveEventArgs arg)
        {
            var currentAssembly = Assembly.GetExecutingAssembly();
            string[] requiredDLLName = { "Syncfusion.DocIO.Base.dll", "Bold.Licensing.dll", "BoldReports.WPF.dll", "Newtonsoft.Json.dll", "Syncfusion.Compression.Base.dll", "Syncfusion.Licensing.dll", "Syncfusion.Linq.Base.dll", "Syncfusion.OfficeChart.Base.dll", "Syncfusion.Shared.WPF.Classic.dll", "Syncfusion.Shared.WPF.dll" };
            Assembly returnValue = null;

            for (int dllIndex = 0; dllIndex < requiredDLLName.Length; dllIndex++)
            {
                var resource = currentAssembly.GetManifestResourceNames().FirstOrDefault(s => s.EndsWith(requiredDLLName[dllIndex]));

                if (resource != null)
                {
                    using (var reader = currentAssembly.GetManifestResourceStream(resource))
                    {
                        if (reader == null)
                        {
                            return null;
                        }

                        var block = new byte[reader.Length];
                        reader.Read(block, 0, block.Length);
                        return Assembly.Load(block);
                    }
                }
                else
                {
                    returnValue = null;
                }
            }

            return returnValue;
        }

        internal void Dispose()
        {
            fieldNames = null;
            unremoveTextBox = null;
        }

        #region Create definition
        internal ReportDefinition CreateReportDefinition()
        {
            ReportDefinition report = new ReportDefinition
            {
                ReportSections = new ReportSections(),
                ReportUnitType = "Inch",
                RDLType = RDLType.RDL2010
            };

            var reportSection = new ReportSection
            {
                Width = new RdlDOM.Size("6in"),
                Page = new Page
                {
                    Style = AddStyle(),
                    PageHeight = new RdlDOM.Size("4in"),
                    PageWidth = new RdlDOM.Size("6in"),
                },
                Body = CreateBody()
            };

            report.ReportSections.Add(reportSection);
            return report;
        }

        internal Body CreateBody()
        {
            var body = new Body
            {
                Height = new RdlDOM.Size("2.5in"),
                Style = AddStyle(),
                ReportItems = new ReportItems()
            };

            return body;
        }

        internal void UpdateTablixStyleProperties(WTable table, Tablix tablix)
        {
            if (tablix != null)
            {
                UpdateTablixBoundsProperties(table, tablix);
                tablix.Style = new RdlDOM.Style();

                if (table.TableFormat.BackColor.Name != "0")
                {
                    tablix.Style.BackgroundColor = (table.TableFormat.BackColor.Name.StartsWith("ff") && (table.TableFormat.BackColor.Name != "ffffff"))
                                                ? "#" + table.TableFormat.BackColor.Name.Substring(2)
                                                : (table.TableFormat.BackColor.Name == "ffffff")
                                                    ? "#" + table.TableFormat.BackColor.Name
                                                    : table.TableFormat.BackColor.Name;
                }

                if (!table.TableFormat.Borders.NoBorder)
                {
                    ApplyTablixBorderStyle(table, tablix);
                }

                for (int rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
                {
                    for (int cellIndex = 0; cellIndex < table.Rows[rowIndex].Cells.Count; cellIndex++)
                    {
                        if (tablix.TablixBody.TablixRows.Count > rowIndex)
                        {
                            if (tablix.TablixBody.TablixRows[rowIndex].TablixCells.Count > cellIndex && tablix.TablixBody.TablixRows[rowIndex].TablixCells[cellIndex].CellContents != null)
                            {
                                var cell = (tablix.TablixBody.TablixRows[rowIndex].TablixCells[cellIndex].CellContents.ReportItem as TextBox);
                                var cell1 = table.Rows[rowIndex].Cells[cellIndex];
                                if (cell != null && cell1 != null)
                                {
                                    cell.Style = new RdlDOM.Style();

                                    if (cell1.CellFormat.BackColor.Name != "0")
                                    {
                                        cell.Style.BackgroundColor = (cell1.CellFormat.BackColor.Name.StartsWith("ff") && (cell1.CellFormat.BackColor.Name != "ffffff"))
                                                ? "#" + cell1.CellFormat.BackColor.Name.Substring(2)
                                                : (cell1.CellFormat.BackColor.Name == "ffffff")
                                                    ? "#" + cell1.CellFormat.BackColor.Name
                                                    : cell1.CellFormat.BackColor.Name;
                                    }

                                    if (!cell1.CellFormat.Borders.NoBorder)
                                    {
                                        ApplyTextBoxBorderProperties((tablix.TablixBody.TablixRows[rowIndex].TablixCells[cellIndex].CellContents.ReportItem as TextBox), table.Rows[rowIndex].Cells[cellIndex]);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private void UpdateTablixBoundsProperties(WTable table, Tablix tablix)
        {
            if (tablix != null)
            {
                tablix.Left = ConvertPointsToInches(table.Bounds.Left);
                tablix.Top = ConvertPointsToInches(table.Bounds.Top);
            }
        }

        private void ApplyTablixBorderStyle(WTable table, Tablix tablix)
        {
            tablix.Style.TopBorder = new TopBorder()
            {
                Color = (table.TableFormat.Borders.Top.Color.Name == "0") ? "Black" : (table.TableFormat.Borders.Top.Color.Name.StartsWith("ff") && table.TableFormat.Borders.Top.Color.Name != "ffffff") ? "#" + table.TableFormat.Borders.Top.Color.Name.Substring(2) : (table.TableFormat.Borders.Top.Color.Name == "ffffff") ? "#" + table.TableFormat.Borders.Top.Color.Name : table.TableFormat.Borders.Top.Color.Name,
                Width = (table.TableFormat.Borders.Top.LineWidth == 0) ? "0.25pt" : table.TableFormat.Borders.Top.LineWidth + "pt",
                Style = (table.TableFormat.Borders.Top.BorderType.ToString() == "Single") ? "Solid" : (table.TableFormat.Borders.Top.BorderType.ToString() == "Cleared") ? "None" : table.TableFormat.Borders.Top.BorderType.ToString()
            };

            tablix.Style.BottomBorder = new BottomBorder()
            {
                Color = (table.TableFormat.Borders.Bottom.Color.Name == "0") ? "Black" : (table.TableFormat.Borders.Bottom.Color.Name.StartsWith("ff") && table.TableFormat.Borders.Bottom.Color.Name != "ffffff") ? "#" + table.TableFormat.Borders.Bottom.Color.Name.Substring(2) : (table.TableFormat.Borders.Bottom.Color.Name == "ffffff") ? "#" + table.TableFormat.Borders.Bottom.Color.Name : table.TableFormat.Borders.Bottom.Color.Name,
                Width = (table.TableFormat.Borders.Bottom.LineWidth == 0) ? "0.25pt" : table.TableFormat.Borders.Bottom.LineWidth + "pt",
                Style = (table.TableFormat.Borders.Bottom.BorderType.ToString() == "Single") ? "Solid" : (table.TableFormat.Borders.Bottom.BorderType.ToString() == "Cleared") ? "None" : table.TableFormat.Borders.Bottom.BorderType.ToString()
            };

            tablix.Style.LeftBorder = new LeftBorder()
            {
                Color = (table.TableFormat.Borders.Left.Color.Name == "0") ? "Black" : (table.TableFormat.Borders.Left.Color.Name.StartsWith("ff") && table.TableFormat.Borders.Left.Color.Name != "ffffff") ? "#" + table.TableFormat.Borders.Left.Color.Name.Substring(2) : (table.TableFormat.Borders.Left.Color.Name == "ffffff") ? "#" + table.TableFormat.Borders.Left.Color.Name : table.TableFormat.Borders.Left.Color.Name,
                Width = (table.TableFormat.Borders.Left.LineWidth == 0) ? "0.25pt" : table.TableFormat.Borders.Left.LineWidth + "pt",
                Style = (table.TableFormat.Borders.Left.BorderType.ToString() == "Single") ? "Solid" : (table.TableFormat.Borders.Left.BorderType.ToString() == "Cleared") ? "None" : table.TableFormat.Borders.Left.BorderType.ToString()
            };

            tablix.Style.RightBorder = new RightBorder()
            {
                Color = (table.TableFormat.Borders.Right.Color.Name == "0") ? "Black" : (table.TableFormat.Borders.Right.Color.Name.StartsWith("ff") && table.TableFormat.Borders.Right.Color.Name != "ffffff") ? "#" + table.TableFormat.Borders.Right.Color.Name.Substring(2) : (table.TableFormat.Borders.Right.Color.Name == "ffffff") ? "#" + table.TableFormat.Borders.Right.Color.Name : table.TableFormat.Borders.Right.Color.Name,
                Width = (table.TableFormat.Borders.Right.LineWidth == 0) ? "0.25pt" : table.TableFormat.Borders.Right.LineWidth + "pt",
                Style = (table.TableFormat.Borders.Right.BorderType.ToString() == "Single") ? "Solid" : (table.TableFormat.Borders.Right.BorderType.ToString() == "Cleared") ? "None" : table.TableFormat.Borders.Right.BorderType.ToString()
            };
        }

        private void ApplyTextBoxBorderProperties(TextBox textBox, WTableCell cells)
        {
            textBox.Style.TopBorder = new TopBorder()
            {
                Color = (cells.CellFormat.Borders.Top.Color.Name == "0") ? "Black" : (cells.CellFormat.Borders.Top.Color.Name.StartsWith("ff") && cells.CellFormat.Borders.Top.Color.Name != "ffffff") ? "#" + cells.CellFormat.Borders.Top.Color.Name.Substring(2) : (cells.CellFormat.Borders.Top.Color.Name == "ffffff") ? "#" + cells.CellFormat.Borders.Top.Color.Name : cells.CellFormat.Borders.Top.Color.Name,
                Width = (cells.CellFormat.Borders.Top.LineWidth == 0) ? "0.25pt" : cells.CellFormat.Borders.Top.LineWidth + "pt",
                Style = (cells.CellFormat.Borders.Top.BorderType.ToString() == "Single") ? "Solid" : (cells.CellFormat.Borders.Top.BorderType.ToString() == "Cleared") ? "None" : cells.CellFormat.Borders.Top.BorderType.ToString()
            };

            textBox.Style.BottomBorder = new BottomBorder()
            {
                Color = (cells.CellFormat.Borders.Bottom.Color.Name == "0") ? "Black" : (cells.CellFormat.Borders.Bottom.Color.Name.StartsWith("ff") && cells.CellFormat.Borders.Bottom.Color.Name != "ffffff") ? "#" + cells.CellFormat.Borders.Bottom.Color.Name.Substring(2) : (cells.CellFormat.Borders.Bottom.Color.Name == "ffffff") ? "#" + cells.CellFormat.Borders.Bottom.Color.Name : cells.CellFormat.Borders.Bottom.Color.Name,
                Width = (cells.CellFormat.Borders.Bottom.LineWidth == 0) ? "0.25pt" : cells.CellFormat.Borders.Bottom.LineWidth + "pt",
                Style = (cells.CellFormat.Borders.Bottom.BorderType.ToString() == "Single") ? "Solid" : (cells.CellFormat.Borders.Bottom.BorderType.ToString() == "Cleared") ? "None" : cells.CellFormat.Borders.Bottom.BorderType.ToString()
            };

            textBox.Style.LeftBorder = new LeftBorder()
            {
                Color = (cells.CellFormat.Borders.Left.Color.Name == "0") ? "Black" : (cells.CellFormat.Borders.Left.Color.Name.StartsWith("ff") && cells.CellFormat.Borders.Left.Color.Name != "ffffff") ? "#" + cells.CellFormat.Borders.Left.Color.Name.Substring(2) : (cells.CellFormat.Borders.Left.Color.Name == "ffffff") ? "#" + cells.CellFormat.Borders.Left.Color.Name : cells.CellFormat.Borders.Left.Color.Name,
                Width = (cells.CellFormat.Borders.Left.LineWidth == 0) ? "0.25pt" : cells.CellFormat.Borders.Left.LineWidth + "pt",
                Style = (cells.CellFormat.Borders.Left.BorderType.ToString() == "Single") ? "Solid" : (cells.CellFormat.Borders.Left.BorderType.ToString() == "Cleared") ? "None" : cells.CellFormat.Borders.Left.BorderType.ToString()
            };

            textBox.Style.RightBorder = new RightBorder()
            {
                Color = (cells.CellFormat.Borders.Right.Color.Name == "0") ? "Black" : (cells.CellFormat.Borders.Right.Color.Name.StartsWith("ff") && cells.CellFormat.Borders.Right.Color.Name != "ffffff") ? "#" + cells.CellFormat.Borders.Right.Color.Name.Substring(2) : (cells.CellFormat.Borders.Right.Color.Name == "ffffff") ? "#" + cells.CellFormat.Borders.Right.Color.Name : cells.CellFormat.Borders.Right.Color.Name,
                Width = (cells.CellFormat.Borders.Right.LineWidth == 0) ? "0.25pt" : cells.CellFormat.Borders.Right.LineWidth + "pt",
                Style = (cells.CellFormat.Borders.Right.BorderType.ToString() == "Single") ? "Solid" : (cells.CellFormat.Borders.Right.BorderType.ToString() == "Cleared") ? "None" : cells.CellFormat.Borders.Right.BorderType.ToString()
            };
        }

        internal void UpdatePageWidthHeight(SizeF bounds)
        {
            reportDef.ReportSections[0].Page.PageHeight = ConvertPointsToInches(bounds.Height);
            reportDef.ReportSections[0].Page.PageWidth = ConvertPointsToInches(bounds.Width);
        }

        internal void UpdateBodyHeight(float pageCount, float pageHeight, float pageWidth)
        {
            float totalHeight = (pageCount > 1) ? (pageCount * pageHeight) / pageCount : (pageCount * pageHeight);
            bodyHeight = totalHeight - (headerHeight + footerHeight);
            reportDef.ReportSections[0].Body.Height = ConvertPointsToInches(bodyHeight);
            reportDef.ReportSections[0].Width = ConvertPointsToInches(pageWidth);
        }

        internal void CreateHeader(RectangleF bounds)
        {
            PageHeader pageHeader = new PageHeader()
            {
                Height = ConvertPointsToInches(bounds.Height),
                Style = AddStyle(),
                PrintOnFirstPage = true,
                PrintOnLastPage = true,
                ReportItems = new ReportItems()
            };
            reportDef.ReportSections[0].Page.PageHeader = pageHeader;
        }

        internal void CreateFooter(RectangleF bounds)
        {
            PageFooter pageFooter = new PageFooter()
            {
                Height = ConvertPointsToInches(bounds.Height),
                Style = AddStyle(),
                PrintOnFirstPage = true,
                PrintOnLastPage = true,
                ReportItems = new ReportItems()
            };
            reportDef.ReportSections[0].Page.PageFooter = pageFooter;
        }

        internal string ConvertPointsToInches(double value)
        {
            return (value / 72.0).ToString(CultureInfo.InvariantCulture) + "in";
        }

        #endregion

        internal ReportItem CreateCustomReportItem(RectangleF bounds, IParagraphItem item, ReportSectionType reportSection, string barcodeType)
        {
            var customReportItem = new CustomReportItem()
            {
                Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                Top = ConvertPointsToInches((bounds.Top > 0) ? bounds.Top : 0),
                Name = "CustomReportItem" + itemCount++,
                Type = barcodeType,
                CustomProperties = new CustomProperties()
            };

            customReportItem.CustomProperties.Add(new CustomProperty
            {
                Name = "BarcodeValue",
                Value = "=Fields!" + (item as WPicture).AlternativeText.TrimStart('<').TrimEnd('>') + ".Value"
            });

            customReportItem.CustomProperties.Add(new CustomProperty
            {
                Name = "BarcodeType",
                Value = (barcodeType == "matrixbarcode") ? "QRBarcode" : "Code39"
            });

            customReportItem.CustomProperties.Add(new CustomProperty
            {
                Name = "DisplayBarcodeText",
                Value = "true"
            });

            return customReportItem;
        }

        internal ReportItem CreateDefaultItem(EntityType entityType, RectangleF bounds, IParagraphItem item, ReportSectionType reportSection)
        {
            var boundsTop = bounds.Top;
            boundsTop = (reportSection == ReportSectionType.Footer) ? boundsTop - (bodyHeight + headerHeight) : bounds.Top;

            switch (entityType)
            {
                case EntityType.TextRange:
                case EntityType.MergeField:
                case EntityType.TextBox:
                case EntityType.Field:
                    {
                        var textBox = new TextBox()
                        {
                            Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                            Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                            Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                            Top = ConvertPointsToInches((boundsTop > 0) ? boundsTop : 0),
                            Name = "TextBox" + itemCount++,
                        };

                        return textBox;
                    }
                case EntityType.Picture:
                    {
                        WPicture picture = item as WPicture;
                        byte[] imageBytes = picture.ImageBytes;

                        var image = new RdlDOM.Image()
                        {
                            Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                            Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                            Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                            Top = ConvertPointsToInches((boundsTop > 0) ? boundsTop : 0),
                            Sizing = RdlDOM.Sizing.FitProportional,
                            Name = "Image" + itemCount++
                        };

                        AddEmbeddedImage(imageBytes, "Emb" + image.Name);
                        image.Value = "Emb" + image.Name;
                        image.Source = Source.Embedded;

                        return image;
                    }
                case EntityType.AutoShape:
                case EntityType.Shape:
                    {
                        Syncfusion.DocIO.DLS.Shape shape = item as Syncfusion.DocIO.DLS.Shape;

                        switch(shape.AutoShapeType)
                        {
                            case AutoShapeType.StraightConnector:
                            case AutoShapeType.Line:
                                var line = new Line()
                                {
                                    Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                                    Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                                    Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                                    Top = ConvertPointsToInches((boundsTop > 0) ? boundsTop : 0),
                                    Name = "Line" + itemCount++,
                                    Style = new RdlDOM.Style()
                                };

                                if (shape.LineFormat.Line)
                                {
                                    line.Style.Border = new RdlDOM.Border
                                    {
                                        Color = (shape.LineFormat.Color.Name.StartsWith("ff") && (shape.LineFormat.Color.Name != "ffffff"))
                                                        ? "#" + shape.LineFormat.Color.Name.Substring(2)
                                                        : (shape.LineFormat.Color.Name == "ffffff") 
                                                            ? "#" + shape.LineFormat.Color.Name 
                                                            : shape.LineFormat.Color.Name,
                                        Width = ConvertPointsToInches(shape.LineFormat.Weight),
                                        Style = shape.LineFormat.DashStyle.ToString()
                                    };
                                }
                                return line;
                            case AutoShapeType.Rectangle:
                                var rectangle = new RdlDOM.Rectangle()
                                {
                                    Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                                    Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                                    Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                                    Top = ConvertPointsToInches((boundsTop > 0) ? boundsTop : 0),
                                    Name = "Rectangle" + itemCount++,
                                    Style = new RdlDOM.Style()
                                };

                                if (shape.FillFormat.Fill)
                                {
                                    rectangle.Style.BackgroundColor = (shape.FillFormat.Color.Name.StartsWith("ff") && (shape.LineFormat.Color.Name != "ffffff"))
                                                                ? "#" + shape.FillFormat.Color.Name.Substring(2)
                                                                : (shape.LineFormat.Color.Name == "ffffff")
                                                                    ? "#" + shape.FillFormat.Color.Name
                                                                    : shape.FillFormat.Color.Name;
                                }

                                if (shape.LineFormat.Line)
                                {
                                    rectangle.Style.Border = new RdlDOM.Border
                                    {
                                        Color = (shape.LineFormat.Color.Name.StartsWith("ff") && (shape.LineFormat.Color.Name != "ffffff"))
                                                        ? "#" + shape.LineFormat.Color.Name.Substring(2)
                                                        : (shape.LineFormat.Color.Name == "ffffff") 
                                                            ? "#" + shape.FillFormat.Color.Name 
                                                            : shape.LineFormat.Color.Name,
                                        Width = ConvertPointsToInches(shape.LineFormat.Weight),
                                        Style = shape.LineFormat.DashStyle.ToString()
                                    };
                                }
                                return rectangle;
                        }
                        return null;
                    }
                default:
                    return null;
            }
        }

        internal ReportItem ChangeTextBoxToRectangle(RectangleF bounds, IParagraphItem item, ReportSectionType reportSection)
        {
            var boundsTop = bounds.Top;
            boundsTop = (reportSection == ReportSectionType.Footer) ? boundsTop - (bodyHeight + headerHeight) : bounds.Top;
            var textbox = (item as WTextBox);

            var rectangle = new RdlDOM.Rectangle()
            {
                Width = ConvertPointsToInches((bounds.Width > 0) ? bounds.Width : 0),
                Height = ConvertPointsToInches((bounds.Height > 0) ? bounds.Height : 0),
                Left = ConvertPointsToInches((bounds.Left > 0) ? bounds.Left : 0),
                Top = ConvertPointsToInches((boundsTop > 0) ? boundsTop : 0),
                Name = "Rectangle" + itemCount++,
                Style = new RdlDOM.Style(),
                ReportItems = new ReportItems()
            };

            if (textbox.TextBoxFormat.FillColor.Name != "0")
            {
                rectangle.Style.BackgroundColor = (textbox.TextBoxFormat.FillColor.Name.StartsWith("ff") && (textbox.TextBoxFormat.FillColor.Name != "ffffff"))
                                            ? "#" + textbox.TextBoxFormat.FillColor.Name.Substring(2)
                                            : (textbox.TextBoxFormat.FillColor.Name == "ffffff")
                                                ? "#" + textbox.TextBoxFormat.FillColor.Name
                                                : textbox.TextBoxFormat.FillColor.Name;
            }

            if (!textbox.TextBoxFormat.NoLine)
            {
                rectangle.Style.Border = new RdlDOM.Border
                {
                    Color = (textbox.TextBoxFormat.LineColor.Name.StartsWith("ff") && (textbox.TextBoxFormat.LineColor.Name != "ffffff"))
                                    ? "#" + textbox.TextBoxFormat.FillColor.Name.Substring(2)
                                    : (textbox.TextBoxFormat.FillColor.Name == "ffffff")
                                        ? "#" + textbox.TextBoxFormat.FillColor.Name
                                        : textbox.TextBoxFormat.FillColor.Name,
                    Width = ConvertPointsToInches(textbox.TextBoxFormat.LineWidth),
                    Style = textbox.TextBoxFormat.LineDashing.ToString()
                };
            }
            return rectangle;
        }

        internal RdlDOM.Rectangle CreateRectangle()
        {
            var rectangle = new RdlDOM.Rectangle()
            {
                Name = "Rectangle" + itemCount++,
                ReportItems = new ReportItems(),
                Style = new RdlDOM.Style()
                {
                    Border = new RdlDOM.Border()
                    {
                        Style = "None"
                    }
                }
            };
            return rectangle;
        }

        private void AddEmbeddedImage(byte[] imageBytes, string name)
        {
            if (reportDef.EmbeddedImages == null)
            {
                reportDef.EmbeddedImages = new EmbeddedImages();
            }

            reportDef.EmbeddedImages.Add(new EmbeddedImage
            {
                MIMEType = "image/png",
                Name = name,
                ImageData = Convert.ToBase64String(imageBytes)
            });
        }

        internal void UpdateEmptyParagraph(TextBox reportItem, bool newPara)
        {
            Paragraph lastParagraph = null;
            TextRun lastRun = null;
            if (reportItem != null)
            {
                if (reportItem.Paragraphs == null)
                {
                    reportItem.Paragraphs = new Paragraphs();
                }
                if (reportItem.Paragraphs.Count == 0)
                {
                    reportItem.Paragraphs.Add(new Paragraph());
                    lastParagraph = reportItem.Paragraphs[0];
                    lastParagraph.Style = new RdlDOM.Style();
                }
                if (lastParagraph != null && lastParagraph.TextRuns == null)
                {
                    lastParagraph.TextRuns = new TextRuns();
                }
                if (lastParagraph != null && lastParagraph.TextRuns.Count == 0)
                {
                    lastParagraph.TextRuns.Add(new TextRun());
                    lastRun = lastParagraph.TextRuns[0];
                    lastRun.Style = new RdlDOM.Style();
                    lastRun.Value = string.Empty;
                }
            }
        }

        internal void UpdateEmptyParagraph(TextBox reportItem, bool newPara, WParagraph paragraph)
        {
            Paragraph lastParagraph = null;
            TextRun lastRun = null;

            if (reportItem != null)
            {
                if (reportItem.Paragraphs == null)
                {
                    reportItem.Paragraphs = new Paragraphs();
                }
                if (reportItem.Paragraphs != null && reportItem.Paragraphs.Count == 0 || newPara)
                {
                    var paraProperty = new Paragraph();
                    if (paragraph.ParagraphFormat.FirstLineIndent != 0)
                    {
                        var isPositive = paragraph.ParagraphFormat.FirstLineIndent > 0 ? true : false;
                        paraProperty.HangingIndent = isPositive ? ConvertPointsToInches(paragraph.ParagraphFormat.FirstLineIndent) : "-" + ConvertPointsToInches(Math.Abs(paragraph.ParagraphFormat.FirstLineIndent));
                    }
                    reportItem.Paragraphs.Add(paraProperty);
                }
                lastParagraph = reportItem.Paragraphs[reportItem.Paragraphs.Count - 1];
                if (lastParagraph.TextRuns == null)
                {
                    lastParagraph.TextRuns = new TextRuns();
                }
                //if (lastParagraph.TextRuns.Count == 0)
                {
                    lastParagraph.TextRuns.Add(new TextRun());
                }
                lastRun = lastParagraph.TextRuns[lastParagraph.TextRuns.Count - 1];
                lastRun.Value = string.Empty;
            }
        }

        internal void UpdateParagraph(IParagraphItem item, TextBox reportItem, bool newPara, WParagraph paragraph, 
            RdlDOM.ListStyle listFormatType, int listLevel, bool isHyperLink, string hyperLinkText, string hyperLinkUrl, string charStyleName, bool isHyperLinkImage,
            bool isTabSpace, float tabspacevalue)
        {
            Paragraph lastParagraph = null;
            TextRun lastRun = null;
            WParagraph para = item.OwnerParagraph;
            WTextRange textRange = item as WTextRange;

            if (reportItem != null && !isHyperLinkImage)
            {
                if (reportItem.Paragraphs == null)
                {
                    reportItem.Paragraphs = new Paragraphs();
                }
                if (reportItem.Paragraphs.Count == 0 || newPara)
                {
                    var paraProperty = new Paragraph();
                    if (listFormatType != RdlDOM.ListStyle.None)
                    {
                        paraProperty.ListLevel = listLevel + 1;
                        paraProperty.ListStyle = listFormatType;
                    }
                    if (paragraph.ParagraphFormat.FirstLineIndent != 0)
                    {
                        var isPositive = paragraph.ParagraphFormat.FirstLineIndent > 0 ? true : false;
                        paraProperty.HangingIndent = isPositive ? ConvertPointsToInches(paragraph.ParagraphFormat.FirstLineIndent) : "-" + ConvertPointsToInches(Math.Abs(paragraph.ParagraphFormat.FirstLineIndent));
                    }
                    reportItem.Paragraphs.Add(paraProperty);
                }

                lastParagraph = reportItem.Paragraphs[reportItem.Paragraphs.Count - 1];
                var textAlign = (para.ParagraphFormat.HorizontalAlignment.ToString() == "Justify") ? "Left" : para.ParagraphFormat.HorizontalAlignment.ToString();
                lastParagraph.Style = new RdlDOM.Style
                {
                    TextAlign = textAlign,
                };

                if (lastParagraph.TextRuns == null)
                {
                    lastParagraph.TextRuns = new TextRuns();
                }
                if (isHyperLink)
                {
                    lastParagraph.TextRuns.Add(new TextRun
                    {
                        ActionInfo = new ActionInfo
                        {
                            Actions = new Actions()
                        }
                    });
                }
                else if (charStyleName != "Hyperlink")
                {
                    lastParagraph.TextRuns.Add(new TextRun());
                }

                lastRun = lastParagraph.TextRuns[lastParagraph.TextRuns.Count - 1];
                lastRun.Style = new RdlDOM.Style
                {
                    TextAlign = "Center",
                    FontFamily = textRange.CharacterFormat.FontName,
                    FontSize = textRange.CharacterFormat.FontSize.ToString() + "pt",
                    FontWeight = textRange.CharacterFormat.Font.Bold ? "Bold" : "Default",
                    FontStyle = textRange.CharacterFormat.Italic ? "Italic" : "Default",
                    TextDecoration = (textRange.CharacterFormat.UnderlineStyle.ToString() == "None") ? "Default" : "Underline",
                    Color = (textRange.CharacterFormat.TextColor.Name.ToString() == "0")
                                ? "Black"
                                : (textRange.CharacterFormat.TextColor.Name.ToString().StartsWith("ff") && (textRange.CharacterFormat.TextColor.Name != "ffffff"))
                                    ? "#" + textRange.CharacterFormat.TextColor.Name.ToString().Substring(2)
                                    : (textRange.CharacterFormat.TextColor.Name == "ffffff") 
                                        ? "#" + textRange.CharacterFormat.TextColor.Name.ToString() 
                                        : textRange.CharacterFormat.TextColor.Name.ToString(),
                };
                if (item != null && item.EntityType == EntityType.MergeField)
                {
                    WMergeField mergeField = item as WMergeField;
                    fieldNames.Add(mergeField.FieldName);
                    lastRun.Value = "=Fields!" + mergeField.FieldName + ".Value";
                }
                else
                {
                    if (isHyperLink)
                    {
                        lastRun.ActionInfo.Actions.Add(new RdlDOM.Action
                        {
                            Hyperlink = hyperLinkUrl
                        });
                        lastRun.Value = hyperLinkText;
                    }
                    else if (isTabSpace)
                    {
                        int tabcharactercount = (int)tabspacevalue;
                        string textValue = string.Empty;
                        if ((tabcharactercount == 0 || tabcharactercount == 1) && isTabSpace)
                            textValue = "=Chr(9)";
                        else if (tabcharactercount > 1 && isTabSpace)
                        {
                            textValue = "=";
                            for (int index = 0; index < tabcharactercount; index++)
                            {
                                textValue += "Chr(9)&";
                            }
                            textValue = textValue.Substring(0, textValue.Length - 1);
                        }
                        lastRun.Value = textValue;
                    }
                    else 
                    {
                        lastRun.Value = textRange.Text;
                    }
                    if (unremoveTextBox.ContainsKey(reportItem.Name))
                    {
                        unremoveTextBox[reportItem.Name] = (textRange.Text.All(char.IsWhiteSpace)) ? true : false;
                    }
                    else
                    {
                        unremoveTextBox.Add(reportItem.Name, (textRange.Text.All(char.IsWhiteSpace)) ? true : false);
                    }
                }
            }
        }

        private string CheckExistingFieldName(string fieldName)
        {
            foreach (string name in fieldNames)
            {
                if (name == fieldName)
                {
                    fieldName = fieldName + "_1";
                    CheckExistingFieldName(fieldName);
                }
            }

            return fieldName;
        }

        private void CreateDatasourceDataset(string connectionString)
        {
            if (reportDef.DataSources == null && this.dataProvider.ToLower() == "csv")
            {
                reportDef.DataSources = new DataSources();
                reportDef.DataSources.Add(CreateDataSource("DataSource1", "CSV", "{\"Data\":\"\",\"DataMode\":\"file\",\"URL\":\"\",\"IsCSVFirstRowHeader\":true,\"Separator\":\"comma\",\"Delimiter\":\"\"}"));
            }
            if (reportDef.DataSources == null && this.dataProvider.ToLower() == "odbc")
            {
                reportDef.DataSources = new DataSources();
                reportDef.DataSources.Add(CreateDataSource("DataSource1", "ODBC", connectionString));
            }
            if (reportDef.DataSources == null && this.dataProvider.ToLower() == "oledb")
            {
                reportDef.DataSources = new DataSources();
                reportDef.DataSources.Add(CreateDataSource("DataSource1", "OLEDB", connectionString));
            }
            if (reportDef.DataSources == null && this.dataProvider != null)
            {
                reportDef.DataSources = new DataSources();
                reportDef.DataSources.Add(CreateDataSource("DataSource1", this.dataProvider, connectionString));
            }
            if (reportDef.DataSets == null)
            {
                reportDef.DataSets = new DataSets();
                reportDef.DataSets.Add(CreateDataSet("DataSource1", "DataSet1"));
            }

            var dataSet = reportDef.DataSets[0];
            AppendFieldtoDataset(dataSet);
        }

        private void AppendFieldtoDataset(DataSet dataSet)
        {
            try
            {
                List<string> name = new List<string>();
                using (StreamReader reader = new StreamReader(csvFilePath))
                {
                    string headerLine = reader.ReadLine();
                    string[] headers = headerLine.Split(',');

                    while (!reader.EndOfStream)
                    {
                        string line = reader.ReadLine();
                        string[] fields = line.Split(',');
                        int count = 1;
                        string columnName = string.Empty;
                        bool isLoopCompleted = false;

                        for (int headerIndex = 0; headerIndex < headers.Length; headerIndex++)
                        {
                            if (name.Contains(headers[headerIndex]))
                            {
                                columnName = headers[headerIndex] + "_" + count;
                                count++;
                            }
                            else if (!name.Contains(headers[headerIndex]))
                            {
                                columnName = headers[headerIndex];
                            }

                            string fieldValue = fields[headerIndex];
                            System.Type dataType = GetDataType(fieldValue);
                            dataSet.Fields.Add(CreateField(columnName, dataType));
                            name.Add(headers[headerIndex]);
                            isLoopCompleted = true;
                        }

                        if (isLoopCompleted)
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerManager.ConfigureLogging();
                LoggerManager.Log.Error("CSV file not found in the specified path." + ex.Message);
            }
        }

        private System.Type GetDataType(string value)
        {
            int intValue;
            double doubleValue;
            bool boolValue;
            DateTime dateTimeValue;

            if (int.TryParse(value, out intValue))
                return typeof(int);
            else if (double.TryParse(value, out doubleValue))
                return typeof(double);
            else if (bool.TryParse(value, out boolValue))
                return typeof(bool);
            else if (DateTime.TryParse(value, out dateTimeValue))
                return typeof(DateTime);
            else
                return typeof(string);
        }

        internal ReportItem UpdateTextBoxProperties(ReportItem reportItem, WTextBox item)
        {
            reportItem.Style = new RdlDOM.Style();
            if (item.TextBoxFormat.FillColor.Name.ToString() != "0") 
            {
                reportItem.Style.BackgroundColor = (item.TextBoxFormat.FillColor.Name.StartsWith("ff") && (item.TextBoxFormat.FillColor.Name != "ffffff"))
                                            ? "#" + item.TextBoxFormat.FillColor.Name.Substring(2)
                                            : (item.TextBoxFormat.FillColor.Name == "ffffff")
                                                ? "#" + item.TextBoxFormat.FillColor.Name
                                                : item.TextBoxFormat.FillColor.Name;
            }
            if (!item.TextBoxFormat.NoLine)
            {
                reportItem.Style.Border = new RdlDOM.Border
                {
                    Style = (item.TextBoxFormat.LineDashing.ToString() == "DashGEL") ? "Dashed" : (item.TextBoxFormat.LineDashing.ToString() == "Dot") ? "Dotted" : item.TextBoxFormat.LineDashing.ToString(),
                    Color = (item.TextBoxFormat.LineColor.Name == "0") ? "Black" : (item.TextBoxFormat.LineColor.Name.StartsWith("ff") && item.TextBoxFormat.LineColor.Name != "ffffff") ? "#" + item.TextBoxFormat.LineColor.Name.Substring(2) : (item.TextBoxFormat.LineColor.Name == "ffffff") ? "#" + item.TextBoxFormat.LineColor.Name : item.TextBoxFormat.LineColor.Name,
                    Width = (item.TextBoxFormat.LineWidth.ToString() == "0") ? "0.25pt" : item.TextBoxFormat.LineWidth.ToString() + "pt"
                };
            }

            return reportItem;
        }

        internal ReportItem UpdateTextRangeBorder(ReportItem reportItem, WTextRange item)
        {
            reportItem.Style = new RdlDOM.Style();

            if (item.CharacterFormat.Border.BorderType.ToString() != "None")
            {
                reportItem.Style.Border = new RdlDOM.Border
                {
                    Style = (item.CharacterFormat.Border.BorderType.ToString().Contains("Dash")) ? "Dashed" : (item.CharacterFormat.Border.BorderType.ToString().Contains("Dot")) ? "Dotted" : item.CharacterFormat.Border.BorderType.ToString(),
                    Color = (item.CharacterFormat.Border.Color.Name == "0") ? "Black" : (item.CharacterFormat.Border.Color.Name.StartsWith("ff") && item.CharacterFormat.Border.Color.Name != "ffffff") ? "#" + item.CharacterFormat.Border.Color.Name.Substring(2) : (item.CharacterFormat.Border.Color.Name == "ffffff") ? "#" + item.CharacterFormat.Border.Color.Name : item.CharacterFormat.Border.Color.Name,
                    Width = (item.CharacterFormat.Border.LineWidth.ToString() == "0") ? "0.25pt" : item.CharacterFormat.Border.LineWidth.ToString() + "pt"
                };
            }

            return reportItem;
        }
        internal TextBox CreateTextBox(RectangleF bounds, bool check = true)
        {
            var textBox = new TextBox
            {
                Name = "TextBox" + itemCount++,
                Width = ConvertPointsToInches(bounds.Width),
                Height = ConvertPointsToInches(bounds.Height),
                Top = ConvertPointsToInches(bounds.Top),
                Left = ConvertPointsToInches(bounds.Left)
            };

            if (check)
                lastCreatedTextBoxNameInsideTable = textBox.Name;

            return textBox;
        }

        internal Tablix UpdateTablePosition(RectangleF cellBounds, RectangleF tableBounds, Tablix table)
        {
            table.Top = new RdlDOM.Size(tableBounds.Top - cellBounds.Top);
            table.Left = new RdlDOM.Size(tableBounds.Left - cellBounds.Left);

            return table;
        }

        internal Tablix CreateTablix(WTable table, ReportSectionType reportSection, int columnCount, int rowCount)
        {
            var tableItem = new Tablix
            {
                Name = "Tablix" + itemCount++,
                Height = new RdlDOM.Size(table.Bounds.Height),
                Width = new RdlDOM.Size(table.Bounds.Width),
                Left = new RdlDOM.Size((table.Bounds.Left < 0) ? 0 : table.Bounds.Left),
                Top = new RdlDOM.Size((table.Bounds.Top < 0) ? 0 : table.Bounds.Top),
                DataSetName = "DataSet1",
                TablixBody = new TablixBody()
                {
                    TablixColumns = new TablixColumns(),
                    TablixRows = new TablixRows()
                },
                TablixColumnHierarchy = new TablixColumnHierarchy()
                {
                    TablixMembers = new TablixMembers()
                },
                TablixRowHierarchy = new TablixRowHierarchy()
                {
                    TablixMembers = new TablixMembers(),
                }
            };

            for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                tableItem.TablixBody.TablixColumns.Add(CreateTablixColumn());
                tableItem.TablixColumnHierarchy.TablixMembers.Add(CreateTablixMember());
            }

            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                tableItem.TablixRowHierarchy.TablixMembers.Add(CreateTablixMember());
            }

            return tableItem;
        }

        internal TablixColumn CreateTablixColumn()
        {
            var tablixColumn = new TablixColumn();
            tablixColumn.Width = "1in";

            return tablixColumn;
        }

        internal ReportItem CreateTablixRow(ReportItem reportItem)
        {
            if (reportItem is Tablix)
            {
                (reportItem as Tablix).TablixBody.TablixRows.Add(new TablixRow()
                {
                    Height = "0.25in"
                });
            }

            return reportItem;
        }

        internal TablixMember CreateTablixMember()
        {
            var tablixMember = new TablixMember();

            return tablixMember;
        }

        internal ReportItem CreateTablixCells(ReportItem reportItem, int cellCount, int columnCount, int gridSpan, int cellIndex, int previousCellGridSpan, RectangleF bounds)
        {
            if (reportItem is Tablix)
            {
                var tablixCell = (reportItem as Tablix).TablixBody.TablixRows;

                if (tablixCell.Count != 0)
                {
                    for (int tableCellIndex = tablixCell.Count - 1; tableCellIndex < tablixCell.Count; tableCellIndex++)
                    {
                        if (tablixCell[tableCellIndex].TablixCells == null && cellIndex == 0)
                        {
                            tablixCell[tableCellIndex].TablixCells = new TablixCells();

                            for (int index = 0; index < columnCount; index++)
                            {
                                tablixCell[tableCellIndex].TablixCells.Add(new TablixCell());
                            }

                            for (int currentCellIndex = 0; currentCellIndex < cellCount; currentCellIndex++)
                            {
                                if (currentCellIndex == cellIndex && (gridSpan != previousCellGridSpan || gridSpan == previousCellGridSpan))
                                {
                                    tablixCell[tableCellIndex].TablixCells[previousCellGridSpan].CellContents = (CreateTablixCell(tablixCell[tableCellIndex].TablixCells[currentCellIndex], gridSpan, bounds));
                                }
                            }
                        }
                        else if (tablixCell[tableCellIndex].TablixCells != null && cellIndex > 0)
                        {
                            for (int currentCellIndex = 0; currentCellIndex < cellCount; currentCellIndex++)
                            {
                                if (currentCellIndex == cellIndex && (gridSpan != previousCellGridSpan || gridSpan == previousCellGridSpan))
                                {
                                    tablixCell[tableCellIndex].TablixCells[previousCellGridSpan].CellContents = (CreateTablixCell(tablixCell[tableCellIndex].TablixCells[previousCellGridSpan], gridSpan, bounds));
                                }
                            }
                        }
                    }
                }
            }
            return reportItem;
        }

        internal CellContents CreateTablixCell(TablixCell tablixCell, int gridSpan, RectangleF bounds)
        {
            var cell = new CellContents();
            tablixCell.CellContents = cell;
            tablixCell.CellContents.ReportItem = CreateTextBox(bounds);
            tablixCell.CellContents.ColSpan = gridSpan;
            return cell;
        }

        internal Table CreateTable()
        {
            var table = new Table();
            return table;
        }

        internal RdlDOM.Column CreateColumn(string columnName)
        {
            var column = new RdlDOM.Column();
            column.Name = columnName;
            return column;
        }

        internal RdlDOM.Style AddStyle()
        {
            RdlDOM.Style style = new RdlDOM.Style();
            style.Border = new RdlDOM.Border();
            style.Border.Width = new RdlDOM.Size("1pt");
            style.Border.Style = "None";
            style.Border.Color = "Black";
            return style;
        }

        internal void AddColumn(Tablix tablixItem, string colName)
        {
            if (tablixItem != null)
            {
                TablixColumn col = new TablixColumn();
                col.Width = new RdlDOM.Size("1in");

                if (tablixItem.TablixBody != null)
                {
                    tablixItem.TablixBody.TablixColumns.Add(col);

                    for (int rowIndex = 0; rowIndex < tablixItem.TablixBody.TablixRows.Count; rowIndex++)
                    {
                        CellContents celcontent = new CellContents();
                        celcontent.ReportItem = GetTextBox(colName, rowIndex == 0);
                        TablixCell cell = new TablixCell();
                        cell.CellContents = celcontent;
                        tablixItem.TablixBody.TablixRows[rowIndex].TablixCells.Add(cell);
                    }

                    tablixItem.TablixColumnHierarchy.TablixMembers.Add(new TablixMember());
                }
            }
        }

        internal ReportItem GetTextBox(string name, bool header)
        {
            TextBox textbox = new TextBox();
            textbox.Name = name;

            textbox.Style = new RdlDOM.Style();
            textbox.Style.Border = new RdlDOM.Border();
            textbox.Style.Border.Style = RdlDOM.BorderStyles.Solid.ToString();
            textbox.Style.Border.Color = "#D3D3D3";
            textbox.Paragraphs = new Paragraphs();
            Paragraph paragraph = new Paragraph();
            paragraph.TextRuns = new TextRuns();
            TextRun run = new TextRun();
            textbox.CanGrow = true;

            run.Value = "=Fields!" + name + ".Value";

            run.Style = new RdlDOM.Style();
            paragraph.Style = new RdlDOM.Style();

            if (header)
            {
                run.Value = name;
                run.Style.FontWeight = "Bold";
                run.Style.FontSize = new RdlDOM.Size("11pt");
            }
            paragraph.Style.TextAlign = "Center";
            textbox.Style.VerticalAlign = "Middle";
            paragraph.TextRuns.Add(run);
            textbox.Paragraphs.Add(paragraph);
            textbox.KeepTogether = true;

            return textbox;
        }

        internal DataSource CreateDataSource(string name, string dataProvider, string connectionString)
        {
            var dataSource = new DataSource();
            dataSource.Name = name;
            dataSource.ConnectionProperties = new ConnectionProperties();
            dataSource.ConnectionProperties.DataProvider = dataProvider;
            dataSource.ConnectionProperties.ConnectString = connectionString;
            try
            {
                if (this.dataProvider.ToLower() == "csv")
                {
                    dataSource.ConnectionProperties.EmbeddedData = new EmbeddedData();
                    dataSource.ConnectionProperties.EmbeddedData.Name = GetGUID(this.csvFilePath);
                    dataSource.ConnectionProperties.EmbeddedData.FileType = "CSV";
                    dataSource.ConnectionProperties.EmbeddedData.FileName = this.csvFileName;
                    dataSource.ConnectionProperties.EmbeddedData.Data = GetBaseValue(this.csvFilePath);
                }
            }
            catch (Exception ex)
            {
                LoggerManager.ConfigureLogging();
                LoggerManager.Log.Error("The csv file is opened in another process." + ex.Message);
            }
            return dataSource;
        }

        private string GetBaseValue(string filePath)
        {
            string csvContent = File.ReadAllText(filePath);
            string base64String = ConvertToBase64(csvContent);
            return base64String;
        }

        private string ConvertToBase64(string input)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(input);
            return Convert.ToBase64String(bytes);
        }

        private string GetGUID(string filePath)
        {
            string csvContent = File.ReadAllText(filePath);
            string[] rows = csvContent.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            Guid rowGuid = new Guid();
            foreach (string row in rows)
            {
                rowGuid = Guid.NewGuid();
            }
            return rowGuid.ToString();
        }

        internal DataSet CreateDataSet(string dataSourceName, string dataSetName)
        {
            var dataSet = new DataSet();
            dataSet.Name = dataSetName;
            dataSet.Query = new Query();
            dataSet.Query.DataSourceName = dataSourceName;
            if (this.dataProvider.ToLower() == "csv")
            {
                dataSet.Query.CommandText = "{\"Name\":\"" + this.csvFileName + "\",\"Columns\":[]}";
                dataSet.Query.QueryDesignerState = new QueryDesignerState();
                Table table = new Table()
                {
                    Name = this.csvFileName,
                    Schema = ""
                };
                table.Columns = new List<RdlDOM.Column>();
                table.SchemaLevels = new List<SchemaInfo>();
                table.SchemaLevels.Add(new SchemaInfo()
                {
                    Name = this.csvFileName,
                    SchemaType = SchemaType.Table
                });
                AddColumnInQueryDesignerState(table.Columns);
                dataSet.Query.QueryDesignerState.Tables = new List<Table>();
                dataSet.Query.QueryDesignerState.Tables.Add(table);
            }
            else
            {
                dataSet.Query.CommandText = "SELECT * FROM " + this.csvFileName + ".csv";
            }

            if (dataSet.Fields == null)
            {
                dataSet.Fields = new Fields();
            }

            return dataSet;
        }

        private void AddColumnInQueryDesignerState(List<RdlDOM.Column> column)
        {
            List<string> name = new List<string>();
            try
            {
                using (StreamReader reader = new StreamReader(this.csvFilePath))
                {
                    string headerLine = reader.ReadLine();
                    string[] headers = headerLine.Split(',');

                    while (!reader.EndOfStream)
                    {
                        string line = reader.ReadLine();
                        string[] fields = line.Split(',');
                        int count = 1;
                        string columnName = string.Empty;
                        for (int headerIndex = 0; headerIndex < headers.Length; headerIndex++)
                        {
                            if (name.Contains(headers[headerIndex]))
                            {
                                columnName = headers[headerIndex] + "_" + count;
                                count++;
                            }
                            else if (!name.Contains(headers[headerIndex]))
                            {
                                columnName = headers[headerIndex];
                            }

                            column.Add(new RdlDOM.Column()
                            {
                                Name = columnName,
                                IsDuplicate = "False",
                                IsSelected = "True",
                            });
                            name.Add(headers[headerIndex]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerManager.ConfigureLogging();
                LoggerManager.Log.Error("CSV file not found in the specified path." + ex.Message);
            }
        }

        internal Field CreateField(string fieldName, System.Type type)
        {
            var field = new Field();
            field.Name = string.Join("_", fieldName.Split(' '));
            field.Name = field.Name.Contains('\"') ? field.Name.Replace("\"", "") : field.Name;
            field.TypeName = "System.String";
            field.DataField = fieldName.Contains('\"') ? fieldName.Replace("\"", "") : fieldName;
            return field;
        }

        internal MemoryStream SaveToFile()
        {
            string nameSpace = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
            reportDef.RDLType = RdlDOM.RDLType.RDL2016;

            System.Xml.Serialization.XmlSerializerNamespaces serialize = new System.Xml.Serialization.XmlSerializerNamespaces();
            serialize.Add("rd", "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner");
            XmlSerializer xmlSerializer = new XmlSerializer(typeof(RdlDOM.ReportDefinition), nameSpace);

            MemoryStream memoryStream = new MemoryStream();
            xmlSerializer.Serialize(memoryStream, reportDef, serialize);
            memoryStream.Position = 0;

            return memoryStream;
        }

        internal void RemoveItemFromDOM(string elementName, ReportSectionType reportSection)
        {
            foreach (var item in reportDef.ReportSections)
            {
                if (reportSection == ReportSectionType.Body && item.Body != null && item.Body.ReportItems.Count > 0)
                {
                    item.Body.ReportItems.RemoveAll(x => x.Name == elementName);
                }
                else if (reportSection == ReportSectionType.Header && item.Page != null && item.Page.PageHeader != null && item.Page.PageHeader.ReportItems.Count > 0)
                {
                    item.Page.PageHeader.ReportItems.RemoveAll(x => x.Name == elementName);
                }
                else if (reportSection == ReportSectionType.Footer && item.Page != null && item.Page.PageFooter != null && item.Page.PageFooter.ReportItems.Count > 0)
                {
                    item.Page.PageFooter.ReportItems.RemoveAll(x => x.Name == elementName);
                }
            }
        }

        internal void AddItemToDOM(ReportItem reportItem, ReportSectionType sectionType, object parent = null)
        {
            if (reportItem != null)
            {
                if (sectionType == ReportSectionType.Body)
                {
                    reportDef.ReportSections[0].Body.ReportItems.Add(reportItem);
                }
                else if (sectionType == ReportSectionType.Header)
                {
                    if (reportDef.ReportSections[0].Page == null)
                    {
                        reportDef.ReportSections[0].Page = new Page();
                    }
                    if (reportDef.ReportSections[0].Page.PageHeader == null)
                    {
                        reportDef.ReportSections[0].Page.PageHeader = new PageHeader();
                    }

                    reportDef.ReportSections[0].Page.PageHeader.ReportItems.Add(reportItem);
                }
                else if (sectionType == ReportSectionType.Footer)
                {
                    if (reportDef.ReportSections[0].Page == null)
                    {
                        reportDef.ReportSections[0].Page = new Page();
                    }
                    if (reportDef.ReportSections[0].Page.PageFooter == null)
                    {
                        reportDef.ReportSections[0].Page.PageFooter = new PageFooter();
                    }

                    reportDef.ReportSections[0].Page.PageFooter.ReportItems.Add(reportItem);
                }
                else if (sectionType == ReportSectionType.Container && parent != null && (parent as RdlDOM.Rectangle).ReportItems != null)
                {
                    (parent as RdlDOM.Rectangle).ReportItems.Add(reportItem);
                }
            }
        }

        internal RdlDOM.Rectangle AddRectangleToTableCell(ReportItem reportItem, ReportSectionType sectionType, RdlDOM.Rectangle rectangle, string lastCreatedTextBoxNameInsideTable)
        {
            RdlDOM.Rectangle reportItems = new RdlDOM.Rectangle();

            foreach(var row in (reportItem as Tablix).TablixBody.TablixRows)
            {
                foreach(var cell in row.TablixCells)
                {
                    if (cell.CellContents != null && cell.CellContents.ReportItem.Name == lastCreatedTextBoxNameInsideTable)
                    {
                        cell.CellContents.ReportItem = rectangle;
                        reportItems = rectangle;
                    }
                }
            }

            return reportItems;
        }

        internal void RemoveEmptyTextBox()
        {
            var bodyTextBoxValues = new Dictionary<string, string>();
            var headerTextBoxValues = new Dictionary<string, string>();
            var footerTextBoxValues = new Dictionary<string, string>();

            var bodyTextBoxesToRemove = new HashSet<string>();
            var headerTextBoxesToRemove = new HashSet<string>();
            var footerTextBoxesToRemove = new HashSet<string>();

            reportDef.ReportSections.ForEach(section =>
            {
                if (section != null && section.Body.ReportItems.Count == 1 && !(section.Body.ReportItems[0] is RdlDOM.Rectangle))
                {
                    ProcessSection(section.Body.ReportItems.OfType<TextBox>(), bodyTextBoxValues, bodyTextBoxesToRemove);
                }
                else if (section != null && section.Body.ReportItems.Count == 1 && (section.Body.ReportItems[0] is RdlDOM.Rectangle))
                {
                    bool loopBreak = false;
                    foreach (var rectangle in section.Body.ReportItems.OfType<RdlDOM.Rectangle>())
                    {
                        foreach (var reportItem in rectangle.ReportItems)
                        {
                            if (reportItem is TextBox)
                            {
                                loopBreak = true;
                                ProcessSection(rectangle.ReportItems.OfType<TextBox>(), bodyTextBoxValues, bodyTextBoxesToRemove);
                                break;
                            }
                        }
                        if (loopBreak)
                            break;
                    }
                    RemoveTextBoxInsideTable(section, loopBreak, bodyTextBoxValues, bodyTextBoxesToRemove);
                }
                else if (section != null && section.Body.ReportItems.Count > 1)
                {
                    bool loopBreak = false;
                    foreach (var rectangle in section.Body.ReportItems.OfType<RdlDOM.Rectangle>())
                    {
                        if (rectangle.ReportItems != null)
                        {
                            foreach (var reportItem in rectangle.ReportItems)
                            {
                                loopBreak = true;
                                ProcessSection(rectangle.ReportItems.OfType<TextBox>(), bodyTextBoxValues, bodyTextBoxesToRemove);
                                break;
                            }
                        }
                        if (loopBreak)
                            break;
                    }
                    RemoveTextBoxInsideTable(section, loopBreak, bodyTextBoxValues, bodyTextBoxesToRemove);
                    ProcessSection(section.Body.ReportItems.OfType<TextBox>(), bodyTextBoxValues, bodyTextBoxesToRemove);
                }
                
                if (section.Page.PageHeader != null)
                {
                    ProcessSection(section.Page.PageHeader.ReportItems.OfType<TextBox>(), headerTextBoxValues, headerTextBoxesToRemove);
                }
                if (section.Page.PageFooter != null)
                {
                    ProcessSection(section.Page.PageFooter.ReportItems.OfType<TextBox>(), footerTextBoxValues, footerTextBoxesToRemove);
                }
            });

            RemoveTextBoxesFromBody(bodyTextBoxesToRemove);
            RemoveTextBoxesFromHeader(headerTextBoxesToRemove);
            RemoveTextBoxesFromFooter(footerTextBoxesToRemove);
        }

        private void RemoveTextBoxInsideTable(ReportSection section, bool loopBreak, Dictionary<string, string> bodyTextBoxValues, HashSet<string> bodyTextBoxesToRemove)
        {
            foreach (var table in section.Body.ReportItems.OfType<Tablix>())
            {
                if (table.TablixBody != null && table.TablixBody.TablixRows != null)
                {
                    foreach (var tableRow in table.TablixBody.TablixRows)
                    {
                        foreach (var tableCell in tableRow.TablixCells)
                        {
                            if (tableCell.CellContents != null && tableCell.CellContents.ReportItem is RdlDOM.Rectangle)
                            {
                                loopBreak = true;
                                ProcessSection((tableCell.CellContents.ReportItem as RdlDOM.Rectangle).ReportItems.OfType<TextBox>(), bodyTextBoxValues, bodyTextBoxesToRemove);
                            }
                        }
                    }
                }
            }
        }

        private void ProcessSection(IEnumerable<TextBox> reportItems, Dictionary<string, string> textBoxValues, HashSet<string> textBoxesToRemove)
        {
            reportItems.ToList().ForEach(body =>
            {
                if (body.Paragraphs == null)
                    textBoxesToRemove.Add(body.Name);

                if (body.Paragraphs != null)
                {
                    var runValue = body.Paragraphs
                        .Where(para => para.TextRuns != null)
                        .SelectMany(para => para.TextRuns.Select(run => run.Value))
                        .Aggregate((current, next) => current + next);

                    if (!textBoxValues.ContainsKey(body.Name))
                        textBoxValues.Add(body.Name, runValue);

                    if (string.IsNullOrEmpty(runValue) || runValue.All(char.IsWhiteSpace))
                        textBoxesToRemove.Add(body.Name);
                }
            });
        }

        private void RemoveTextBoxesFromBody(HashSet<string> textBoxesToRemove)
        {
            textBoxesToRemove.ForEach(textBoxName =>
            {
                reportDef.ReportSections.ForEach(section =>
                {
                    section.Body.ReportItems.RemoveAll(body =>
                    {
                        bool removeTextbox = false;
                        if (body is TextBox && body.Name == textBoxName)
                        {
                            foreach (var temp in unremoveTextBox)
                            {
                                if (temp.Key == body.Name && temp.Value)
                                {
                                    removeTextbox = true;
                                }
                            }
                        }
                        return removeTextbox;
                    });
                    foreach (var temp in section.Body.ReportItems)
                    {
                        if ((temp is RdlDOM.Rectangle) && (temp as RdlDOM.Rectangle).ReportItems != null)
                        {
                            (temp as RdlDOM.Rectangle).ReportItems.RemoveAll(body =>
                            {
                                bool removeTextbox = false;
                                if (body is TextBox && body.Name == textBoxName)
                                {
                                    foreach (var temp1 in unremoveTextBox)
                                    {
                                        if (temp1.Key == body.Name && temp1.Value)
                                        {
                                            removeTextbox = true;
                                        }
                                    }
                                }
                                return removeTextbox;
                            });
                        }
                        if ((temp is Tablix) && (temp as Tablix).TablixBody != null && (temp as Tablix).TablixBody.TablixRows != null)
                        {
                            foreach (var tableRow in (temp as Tablix).TablixBody.TablixRows)
                            {
                                foreach (var tableCell in tableRow.TablixCells)
                                {
                                    if (tableCell.CellContents != null && tableCell.CellContents.ReportItem is RdlDOM.Rectangle)
                                    {
                                        (tableCell.CellContents.ReportItem as RdlDOM.Rectangle).ReportItems.RemoveAll(body =>
                                        {
                                            bool removeTextbox = false;
                                            if (body is TextBox && body.Name == textBoxName)
                                            {
                                                foreach (var temp1 in unremoveTextBox)
                                                {
                                                    if (temp1.Key == body.Name && temp1.Value)
                                                    {
                                                        removeTextbox = true;
                                                    }
                                                }
                                            }
                                            return removeTextbox;
                                        });
                                    }
                                }
                            }
                        }
                    }
                });
            });
        }

        private void RemoveTextBoxesFromHeader(HashSet<string> textBoxesToRemove)
        {
            textBoxesToRemove.ForEach(textBoxName =>
            {
                reportDef.ReportSections.ForEach(section =>
                {
                    section.Page.PageHeader.ReportItems.RemoveAll(body => body is TextBox && body.Name == textBoxName);
                });
            });
        }

        private void RemoveTextBoxesFromFooter(HashSet<string> textBoxesToRemove)
        {
            textBoxesToRemove.ForEach(textBoxName =>
            {
                reportDef.ReportSections.ForEach(section =>
                {
                    section.Page.PageFooter.ReportItems.RemoveAll(body => body is TextBox && body.Name == textBoxName);
                });
            });
        }
    }

    internal class TablixRowValues
    {
        public string TextBoxName { get; set; }
        public string TextBoxValue { get; set; }
    }

    internal enum ReportSectionType
    {
        Body,
        Header,
        Footer,
        Container
    }
}
