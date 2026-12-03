namespace WordToRDL
{
    using BoldReports.RDL.DOM;
    using Syncfusion.DocIO.DLS;
    using System.Drawing;
    using System.IO;
    using Rectangle = BoldReports.RDL.DOM.Rectangle;

    /// <summary>
    /// Class to convert word DOM to RDL DOM.
    /// </summary>
    internal class WordToRdlConverter
    {
        RDLHelper rdlHelper = null;
        bool isNewParagraph = false;
        bool isFieldBegin = false;
        bool isTablixCellHasTextBox = false;
        bool isShapePresentInsideTableCell = false;
        bool isNewParaInsideTableCell = false;
        bool isSameCellElement = false;
        string mainTextBoxName = string.Empty;
        int currentCellCount = 0;
        RectangleF previousElementBoundsValue;
        RectangleF tablixCellBoundsValue;
        Rectangle childReportItemCopy = null;
        ReportItem childTextBoxCopy = null;
        Rectangle childreportItem = null;
        TextBox hyperLinkTextBoxCopy = null;

        #region Methods
        /// <summary>
        /// Convert word DOM to RDL DOM.
        /// </summary>
        /// <param name="document">Document instance to convert RDL DOM</param>
        internal MemoryStream Convert(WordDocument document, string wordFileName, string dataProvider, string connectionString, string csvFilePath, bool isDBPresent)
        {
            rdlHelper = new RDLHelper(wordFileName, connectionString, dataProvider, csvFilePath, isDBPresent);
            IterateDocument(document);
            return rdlHelper.SaveToFile();
        }
        /// <summary>
        /// Iterate document child entities.
        /// </summary>
        /// <param name="document"></param>
        private void IterateDocument(WordDocument document)
        {
            ITextBody header = GetHeaderBody(document);
            ITextBody footer = GetFooterBody(document);
            // Iterates Header text body in the document.
            if (header != null)
            {
                IterateTextBody(header, null, ReportSectionType.Header, false, false);
            }
            // Iterates through each section in the document.
            int check = 0;
            foreach (WSection section in document.Sections)
            {
                check++;
                if (check == 1)
                {
                    rdlHelper.UpdateBodyHeight(section.Document.BuiltinDocumentProperties.PageCount, section.PageSetup.PageSize.Height, section.PageSetup.PageSize.Width);
                }
                rdlHelper.UpdatePageWidthHeight(section.PageSetup.PageSize);
                IterateTextBody(section.Body, null, ReportSectionType.Body, false, false);
            }

            // Iterates footer text body in the document.
            if (footer != null)
            {
                IterateTextBody(footer, null, ReportSectionType.Footer, false, false);
            }
            rdlHelper.RemoveEmptyTextBox();
        }
        /// <summary>
        /// Gets the footer text body.
        /// </summary>
        /// <param name="document"></param>
        private ITextBody GetFooterBody(WordDocument document)
        {
            WHeadersFooters headersFooters = document.Sections[0].HeadersFooters;
            if (headersFooters.FirstPageFooter.Bounds != RectangleF.Empty)
            {
                if (headersFooters.FirstPageFooter.ChildEntities.Count != 0)
                {
                    rdlHelper.footerHeight = headersFooters.FirstPageFooter.Bounds.Height;
                    rdlHelper.CreateFooter(headersFooters.FirstPageFooter.Bounds);
                    return headersFooters.FirstPageFooter;
                }
            }
            else if (headersFooters.OddFooter.Bounds != RectangleF.Empty)
            {
                if (headersFooters.OddFooter.ChildEntities.Count != 0)
                {
                    rdlHelper.footerHeight = headersFooters.OddFooter.Bounds.Height;
                    rdlHelper.CreateFooter(headersFooters.OddFooter.Bounds);
                    return headersFooters.OddFooter;
                }
            }
            else if (headersFooters.EvenFooter.Bounds != RectangleF.Empty)
            {
                if (headersFooters.EvenFooter.ChildEntities.Count != 0)
                {
                    rdlHelper.footerHeight = headersFooters.EvenFooter.Bounds.Height;
                    rdlHelper.CreateFooter(headersFooters.EvenFooter.Bounds);
                    return headersFooters.EvenFooter;
                }
            }
            else
            {
                if (headersFooters.Footer.ChildEntities.Count != 0)
                {
                    rdlHelper.footerHeight = headersFooters.Footer.Bounds.Height;
                    rdlHelper.CreateFooter(headersFooters.Footer.Bounds);
                    return headersFooters.Footer;
                }
            }
            return null;
        }
        /// <summary>
        /// Gets the header text body.
        /// </summary>
        /// <param name="document"></param>
        private ITextBody GetHeaderBody(WordDocument document)
        {
            WHeadersFooters headersFooters = document.Sections[0].HeadersFooters;
            if (headersFooters.FirstPageHeader.Bounds != RectangleF.Empty)
            {
                if (headersFooters.FirstPageHeader.ChildEntities.Count != 0)
                {
                    rdlHelper.headerHeight = headersFooters.FirstPageHeader.Bounds.Height;
                    rdlHelper.CreateHeader(headersFooters.FirstPageHeader.Bounds);
                    return headersFooters.FirstPageHeader;
                }
            }
            else if (headersFooters.OddHeader.Bounds != RectangleF.Empty)
            {
                if (headersFooters.OddHeader.ChildEntities.Count != 0)
                {
                    rdlHelper.headerHeight = headersFooters.OddHeader.Bounds.Height;
                    rdlHelper.CreateHeader(headersFooters.OddHeader.Bounds);
                    return headersFooters.OddHeader;
                }
            }
            else if (headersFooters.EvenHeader.Bounds != RectangleF.Empty)
            {
                if (headersFooters.EvenHeader.ChildEntities.Count != 0)
                {
                    rdlHelper.headerHeight = headersFooters.EvenHeader.Bounds.Height;
                    rdlHelper.CreateHeader(headersFooters.EvenHeader.Bounds);
                    return headersFooters.EvenHeader;
                }
            }
            else
            {
                if (headersFooters.Header.ChildEntities.Count != 0)
                {
                    rdlHelper.headerHeight = headersFooters.Header.Bounds.Height;
                    rdlHelper.CreateHeader(headersFooters.Header.Bounds);
                    return headersFooters.Header;
                }
            }
            return null;
        }

        /// <summary>
        /// Iterate body and convert into RDL DOM
        /// </summary>
        private void IterateTextBody(ITextBody body, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            isShapePresentInsideTableCell = false;
            isNewParaInsideTableCell = false;
            for (int childElementIndex = 0; childElementIndex < body.ChildEntities.Count; childElementIndex++)
            {
                if (reportItem is Tablix && !isShapePresentInsideTableCell)
                {
                    if ((body.ChildEntities[childElementIndex] is WParagraph))
                    {
                        for (int childEntityIndex = 0; childEntityIndex < (body.ChildEntities[childElementIndex] as WParagraph).ChildEntities.Count; childEntityIndex++)
                        {
                            var childElements = (body.ChildEntities[childElementIndex] as WParagraph);
                            if (childElements.ChildEntities.Count != 0 && (childElements.ChildEntities[childEntityIndex] is Syncfusion.DocIO.DLS.Shape || childElements.ChildEntities[childEntityIndex] is WPicture || childElements.ChildEntities[childEntityIndex] is WTextBox))
                            {
                                Rectangle rectangle = rdlHelper.CreateRectangle();
                                childreportItem = rdlHelper.AddRectangleToTableCell(reportItem, reportSection, rectangle, rdlHelper.lastCreatedTextBoxNameInsideTable);
                                childReportItemCopy = childreportItem;
                                isShapePresentInsideTableCell = true;
                                isNewParaInsideTableCell = true;
                                break;
                            }
                        }
                    }
                }
                if (isShapePresentInsideTableCell)
                    break;
            }

            for (int childEntityIndex = 0; childEntityIndex < body.ChildEntities.Count; childEntityIndex++)
            {
                TextBodyItem bodyItem = body.ChildEntities[childEntityIndex] as TextBodyItem;
                switch (bodyItem.EntityType)
                {
                    case EntityType.Paragraph:
                        WParagraph paragraph = (bodyItem as WParagraph);
                        IterateParagraph(paragraph, reportItem, reportSection, isRectangle, removeTextBox);
                        break;
                    case EntityType.Table:
                        WTable table = (bodyItem as WTable);
                        IterateTable(table, reportItem, reportSection);
                        break;
                }
                hyperLinkTextBoxCopy = null;
            }
            childTextBoxCopy = null;
            childreportItem = null;
            isShapePresentInsideTableCell = false;
            isNewParaInsideTableCell = false;
        }
        /// <summary>
        /// Iterate the paragraph and get it properties.
        /// </summary>
        /// <param name="paragraph"></param>
        private void IterateParagraph(WParagraph paragraph, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            isNewParagraph = true;
            // Para properties
            RectangleF paragraphBounds = paragraph.Bounds;
            string text = paragraph.Text;
            HorizontalAlignment alignment = paragraph.ParagraphFormat.HorizontalAlignment;
            //Paragraph child entities iteration
            IterateParagraphItems(paragraph,(paragraph.ChildEntities as ParagraphItemCollection), reportItem, reportSection, isRectangle, removeTextBox);
        }
        /// <summary>
        /// Iterate the paragraph items and get it properties.
        /// </summary>
        private void IterateParagraphItems(WParagraph paragraph, ParagraphItemCollection paragraphItems, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            BoldReports.RDL.DOM.ListStyle listFormatType = BoldReports.RDL.DOM.ListStyle.None;
            float[] paragraphTabSpaceValue = new float[paragraph.ParagraphFormat.Tabs.Count];

            if (paragraph.ParagraphFormat.Tabs.Count != 0)
            {
                for (int tabIndex = 0; tabIndex < paragraph.ParagraphFormat.Tabs.Count; tabIndex++)
                {
                    paragraphTabSpaceValue[tabIndex] = paragraph.ParagraphFormat.Tabs[tabIndex].Position;
                }
            }

            int listLevel = 0;

            if (paragraphItems.Count == 0 && reportItem is Tablix table)
            {
                var tablixRow = table.TablixBody.TablixRows;

                if (tablixRow.Count != 0)
                {
                    for (int rowIndex = tablixRow.Count - 1; rowIndex < tablixRow.Count; rowIndex++)
                    {
                        foreach (var cells in tablixRow[rowIndex].TablixCells)
                        {
                            if (cells.CellContents != null && cells.CellContents.ReportItem.Name == rdlHelper.lastCreatedTextBoxNameInsideTable)
                            {
                                rdlHelper.UpdateEmptyParagraph((cells.CellContents.ReportItem as TextBox), isNewParagraph, paragraph);
                            }
                        }
                    }
                }
            }

            if (paragraphItems.Count == 0 && reportItem is TextBox textbox && (paragraph.OwnerTextBody.Owner is WTextBox) && mainTextBoxName == (paragraph.OwnerTextBody.Owner as WTextBox).Name)
            {
                rdlHelper.UpdateEmptyParagraph(textbox, isNewParagraph, paragraph);
            }

            if (paragraph.ListFormat.ListType.ToString() != "NoList")
            {
                listFormatType = (paragraph.ListFormat.ListType.ToString() == "Bulleted" ? BoldReports.RDL.DOM.ListStyle.Bulleted : paragraph.ListFormat.ListType.ToString() == "Numbered" ? BoldReports.RDL.DOM.ListStyle.Numbered : BoldReports.RDL.DOM.ListStyle.None);
                listLevel = paragraph.ListFormat.CurrentListLevel.StartAt;
            }

            string previousShapeName = string.Empty;
            bool isImagePresent = false;
            bool ignoreTextBox = false;
            ReportItem newtextbox = null;
            if (childReportItemCopy != null)
            {
                childreportItem = childReportItemCopy;
            }
            bool isHyperLink = false;
            bool isHyperLinkImage = false;
            string hyperLinkText = string.Empty;
            string hyperLinkUrl = string.Empty;
            int isTabCount = 0;

            for (int paraIndex = 0; paraIndex < paragraphItems.Count; paraIndex++)
            {
                IParagraphItem item = paragraphItems[paraIndex];
                var entityType = item.EntityType;

                if (item is WTextBox)
                {
                    int imageElementsPresent = 0;
                    int emptyChildCount = 0;
                    int totalChildEntityCount = (item as WTextBox).ChildEntities.Count;
                    foreach (var child in (item as WTextBox).ChildEntities)
                    {
                        if (child is WParagraph)
                        {
                            foreach (var picture in (child as WParagraph).ChildEntities)
                            {
                                if (picture is WPicture)
                                {
                                    isImagePresent = true;
                                    imageElementsPresent++;
                                    entityType = EntityType.Shape;
                                }
                            }
                            if ((child as WParagraph).ChildEntities.Count == 0)
                            {
                                emptyChildCount++;
                            }
                        }
                    }

                    if (imageElementsPresent == 1 && (emptyChildCount == (totalChildEntityCount - imageElementsPresent)))
                    {
                        isImagePresent = false;
                        ignoreTextBox = true;
                        entityType = item.EntityType;
                    }
                }

                if (IsSkipParagraphItem(item))
                    continue;
                switch (entityType)
                {
                    case EntityType.TextRange:
                        {
                            string charStyleName = string.Empty;
                            if (item is WTextRange)
                            {
                                charStyleName = (item as WTextRange).CharacterFormat.CharStyleName;
                            }
                            float tabspacevalue = 0;
                            bool isTabSpace = false;
                            if ((item as WTextRange).IsTab)
                            {
                                if (paragraphTabSpaceValue.Length != 0 && paragraphTabSpaceValue.Length > isTabCount)
                                {
                                    var previousSibling = ((item as WTextRange).PreviousSibling as WTextRange);
                                    var nextSibling = ((item as WTextRange).NextSibling as WTextRange);
                                    tabspacevalue = paragraphTabSpaceValue[isTabCount] / 36;
                                    isTabSpace = ((previousSibling != null && previousSibling.Text != string.Empty) || (nextSibling != null && nextSibling.Text != string.Empty)) ? true : false;
                                    LoggerManager.ConfigureLogging();
                                    LoggerManager.Log.Info("Tab space used in this document which may not be accurate as same as in word file. Kindly modify the space which is required");
                                }
                                isTabCount++;
                            }
                            if (reportItem == null || ((reportItem as TextBox) == null && (item is WTextRange) && !(reportItem is Tablix) && !isRectangle && !isShapePresentInsideTableCell))
                            {
                                if (!isHyperLinkImage)
                                {
                                    reportItem = rdlHelper.CreateDefaultItem(item.EntityType, paragraph.Bounds, item, reportSection);
                                    reportItem = rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }
                            }
                            else if (reportItem != null && isRectangle)
                            {
                                if (isNewParagraph && newtextbox == null && !isHyperLinkImage)
                                {
                                    RectangleF bounds = paragraph.Bounds;
                                    bounds.X -= previousElementBoundsValue.X;
                                    bounds.Y -= previousElementBoundsValue.Y;
                                    newtextbox = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    reportItem = rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                    rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, reportItem);
                                }
                                rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                            }
                            else if (reportItem != null && isShapePresentInsideTableCell)
                            {
                                if (isNewParaInsideTableCell && newtextbox == null && !isHyperLinkImage)
                                {
                                    RectangleF bounds = paragraph.Bounds;
                                    bounds.X -= tablixCellBoundsValue.X;
                                    bounds.Y -= tablixCellBoundsValue.Y;
                                    newtextbox = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    reportItem = rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                    rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, childreportItem);
                                }
                                rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), isNewParaInsideTableCell, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                            }

                            if (reportItem is Tablix tablix)
                            {
                                bool isParentTextBox = false;
                                if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTextBody && (item.Owner.Owner as WTextBody).Owner is WTextBox)
                                {
                                    isParentTextBox = true;
                                }
                                else if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTableCell && isTablixCellHasTextBox)
                                {
                                    if (hyperLinkTextBoxCopy == null && (isHyperLink || charStyleName != "Hyperlink"))
                                    {
                                        RectangleF paragraphBounds = paragraph.Bounds;
                                        paragraphBounds.X -= tablixCellBoundsValue.X;
                                        paragraphBounds.Y -= tablixCellBoundsValue.Y;
                                        TextBox newTextBox = rdlHelper.CreateTextBox(paragraphBounds, false);
                                        hyperLinkTextBoxCopy = newTextBox;
                                        rdlHelper.AddItemToDOM(newTextBox, ReportSectionType.Container, childreportItem);
                                    }
                                    rdlHelper.UpdateParagraph(item, (hyperLinkTextBoxCopy as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                }

                                if (isParentTextBox && childTextBoxCopy != null)
                                {
                                    rdlHelper.UpdateParagraph(item, (childTextBoxCopy as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                }
                                else if (!isParentTextBox && !isTablixCellHasTextBox)
                                {
                                    var tablixRow = tablix.TablixBody.TablixRows;

                                    for (int rowIndex = tablixRow.Count - 1; rowIndex < tablixRow.Count; rowIndex++)
                                    {
                                        for (int cellIndex = currentCellCount; cellIndex < tablixRow[rowIndex].TablixCells.Count; cellIndex++)
                                        {
                                            var cellContents = tablixRow[rowIndex].TablixCells[cellIndex].CellContents;
                                            if (cellContents != null && cellContents.ReportItem.Name == rdlHelper.lastCreatedTextBoxNameInsideTable)
                                            {
                                                rdlHelper.UpdateParagraph(item, (cellContents.ReportItem as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                            }

                                            if (cellContents != null && cellContents.ReportItem != null && cellContents.ReportItem is Rectangle)
                                            {
                                                foreach (var childItems in (cellContents.ReportItem as Rectangle).ReportItems)
                                                {
                                                    if (childItems is TextBox)
                                                    {
                                                        rdlHelper.UpdateParagraph(item, (childItems as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            else if (!isRectangle)
                            {
                                rdlHelper.UpdateParagraph(item, (reportItem as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                            }

                            break;
                        }
                    case EntityType.AutoShape:
                    case EntityType.Shape:
                        {
                            if(item is Syncfusion.DocIO.DLS.Shape)
                            {
                                Syncfusion.DocIO.DLS.Shape shape = item as Syncfusion.DocIO.DLS.Shape;

                                if (reportItem != null && reportItem is Tablix && isShapePresentInsideTableCell)
                                {
                                    RectangleF bounds = shape.Bounds;
                                    bounds.X -= tablixCellBoundsValue.X;
                                    bounds.Y -= tablixCellBoundsValue.Y;
                                    var newShape = rdlHelper.CreateDefaultItem(EntityType.Shape, bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(newShape, ReportSectionType.Container, childreportItem);
                                }

                                if ((previousShapeName != string.Empty || reportItem == null || !(reportItem is Tablix)) && !isShapePresentInsideTableCell)
                                {
                                    reportItem = rdlHelper.CreateDefaultItem(EntityType.Shape, shape.Bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }

                                //IterateTextBody(shape.TextBody, reportItem, reportSection);
                            }
                            else if (isImagePresent && item is WTextBox)
                            {
                                previousElementBoundsValue = (item as WTextBox).Bounds;
                                if (previousShapeName != string.Empty || reportItem == null || !(reportItem is Tablix))
                                {
                                    reportItem = rdlHelper.ChangeTextBoxToRectangle((item as WTextBox).Bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }

                                WTextBox textBox = item as WTextBox;
                                IterateTextBody(textBox.TextBoxBody, reportItem, reportSection, isImagePresent, false);
                            }
                            break;
                        }
                    case EntityType.GroupShape:
                        if (item is GroupShape)
                        {
                            GroupShape shape = item as GroupShape;
                            IterateChildShapes(shape.ChildShapes, reportItem, reportSection);
                        }
                        break;
                    case EntityType.TextBox:
                        {
                            mainTextBoxName = (item as WTextBox).Name;
                            if (reportItem == null)
                            {
                                reportItem = rdlHelper.CreateDefaultItem(EntityType.TextBox, (item as WTextBox).Bounds, item, reportSection);
                                reportItem = rdlHelper.UpdateTextBoxProperties(reportItem, (item as WTextBox));
                                rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                bool noLine = ((!(item as WTextBox).TextBoxFormat.NoLine) && ((item as WTextBox).TextBoxFormat.LineColor.Name.Contains("ffffff") || (item as WTextBox).TextBoxFormat.LineColor.Name == "0")) ? true : (item as WTextBox).TextBoxFormat.NoLine;
                                rdlHelper.unremoveTextBox.Add(reportItem.Name, noLine);
                            }
                            else if (reportItem != null && reportItem is Tablix)
                            {
                                RectangleF textBoxBounds = (item as WTextBox).Bounds;
                                textBoxBounds.X -= tablixCellBoundsValue.X;
                                textBoxBounds.Y -= tablixCellBoundsValue.Y;
                                var childTextBox = rdlHelper.CreateDefaultItem(EntityType.TextBox, textBoxBounds, item, reportSection);
                                childTextBox = rdlHelper.UpdateTextBoxProperties(childTextBox, (item as WTextBox));
                                rdlHelper.AddItemToDOM(childTextBox, ReportSectionType.Container, childreportItem);
                                childTextBoxCopy = childTextBox;
                                isTablixCellHasTextBox = true;
                                bool noLine = ((!(item as WTextBox).TextBoxFormat.NoLine) && ((item as WTextBox).TextBoxFormat.LineColor.Name.Contains("ffffff") || (item as WTextBox).TextBoxFormat.LineColor.Name == "0")) ? true : (item as WTextBox).TextBoxFormat.NoLine;
                                rdlHelper.unremoveTextBox.Add(childTextBox.Name, noLine);
                                isSameCellElement = true;
                            }

                            WTextBox textBox = item as WTextBox;
                            mainTextBoxName = textBox.Name;
                            IterateTextBody(textBox.TextBoxBody, reportItem, reportSection, false, ignoreTextBox);
                            reportItem = null;
                            break;
                        }
                    case EntityType.Picture:
                        {
                            if (removeTextBox)
                                reportItem = null;

                            if ((item as WPicture).AlternativeText != null && ((item as WPicture).AlternativeText.Split(':')[0].ToLower().Contains("matrixbarcode") || (item as WPicture).AlternativeText.Split(':')[0].ToLower().Contains("barcode")))
                            {
                                string barcodeType = ((item as WPicture).AlternativeText.Split(':')[0].ToLower().Contains("matrixbarcode")) ? "matrixbarcode" : "barcode";
                                if (reportItem == null)
                                {
                                    reportItem = rdlHelper.CreateCustomReportItem((item as WPicture).Bounds, item, reportSection, barcodeType);
                                    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }
                                else if (reportItem != null && isRectangle)
                                {
                                    RectangleF bounds = (item as WPicture).Bounds;
                                    bounds.X -= previousElementBoundsValue.X;
                                    bounds.Y -= previousElementBoundsValue.Y;
                                    var image = rdlHelper.CreateCustomReportItem(bounds, item, reportSection, barcodeType);
                                    rdlHelper.AddItemToDOM(image, ReportSectionType.Container, reportItem);
                                }
                            }
                            else {
                                if (reportItem == null)
                                {
                                    reportItem = rdlHelper.CreateDefaultItem(item.EntityType, (item as WPicture).Bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }
                                else if (reportItem != null && isRectangle)
                                {
                                    RectangleF bounds = (item as WPicture).Bounds;
                                    bounds.X -= previousElementBoundsValue.X;
                                    bounds.Y -= previousElementBoundsValue.Y;
                                    var image = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(image, ReportSectionType.Container, reportItem);
                                }
                                else if (reportItem != null && (isShapePresentInsideTableCell || isSameCellElement))
                                {
                                    RectangleF bounds = (item as WPicture).Bounds;
                                    if (reportItem is Tablix || isSameCellElement)
                                    {
                                        bounds.X -= tablixCellBoundsValue.X;
                                        bounds.Y -= tablixCellBoundsValue.Y;
                                    }
                                    var image = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    if (!isSameCellElement)
                                        rdlHelper.AddItemToDOM(image, ReportSectionType.Container, childreportItem);
                                    else
                                        rdlHelper.AddItemToDOM(image, ReportSectionType.Container, childReportItemCopy);
                                }
                            }
                            
                            break;
                        }
                    case EntityType.Field:
                        {
                            WField field = item as WField;
                            // Properties for hyperlink field
                            if (field.FieldType == Syncfusion.DocIO.FieldType.FieldHyperlink)
                            {
                                Hyperlink hyperlink = new Hyperlink(field);
                                if (hyperlink != null)
                                {
                                    isHyperLink = true;
                                }
                                if (hyperlink.Type == HyperlinkType.Bookmark)
                                {
                                    string bookmarkName = hyperlink.BookmarkName;
                                }
                                else if (hyperlink.Type == HyperlinkType.FileLink)
                                {
                                    string filePath = hyperlink.FilePath;
                                }
                                else if (hyperlink.Type == HyperlinkType.WebLink)
                                {
                                    hyperLinkUrl = hyperlink.Uri;
                                    if (hyperlink.TextToDisplay != null)
                                        hyperLinkText = hyperlink.TextToDisplay;
                                    else if (hyperlink.PictureToDisplay != null)
                                        isHyperLinkImage = true;
                                }
                            }
                            else if(field.FieldType == Syncfusion.DocIO.FieldType.FieldShape)
                                isFieldBegin = true;

                            break;
                        }
                    case EntityType.MergeField:
                        {
                            string charStyleName = string.Empty;
                            if (item is WTextRange)
                            {
                                charStyleName = (item as WTextRange).CharacterFormat.CharStyleName;
                            }
                            if (reportItem == null || ((reportItem as TextBox) == null && (item is WTextRange) && !(reportItem is Tablix) && !isRectangle && !isShapePresentInsideTableCell))
                            {
                                reportItem = rdlHelper.CreateDefaultItem(item.EntityType, item.OwnerParagraph.Bounds, item, reportSection);
                                rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                            }
                            else if (reportItem != null && isRectangle)
                            {
                                if (isNewParagraph && newtextbox == null && !isHyperLinkImage)
                                {
                                    RectangleF bounds = paragraph.Bounds;
                                    bounds.X -= previousElementBoundsValue.X;
                                    bounds.Y -= previousElementBoundsValue.Y;
                                    newtextbox = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, reportItem);
                                }
                                rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                            }
                            else if (reportItem != null && isShapePresentInsideTableCell)
                            {
                                if (isNewParaInsideTableCell && newtextbox == null && !isHyperLinkImage)
                                {
                                    RectangleF bounds = paragraph.Bounds;
                                    bounds.X -= tablixCellBoundsValue.X;
                                    bounds.Y -= tablixCellBoundsValue.Y;
                                    newtextbox = rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                    rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, childreportItem);
                                }
                                rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), isNewParaInsideTableCell, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                            }

                            if (reportItem is Tablix tablix)
                            {
                                bool isParentTextBox = false;
                                if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTextBody && (item.Owner.Owner as WTextBody).Owner is WTextBox)
                                {
                                    isParentTextBox = true;
                                }
                                else if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTableCell && isTablixCellHasTextBox)
                                {
                                    if (hyperLinkTextBoxCopy == null && (isHyperLink || charStyleName != "Hyperlink"))
                                    {
                                        RectangleF paragraphBounds = paragraph.Bounds;
                                        paragraphBounds.X -= tablixCellBoundsValue.X;
                                        paragraphBounds.Y -= tablixCellBoundsValue.Y;
                                        BoldReports.RDL.DOM.TextBox newTextBox = rdlHelper.CreateTextBox(paragraphBounds, false);
                                        hyperLinkTextBoxCopy = newTextBox;
                                        rdlHelper.AddItemToDOM(newTextBox, ReportSectionType.Container, childreportItem);
                                    }
                                    rdlHelper.UpdateParagraph(item, (hyperLinkTextBoxCopy as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                }

                                if (isParentTextBox && childTextBoxCopy != null)
                                {
                                    rdlHelper.UpdateParagraph(item, (childTextBoxCopy as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                }
                                else if (!isParentTextBox && !isTablixCellHasTextBox)
                                {
                                    var tablixRow = tablix.TablixBody.TablixRows;

                                    for (int rowIndex = tablixRow.Count - 1; rowIndex < tablixRow.Count; rowIndex++)
                                    {
                                        for (int cellIndex = currentCellCount; cellIndex < tablixRow[rowIndex].TablixCells.Count; cellIndex++)
                                        {
                                            var cellContents = tablixRow[rowIndex].TablixCells[cellIndex].CellContents;
                                            if (cellContents != null && cellContents.ReportItem.Name == rdlHelper.lastCreatedTextBoxNameInsideTable)
                                            {
                                                rdlHelper.UpdateParagraph(item, (cellContents.ReportItem as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                                            }

                                            if (cellContents != null && cellContents.ReportItem != null && cellContents.ReportItem is Rectangle)
                                            {
                                                foreach (var childItems in (cellContents.ReportItem as Rectangle).ReportItems)
                                                {
                                                    if (childItems is TextBox)
                                                    {
                                                        rdlHelper.UpdateParagraph(item, (childItems as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            else if (!isRectangle)
                            {
                                rdlHelper.UpdateParagraph(item, (reportItem as TextBox), isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                            }

                            isFieldBegin = true;
                            break;
                        }
                    case EntityType.FieldMark:
                        if ((item as WFieldMark).Type == FieldMarkType.FieldSeparator)
                        {
                            isHyperLink = false;
                            isHyperLinkImage = false;
                        }
                        break;
                }

                isNewParagraph = false;
            }
        }

        /// <summary>
        /// Iterate the child shapes.
        /// </summary>
        /// <param name="childShapes"></param>
        /// <param name="reportItem"></param>
        /// <param name="reportSection"></param>
        private void IterateChildShapes(ChildShapeCollection childShapes, ReportItem reportItem, ReportSectionType reportSection)
        {
            foreach (ChildShape childShape in childShapes)
            {
                if (childShape is ChildGroupShape)
                {
                    IterateChildShapes((childShape as ChildGroupShape).ChildShapes, reportItem, reportSection);
                }
                //else if (childShape is ChildShape)
                //{
                    //AutoShapeType shapeType = childShape.AutoShapeType;
                    //if (reportItem == null)
                    //{
                    //    reportItem = rdlHelper.CreateDefaultItem(EntityType.Shape, shape.Bounds, item, reportSection);
                    //    rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                    //}
                    //IterateTextBody((childShape as ChildShape).TextBody, reportItem, reportSection);
                //}
            }
        }

        /// <summary>
        /// Determines whether to skip the non renderable paragraph items. 
        /// </summary>
        /// <param name="item"></param>
        /// <returns></returns>
        private bool IsSkipParagraphItem(IParagraphItem item)
        {
            if ((item is WFieldMark) && (item as WFieldMark).Type == FieldMarkType.FieldEnd)
            {
                isFieldBegin = false;
                return true;
            }
            else if (isFieldBegin)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Iterates through the Table.
        /// </summary>
        private void IterateTable(WTable table, ReportItem reportItem, ReportSectionType reportSection)
        {
            table.UpdateGridSpan();
            RectangleF tableBounds = table.Bounds;
            int columnCount = table.TableGrid.Count;
            int rowCount = table.Rows.Count;
            bool isChildTable = false;
            Tablix childTable = null;
            Rectangle childreportItem = null;
            RectangleF childTableBounds = new RectangleF();

            if (reportItem == null)
            {
                reportItem = rdlHelper.CreateTablix(table, reportSection, columnCount, rowCount);
                rdlHelper.AddItemToDOM(reportItem, reportSection, null);
            }
            else if (reportItem != null && reportItem is Tablix)
            {
                isChildTable = true;
                Rectangle rectangle = rdlHelper.CreateRectangle();
                childreportItem = rdlHelper.AddRectangleToTableCell(reportItem, reportSection, rectangle, rdlHelper.lastCreatedTextBoxNameInsideTable);
                childTable = rdlHelper.CreateTablix(table, reportSection, columnCount, rowCount);
                childTableBounds = table.Bounds;
                rdlHelper.AddItemToDOM(childTable, ReportSectionType.Container, childreportItem);
            }

            var temp = (!isChildTable) ? reportItem : childTable;

            foreach (WTableRow tableRow in table.Rows)
            {
                rdlHelper.CreateTablixRow(temp);
                int cellIndex = 0;
                int previousCellGridSpan = 0;
                currentCellCount = 0;
                foreach (WTableCell cell in tableRow.Cells)
                {
                    childReportItemCopy = null;
                    isTablixCellHasTextBox = false;
                    tablixCellBoundsValue = cell.Bounds;
                    isSameCellElement = true;
                    if (isChildTable)
                    {
                        temp = rdlHelper.UpdateTablePosition(cell.Bounds, childTableBounds, childTable);
                    }
                    rdlHelper.CreateTablixCells(temp, tableRow.Cells.Count, columnCount, cell.GridSpan, cellIndex, previousCellGridSpan, cell.Bounds);
                    IterateTextBody(cell, temp, reportSection, false, false);
                    previousCellGridSpan += cell.GridSpan;
                    cellIndex++;
                    currentCellCount++;
                    isSameCellElement = false;
                }
            }

            rdlHelper.UpdateTablixStyleProperties(table, (reportItem as Tablix));
        }
        #endregion
    }
}
