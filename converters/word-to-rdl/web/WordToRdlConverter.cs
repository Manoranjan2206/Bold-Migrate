namespace WordToRDL
{
    using BoldReports.RDL.DOM;
    using Syncfusion.DocIO.DLS;
    using Syncfusion.Drawing;
    using System.IO;
    using Rectangle = BoldReports.RDL.DOM.Rectangle;

    /// <summary>
    /// Class to convert word DOM to RDL DOM.
    /// </summary>
    internal class WordToRdlConverter
    {
        #region Fields

        private RDLHelper _rdlHelper = null;
        private bool _isNewParagraph = false;
        private bool _isFieldBegin = false;
        private bool _isTablixCellHasTextBox = false;
        private bool _isShapePresentInsideTableCell = false;
        private bool _isNewParaInsideTableCell = false;
        private bool _isSameCellElement = false;
        private string _mainTextBoxName = string.Empty;
        private int _currentCellCount = 0;
        private RectangleF _previousElementBoundsValue;
        private RectangleF _tablixCellBoundsValue;
        private Rectangle _childReportItemCopy = null;
        private ReportItem _childTextBoxCopy = null;
        private Rectangle _childreportItem = null;
        private TextBox _hyperLinkTextBoxCopy = null;

        #endregion

        #region Methods

        /// <summary>
        /// Convert word DOM to RDL DOM.
        /// </summary>
        /// <param name="document">Document instance to convert RDL DOM</param>
        internal MemoryStream Convert(WordDocument document, string dataProvider, string connectionString, string csvFilePath, bool isDBPresent)
        {
            try
            {
                this._rdlHelper = new RDLHelper(connectionString, dataProvider, csvFilePath, isDBPresent);
                this.IterateDocument(document);
                return this._rdlHelper.SaveToFile();
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
            finally
            {
                this.Dispose();
            }

            return null;
        }

        /// <summary>
        /// Iterate document child entities.
        /// </summary>
        /// <param name="document"></param>
        private void IterateDocument(WordDocument document)
        {
            try
            {
                ITextBody header = this.GetHeaderBody(document);
                ITextBody footer = this.GetFooterBody(document);

                // Iterates Header text body in the document.
                if (header != null)
                {
                    this.IterateTextBody(header, null, ReportSectionType.Header, false, false);
                }

                // Iterates through each section in the document.
                int check = 0;
                foreach (WSection section in document.Sections)
                {
                    check++;

                    if (check == 1)
                    {
                        this._rdlHelper.UpdateBodyHeight(section.Document.BuiltinDocumentProperties.PageCount, section.PageSetup.PageSize.Height, section.PageSetup.PageSize.Width);
                    }
                    this._rdlHelper.UpdatePageWidthHeight(section.PageSetup.PageSize);
                    this.IterateTextBody(section.Body, null, ReportSectionType.Body, false, false);
                }

                // Iterates footer text body in the document.
                if (footer != null)
                {
                    this.IterateTextBody(footer, null, ReportSectionType.Footer, false, false);
                }
                this._rdlHelper.RemoveEmptyTextBox();
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
        }
        /// <summary>
        /// Gets the footer text body.
        /// </summary>
        /// <param name="document"></param>
        private ITextBody GetFooterBody(WordDocument document)
        {
            try
            {
                WHeadersFooters headersFooters = document.Sections[0].HeadersFooters;

                if (headersFooters.FirstPageFooter.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.FirstPageFooter.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.FirstPageFooter.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.FirstPageFooter.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.FooterHeight = headersFooters.FirstPageFooter.Bounds.Height;
                        this._rdlHelper.CreateFooter(headersFooters.FirstPageFooter.Bounds);
                        return headersFooters.FirstPageFooter;
                    }
                }
                else if (headersFooters.OddFooter.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.OddFooter.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.OddFooter.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.OddFooter.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.FooterHeight = headersFooters.OddFooter.Bounds.Height;
                        this._rdlHelper.CreateFooter(headersFooters.OddFooter.Bounds);
                        return headersFooters.OddFooter;
                    }
                }
                else if (headersFooters.EvenFooter.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.EvenFooter.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.EvenFooter.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.EvenFooter.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.FooterHeight = headersFooters.EvenFooter.Bounds.Height;
                        this._rdlHelper.CreateFooter(headersFooters.EvenFooter.Bounds);
                        return headersFooters.EvenFooter;
                    }
                }
                else
                {
                    if (headersFooters.Footer.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.Footer.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.Footer.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.FooterHeight = headersFooters.Footer.Bounds.Height;
                        this._rdlHelper.CreateFooter(headersFooters.Footer.Bounds);
                        return headersFooters.Footer;
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }

            return null;
        }

        /// <summary>
        /// Gets the header text body.
        /// </summary>
        /// <param name="document"></param>
        private ITextBody GetHeaderBody(WordDocument document)
        {
            try
            {
                WHeadersFooters headersFooters = document.Sections[0].HeadersFooters;

                if (headersFooters.FirstPageHeader.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.FirstPageHeader.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.FirstPageHeader.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.FirstPageHeader.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.HeaderHeight = headersFooters.FirstPageHeader.Bounds.Height;
                        this._rdlHelper.CreateHeader(headersFooters.FirstPageHeader.Bounds);
                        return headersFooters.FirstPageHeader;
                    }
                }
                else if (headersFooters.OddHeader.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.OddHeader.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.OddHeader.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.OddHeader.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.HeaderHeight = headersFooters.OddHeader.Bounds.Height;
                        this._rdlHelper.CreateHeader(headersFooters.OddHeader.Bounds);
                        return headersFooters.OddHeader;
                    }
                }
                else if (headersFooters.EvenHeader.Bounds != RectangleF.Empty)
                {
                    if (headersFooters.EvenHeader.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.EvenHeader.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.EvenHeader.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.HeaderHeight = headersFooters.EvenHeader.Bounds.Height;
                        this._rdlHelper.CreateHeader(headersFooters.EvenHeader.Bounds);
                        return headersFooters.EvenHeader;
                    }
                }
                else
                {
                    if (headersFooters.Header.ChildEntities.Count != 0)
                    {
                        if (!this._rdlHelper.IsTablixPresentInHeaderFooter)
                            this._rdlHelper.IsTablixPresentInHeaderFooter = headersFooters.Header.ChildEntities.FirstItem is Syncfusion.DocIO.DLS.WTable
                                                                        || headersFooters.Header.ChildEntities.LastItem is Syncfusion.DocIO.DLS.WTable;
                        this._rdlHelper.HeaderHeight = headersFooters.Header.Bounds.Height;
                        this._rdlHelper.CreateHeader(headersFooters.Header.Bounds);
                        return headersFooters.Header;
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }

            return null;
        }

        /// <summary>
        /// Iterate body and convert into RDL DOM
        /// </summary>
        private void IterateTextBody(ITextBody body, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            this._isShapePresentInsideTableCell = false;
            this._isNewParaInsideTableCell = false;

            try
            {
                for (int childElementIndex = 0; childElementIndex < body.ChildEntities.Count; childElementIndex++)
                {
                    if (reportItem is Tablix && !this._isShapePresentInsideTableCell)
                    {
                        if ((body.ChildEntities[childElementIndex] is WParagraph))
                        {
                            for (int childEntityIndex = 0; childEntityIndex < (body.ChildEntities[childElementIndex] as WParagraph).ChildEntities.Count; childEntityIndex++)
                            {
                                var childElements = (body.ChildEntities[childElementIndex] as WParagraph);

                                if (childElements.ChildEntities.Count != 0 && (childElements.ChildEntities[childEntityIndex] is Syncfusion.DocIO.DLS.Shape || childElements.ChildEntities[childEntityIndex] is WPicture || childElements.ChildEntities[childEntityIndex] is WTextBox))
                                {
                                    Rectangle rectangle = this._rdlHelper.CreateRectangle();
                                    this._childreportItem = this._rdlHelper.AddRectangleToTableCell(reportItem, reportSection, rectangle, this._rdlHelper.LastCreatedTextBoxNameInsideTable);
                                    this._childReportItemCopy = this._childreportItem;
                                    this._isShapePresentInsideTableCell = true;
                                    this._isNewParaInsideTableCell = true;
                                    break;
                                }
                            }
                        }
                    }

                    if (this._isShapePresentInsideTableCell)
                        break;
                }

                for (int childEntityIndex = 0; childEntityIndex < body.ChildEntities.Count; childEntityIndex++)
                {
                    TextBodyItem bodyItem = body.ChildEntities[childEntityIndex] as TextBodyItem;

                    switch (bodyItem.EntityType)
                    {
                        case EntityType.Paragraph:
                            WParagraph paragraph = (bodyItem as WParagraph);
                            this.IterateParagraph(paragraph, reportItem, reportSection, isRectangle, removeTextBox);
                            break;
                        case EntityType.Table:
                            WTable table = (bodyItem as WTable);
                            this.IterateTable(table, reportItem, reportSection);
                            break;
                    }
                    this._hyperLinkTextBoxCopy = null;
                }
                this._childTextBoxCopy = null;
                this._childreportItem = null;
                this._isShapePresentInsideTableCell = false;
                this._isNewParaInsideTableCell = false;
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
        }

        /// <summary>
        /// Iterate the paragraph and get it properties.
        /// </summary>
        /// <param name="paragraph"></param>
        private void IterateParagraph(WParagraph paragraph, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            try
            {
                this._isNewParagraph = true;
                // Para properties
                RectangleF paragraphBounds = paragraph.Bounds;
                string text = paragraph.Text;
                HorizontalAlignment alignment = paragraph.ParagraphFormat.HorizontalAlignment;
                //Paragraph child entities iteration
                this.IterateParagraphItems(paragraph, (paragraph.ChildEntities as ParagraphItemCollection), reportItem, reportSection, isRectangle, removeTextBox);
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
        }

        /// <summary>
        /// Iterate the paragraph items and get it properties.
        /// </summary>
        private void IterateParagraphItems(WParagraph paragraph, ParagraphItemCollection paragraphItems, ReportItem reportItem, ReportSectionType reportSection, bool isRectangle, bool removeTextBox)
        {
            try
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
                                if (cells.CellContents != null && cells.CellContents.ReportItem.Name == this._rdlHelper.LastCreatedTextBoxNameInsideTable)
                                {
                                    this._rdlHelper.UpdateEmptyParagraph((cells.CellContents.ReportItem as TextBox), this._isNewParagraph, paragraph);
                                }
                            }
                        }
                    }
                }

                if (paragraphItems.Count == 0 && reportItem is TextBox textbox && (paragraph.OwnerTextBody.Owner is WTextBox) && this._mainTextBoxName == (paragraph.OwnerTextBody.Owner as WTextBox).Name)
                {
                    this._rdlHelper.UpdateEmptyParagraph(textbox, this._isNewParagraph, paragraph);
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

                if (this._childReportItemCopy != null)
                {
                    this._childreportItem = this._childReportItemCopy;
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

                    if (this.IsSkipParagraphItem(item))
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
                                bool isTabSpacePresent = false;

                                if ((item as WTextRange).IsTab)
                                {
                                    if (paragraphTabSpaceValue.Length != 0 && paragraphTabSpaceValue.Length > isTabCount)
                                    {
                                        var previousSibling = ((item as WTextRange).PreviousSibling as WTextRange);
                                        var nextSibling = ((item as WTextRange).NextSibling as WTextRange);
                                        tabspacevalue = paragraphTabSpaceValue[isTabCount] / 36;
                                        isTabSpace = ((previousSibling != null && previousSibling.Text != string.Empty) || (nextSibling != null && nextSibling.Text != string.Empty)) ? true : false;
                                        isTabSpacePresent = true;
                                    }
                                    isTabCount++;
                                }
                                if (reportItem == null || ((reportItem as TextBox) == null && (item is WTextRange) && !(reportItem is Tablix) && !isRectangle && !this._isShapePresentInsideTableCell))
                                {
                                    if (!isHyperLinkImage)
                                    {
                                        reportItem = this._rdlHelper.CreateDefaultItem(item.EntityType, paragraph.Bounds, item, reportSection, isTabSpacePresent);
                                        reportItem = this._rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                        this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    }
                                }
                                else if (reportItem != null && isRectangle)
                                {
                                    if (this._isNewParagraph && newtextbox == null && !isHyperLinkImage)
                                    {
                                        RectangleF bounds = paragraph.Bounds;
                                        bounds.X -= this._previousElementBoundsValue.X;
                                        bounds.Y -= this._previousElementBoundsValue.Y;
                                        newtextbox = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                        reportItem = this._rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                        this._rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, reportItem);
                                    }
                                    this._rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                }
                                else if (reportItem != null && this._isShapePresentInsideTableCell)
                                {
                                    if (this._isNewParaInsideTableCell && newtextbox == null && !isHyperLinkImage)
                                    {
                                        RectangleF bounds = paragraph.Bounds;
                                        bounds.X -= this._tablixCellBoundsValue.X;
                                        bounds.Y -= this._tablixCellBoundsValue.Y;
                                        newtextbox = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                        reportItem = this._rdlHelper.UpdateTextRangeBorder(reportItem, (item as WTextRange));
                                        this._rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, this._childreportItem);
                                    }
                                    this._rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), this._isNewParaInsideTableCell, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                }

                                if (reportItem is Tablix tablix)
                                {
                                    bool isParentTextBox = false;

                                    if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTextBody && (item.Owner.Owner as WTextBody).Owner is WTextBox)
                                    {
                                        isParentTextBox = true;
                                    }
                                    else if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTableCell && this._isTablixCellHasTextBox)
                                    {
                                        if (this._hyperLinkTextBoxCopy == null && (isHyperLink || charStyleName != "Hyperlink"))
                                        {
                                            RectangleF paragraphBounds = paragraph.Bounds;
                                            paragraphBounds.X -= this._tablixCellBoundsValue.X;
                                            paragraphBounds.Y -= this._tablixCellBoundsValue.Y;
                                            TextBox newTextBox = this._rdlHelper.CreateTextBox(paragraphBounds, false, isTabSpacePresent);
                                            this._hyperLinkTextBoxCopy = newTextBox;
                                            this._rdlHelper.AddItemToDOM(newTextBox, ReportSectionType.Container, this._childreportItem);
                                        }
                                        this._rdlHelper.UpdateParagraph(item, (this._hyperLinkTextBoxCopy as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                    }

                                    if (isParentTextBox && this._childTextBoxCopy != null)
                                    {
                                        this._rdlHelper.UpdateParagraph(item, (this._childTextBoxCopy as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                    }
                                    else if (!isParentTextBox && !this._isTablixCellHasTextBox)
                                    {
                                        var tablixRow = tablix.TablixBody.TablixRows;

                                        for (int rowIndex = tablixRow.Count - 1; rowIndex < tablixRow.Count; rowIndex++)
                                        {
                                            for (int cellIndex = this._currentCellCount; cellIndex < tablixRow[rowIndex].TablixCells.Count; cellIndex++)
                                            {
                                                var cellContents = tablixRow[rowIndex].TablixCells[cellIndex].CellContents;

                                                if (cellContents != null && cellContents.ReportItem.Name == this._rdlHelper.LastCreatedTextBoxNameInsideTable)
                                                {
                                                    this._rdlHelper.UpdateParagraph(item, (cellContents.ReportItem as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                                }

                                                if (cellContents != null && cellContents.ReportItem != null && cellContents.ReportItem is Rectangle)
                                                {
                                                    foreach (var childItems in (cellContents.ReportItem as Rectangle).ReportItems)
                                                    {
                                                        if (childItems is TextBox)
                                                        {
                                                            this._rdlHelper.UpdateParagraph(item, (childItems as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                else if (!isRectangle)
                                {
                                    this._rdlHelper.UpdateParagraph(item, (reportItem as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, isTabSpace, tabspacevalue);
                                }

                                break;
                            }
                        case EntityType.AutoShape:
                        case EntityType.Shape:
                            {
                                if (item is Syncfusion.DocIO.DLS.Shape)
                                {
                                    Syncfusion.DocIO.DLS.Shape shape = item as Syncfusion.DocIO.DLS.Shape;

                                    if (reportItem != null && reportItem is Tablix && this._isShapePresentInsideTableCell)
                                    {
                                        RectangleF bounds = shape.Bounds;
                                        bounds.X -= this._tablixCellBoundsValue.X;
                                        bounds.Y -= this._tablixCellBoundsValue.Y;
                                        var newShape = this._rdlHelper.CreateDefaultItem(EntityType.Shape, bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(newShape, ReportSectionType.Container, this._childreportItem);
                                    }

                                    if ((previousShapeName != string.Empty || reportItem == null || !(reportItem is Tablix)) && !this._isShapePresentInsideTableCell)
                                    {
                                        reportItem = this._rdlHelper.CreateDefaultItem(EntityType.Shape, shape.Bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    }

                                    //IterateTextBody(shape.TextBody, reportItem, reportSection);
                                }
                                else if (isImagePresent && item is WTextBox)
                                {
                                    this._previousElementBoundsValue = (item as WTextBox).Bounds;

                                    if (previousShapeName != string.Empty || reportItem == null || !(reportItem is Tablix))
                                    {
                                        reportItem = this._rdlHelper.ChangeTextBoxToRectangle((item as WTextBox).Bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    }
                                    WTextBox textBox = item as WTextBox;
                                    this.IterateTextBody(textBox.TextBoxBody, reportItem, reportSection, isImagePresent, false);
                                }
                                break;
                            }
                        case EntityType.GroupShape:
                            if (item is GroupShape)
                            {
                                GroupShape shape = item as GroupShape;
                                this.IterateChildShapes(shape.ChildShapes, reportItem, reportSection);
                            }
                            break;
                        case EntityType.TextBox:
                            {
                                this._mainTextBoxName = (item as WTextBox).Name;

                                if (reportItem == null)
                                {
                                    reportItem = this._rdlHelper.CreateDefaultItem(EntityType.TextBox, (item as WTextBox).Bounds, item, reportSection);
                                    reportItem = this._rdlHelper.UpdateTextBoxProperties(reportItem, (item as WTextBox));
                                    this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    bool noLine = ((!(item as WTextBox).TextBoxFormat.NoLine) && ((item as WTextBox).TextBoxFormat.LineColor.Name.Contains("ffffff") || (item as WTextBox).TextBoxFormat.LineColor.Name == "0")) ? true : (item as WTextBox).TextBoxFormat.NoLine;
                                    this._rdlHelper.UnremoveTextBox.Add(reportItem.Name, noLine);
                                }
                                else if (reportItem != null && reportItem is Tablix)
                                {
                                    RectangleF textBoxBounds = (item as WTextBox).Bounds;
                                    textBoxBounds.X -= this._tablixCellBoundsValue.X;
                                    textBoxBounds.Y -= this._tablixCellBoundsValue.Y;
                                    var childTextBox = this._rdlHelper.CreateDefaultItem(EntityType.TextBox, textBoxBounds, item, reportSection);
                                    childTextBox = this._rdlHelper.UpdateTextBoxProperties(childTextBox, (item as WTextBox));
                                    this._rdlHelper.AddItemToDOM(childTextBox, ReportSectionType.Container, this._childreportItem);
                                    this._childTextBoxCopy = childTextBox;
                                    this._isTablixCellHasTextBox = true;
                                    bool noLine = ((!(item as WTextBox).TextBoxFormat.NoLine) && ((item as WTextBox).TextBoxFormat.LineColor.Name.Contains("ffffff") || (item as WTextBox).TextBoxFormat.LineColor.Name == "0")) ? true : (item as WTextBox).TextBoxFormat.NoLine;
                                    this._rdlHelper.UnremoveTextBox.Add(childTextBox.Name, noLine);
                                    this._isSameCellElement = true;
                                }

                                WTextBox textBox = item as WTextBox;
                                this._mainTextBoxName = textBox.Name;
                                this.IterateTextBody(textBox.TextBoxBody, reportItem, reportSection, false, ignoreTextBox);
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
                                        reportItem = this._rdlHelper.CreateCustomReportItem((item as WPicture).Bounds, item, reportSection, barcodeType);
                                        this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    }
                                    else if (reportItem != null && isRectangle)
                                    {
                                        RectangleF bounds = (item as WPicture).Bounds;
                                        bounds.X -= this._previousElementBoundsValue.X;
                                        bounds.Y -= this._previousElementBoundsValue.Y;
                                        var image = this._rdlHelper.CreateCustomReportItem(bounds, item, reportSection, barcodeType);
                                        this._rdlHelper.AddItemToDOM(image, ReportSectionType.Container, reportItem);
                                    }
                                }
                                else
                                {
                                    if (reportItem == null)
                                    {
                                        reportItem = this._rdlHelper.CreateDefaultItem(item.EntityType, (item as WPicture).Bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                    }
                                    else if (reportItem != null && isRectangle)
                                    {
                                        RectangleF bounds = (item as WPicture).Bounds;
                                        bounds.X -= this._previousElementBoundsValue.X;
                                        bounds.Y -= this._previousElementBoundsValue.Y;
                                        var image = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(image, ReportSectionType.Container, reportItem);
                                    }
                                    else if (reportItem != null && (this._isShapePresentInsideTableCell || this._isSameCellElement))
                                    {
                                        RectangleF bounds = (item as WPicture).Bounds;

                                        if (reportItem is Tablix || this._isSameCellElement)
                                        {
                                            bounds.X -= this._tablixCellBoundsValue.X;
                                            bounds.Y -= this._tablixCellBoundsValue.Y;
                                        }
                                        var image = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);

                                        if (!this._isSameCellElement)
                                            this._rdlHelper.AddItemToDOM(image, ReportSectionType.Container, this._childreportItem);
                                        else
                                            this._rdlHelper.AddItemToDOM(image, ReportSectionType.Container, this._childReportItemCopy);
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
                                else if (field.FieldType == Syncfusion.DocIO.FieldType.FieldShape)
                                    this._isFieldBegin = true;

                                break;
                            }
                        case EntityType.MergeField:
                            {
                                string charStyleName = string.Empty;

                                if (item is WTextRange)
                                {
                                    charStyleName = (item as WTextRange).CharacterFormat.CharStyleName;
                                }
                                if (reportItem == null || ((reportItem as TextBox) == null && (item is WTextRange) && !(reportItem is Tablix) && !isRectangle && !this._isShapePresentInsideTableCell))
                                {
                                    reportItem = this._rdlHelper.CreateDefaultItem(item.EntityType, item.OwnerParagraph.Bounds, item, reportSection);
                                    this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                                }
                                else if (reportItem != null && isRectangle)
                                {
                                    if (this._isNewParagraph && newtextbox == null && !isHyperLinkImage)
                                    {
                                        RectangleF bounds = paragraph.Bounds;
                                        bounds.X -= this._previousElementBoundsValue.X;
                                        bounds.Y -= this._previousElementBoundsValue.Y;
                                        newtextbox = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, reportItem);
                                    }
                                    this._rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                }
                                else if (reportItem != null && this._isShapePresentInsideTableCell)
                                {
                                    if (this._isNewParaInsideTableCell && newtextbox == null && !isHyperLinkImage)
                                    {
                                        RectangleF bounds = paragraph.Bounds;
                                        bounds.X -= this._tablixCellBoundsValue.X;
                                        bounds.Y -= this._tablixCellBoundsValue.Y;
                                        newtextbox = this._rdlHelper.CreateDefaultItem(item.EntityType, bounds, item, reportSection);
                                        this._rdlHelper.AddItemToDOM(newtextbox, ReportSectionType.Container, this._childreportItem);
                                    }
                                    this._rdlHelper.UpdateParagraph(item, (newtextbox as TextBox), this._isNewParaInsideTableCell, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                }

                                if (reportItem is Tablix tablix)
                                {
                                    bool isParentTextBox = false;

                                    if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTextBody && (item.Owner.Owner as WTextBody).Owner is WTextBox)
                                    {
                                        isParentTextBox = true;
                                    }
                                    else if (item.Owner is WParagraph && (item.Owner as WParagraph).Owner is WTableCell && this._isTablixCellHasTextBox)
                                    {
                                        if (this._hyperLinkTextBoxCopy == null && (isHyperLink || charStyleName != "Hyperlink"))
                                        {
                                            RectangleF paragraphBounds = paragraph.Bounds;
                                            paragraphBounds.X -= this._tablixCellBoundsValue.X;
                                            paragraphBounds.Y -= this._tablixCellBoundsValue.Y;
                                            BoldReports.RDL.DOM.TextBox newTextBox = this._rdlHelper.CreateTextBox(paragraphBounds, false);
                                            this._hyperLinkTextBoxCopy = newTextBox;
                                            this._rdlHelper.AddItemToDOM(newTextBox, ReportSectionType.Container, this._childreportItem);
                                        }
                                        this._rdlHelper.UpdateParagraph(item, (this._hyperLinkTextBoxCopy as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                    }

                                    if (isParentTextBox && this._childTextBoxCopy != null)
                                    {
                                        this._rdlHelper.UpdateParagraph(item, (this._childTextBoxCopy as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, charStyleName, isHyperLinkImage, false, 0);
                                    }
                                    else if (!isParentTextBox && !this._isTablixCellHasTextBox)
                                    {
                                        var tablixRow = tablix.TablixBody.TablixRows;

                                        for (int rowIndex = tablixRow.Count - 1; rowIndex < tablixRow.Count; rowIndex++)
                                        {
                                            for (int cellIndex = this._currentCellCount; cellIndex < tablixRow[rowIndex].TablixCells.Count; cellIndex++)
                                            {
                                                var cellContents = tablixRow[rowIndex].TablixCells[cellIndex].CellContents;

                                                if (cellContents != null && cellContents.ReportItem.Name == this._rdlHelper.LastCreatedTextBoxNameInsideTable)
                                                {
                                                    this._rdlHelper.UpdateParagraph(item, (cellContents.ReportItem as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                                                }

                                                if (cellContents != null && cellContents.ReportItem != null && cellContents.ReportItem is Rectangle)
                                                {
                                                    foreach (var childItems in (cellContents.ReportItem as Rectangle).ReportItems)
                                                    {
                                                        if (childItems is TextBox)
                                                        {
                                                            this._rdlHelper.UpdateParagraph(item, (childItems as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                else if (!isRectangle)
                                {
                                    this._rdlHelper.UpdateParagraph(item, (reportItem as TextBox), this._isNewParagraph, paragraph, listFormatType, listLevel, isHyperLink, hyperLinkText, hyperLinkUrl, null, isHyperLinkImage, false, 0);
                                }

                                this._isFieldBegin = true;
                                break;
                            }
                        case EntityType.FieldMark:
                            if ((item as WFieldMark)?.Type == FieldMarkType.FieldSeparator)
                            {
                                isHyperLink = false;
                                isHyperLinkImage = false;
                            }
                            break;
                    }

                    this._isNewParagraph = false;
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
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
            try
            {
                foreach (ChildShape childShape in childShapes)
                {
                    if (childShape is ChildGroupShape)
                    {
                        this.IterateChildShapes((childShape as ChildGroupShape).ChildShapes, reportItem, reportSection);
                    }
                    //else if (childShape is ChildShape)
                    //{
                    //AutoShapeType shapeType = childShape.AutoShapeType;
                    //if (reportItem == null)
                    //{
                    //    reportItem = this._rdlHelper.CreateDefaultItem(EntityType.Shape, shape.Bounds, item, reportSection);
                    //    this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                    //}
                    //IterateTextBody((childShape as ChildShape).TextBody, reportItem, reportSection);
                    //}
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
        }

        /// <summary>
        /// Determines whether to skip the non renderable paragraph items. 
        /// </summary>
        /// <param name="item"></param>
        /// <returns></returns>
        private bool IsSkipParagraphItem(IParagraphItem item)
        {
            if (item != null && (item is WFieldMark) && (item as WFieldMark)?.Type == FieldMarkType.FieldEnd)
            {
                this._isFieldBegin = false;
                return true;
            }
            else if (this._isFieldBegin)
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
            try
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
                    reportItem = this._rdlHelper.CreateTablix(table, reportSection, columnCount, rowCount);
                    this._rdlHelper.AddItemToDOM(reportItem, reportSection, null);
                }
                else if (reportItem != null && reportItem is Tablix)
                {
                    isChildTable = true;
                    Rectangle rectangle = this._rdlHelper.CreateRectangle();
                    childreportItem = this._rdlHelper.AddRectangleToTableCell(reportItem, reportSection, rectangle, this._rdlHelper.LastCreatedTextBoxNameInsideTable);
                    childTable = this._rdlHelper.CreateTablix(table, reportSection, columnCount, rowCount);
                    childTableBounds = table.Bounds;
                    this._rdlHelper.AddItemToDOM(childTable, ReportSectionType.Container, childreportItem);
                }
                var temp = (!isChildTable) ? reportItem : childTable;

                foreach (WTableRow tableRow in table.Rows)
                {
                    this._rdlHelper.CreateTablixRow(temp);
                    int cellIndex = 0;
                    int previousCellGridSpan = 0;
                    this._currentCellCount = 0;

                    foreach (WTableCell cell in tableRow.Cells)
                    {
                        this._childReportItemCopy = null;
                        this._isTablixCellHasTextBox = false;
                        this._tablixCellBoundsValue = cell.Bounds;
                        this._isSameCellElement = true;

                        if (isChildTable)
                        {
                            temp = this._rdlHelper.UpdateTablePosition(cell.Bounds, childTableBounds, childTable);
                        }
                        this._rdlHelper.CreateTablixCells(temp, tableRow.Cells.Count, columnCount, cell.GridSpan, cellIndex, previousCellGridSpan, cell.Bounds);
                        this.IterateTextBody(cell, temp, reportSection, false, false);
                        previousCellGridSpan += cell.GridSpan;
                        cellIndex++;
                        this._currentCellCount++;
                        this._isSameCellElement = false;
                    }
                }

                this._rdlHelper.UpdateTablixStyleProperties(table, (reportItem as Tablix));
            }
            catch (Exception ex)
            {
                LoggerManager.LogError(ex.Message);
            }
        }

        /// <summary>
        /// Releases the resources used by the current instance.
        /// </summary>
        internal void Dispose()
        {
            this._rdlHelper = null;
            this._isNewParagraph = false;
            this._isFieldBegin = false;
            this._isTablixCellHasTextBox = false;
            this._isShapePresentInsideTableCell = false;
            this._isNewParaInsideTableCell = false;
            this._isSameCellElement = false;
            this._mainTextBoxName = null;
            this._currentCellCount = 0;
            this._childReportItemCopy = null;
            this._childTextBoxCopy = null;
            this._childreportItem = null;
            this._hyperLinkTextBoxCopy = null;
        }

        #endregion
    }
}
