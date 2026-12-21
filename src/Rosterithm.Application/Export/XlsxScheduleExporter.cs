using System.Globalization;
using ClosedXML.Excel;
using Rosterithm.Application.Settings;

namespace Rosterithm.Application.Export;

public sealed class XlsxScheduleExporter
{
    private const string FontName = "Segoe UI";
    private const double ScheduleBodyFontSize = 8.5;
    private const double ScheduleSecondaryFontSize = 7.5;
    private const int MaxCellTextLength = 32767;

    public void Write(ScheduleExportDocument document, ExportSettings settings, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(output);

        using var workbook = new XLWorkbook();
        workbook.Properties.Title = document.Title;
        workbook.Properties.Author = "Rosterithm";
        workbook.Properties.Subject = document.Labels.SheetSchedule;

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var schedule = workbook.Worksheets.Add(UniqueSheetName(document.Labels.SheetSchedule, usedNames));
        BuildScheduleSheet(schedule, document, settings);

        if (settings.IncludeLegend)
        {
            var legend = workbook.Worksheets.Add(UniqueSheetName(document.Labels.SheetLegend, usedNames));
            BuildLegendSheet(legend, document, settings);
        }

        if (settings.IncludeTotals)
        {
            var totals = workbook.Worksheets.Add(UniqueSheetName(document.Labels.SheetTotals, usedNames));
            BuildTotalsSheet(totals, document, settings);
        }

        if (settings.IncludeConflicts)
        {
            var conflicts = workbook.Worksheets.Add(UniqueSheetName(document.Labels.SheetConflicts, usedNames));
            BuildConflictsSheet(conflicts, document, settings);
        }

        workbook.SaveAs(output);
    }

    private static void BuildScheduleSheet(IXLWorksheet sheet, ScheduleExportDocument document, ExportSettings settings)
    {
        var columnCount = document.Days.Count + 1;
        var lastRow = Math.Max(3, document.Employees.Count + 3);
        var lastColumn = columnCount;

        sheet.ShowGridLines = false;
        sheet.Column(1).Width = 24.5;
        for (var index = 0; index < document.Days.Count; index++)
        {
            sheet.Column(index + 2).Width = 5.2;
        }

        var title = sheet.Range(1, 1, 1, lastColumn);
        title.Merge();
        title.Value = SanitizeCellText(document.Title);
        ApplyRangeStyle(
            title,
            document.HeaderBackground,
            document.PrimaryText,
            document.GridBorder,
            new RangeStyleOptions
            {
                Bold = true,
                FontSize = 13,
                Horizontal = XLAlignmentHorizontalValues.Left,
                Wrap = false,
            }
        );
        sheet.Row(1).Height = 24;

        var employeeHeader = sheet.Range(2, 1, 3, 1);
        employeeHeader.Merge();
        employeeHeader.Value = SanitizeCellText(document.Labels.EmployeeColumn);
        ApplyRangeStyle(
            employeeHeader,
            document.HeaderBackground,
            document.PrimaryText,
            document.GridBorder,
            new RangeStyleOptions
            {
                Bold = true,
                FontSize = ScheduleBodyFontSize,
                Horizontal = XLAlignmentHorizontalValues.Left,
            }
        );

        for (var index = 0; index < document.Days.Count; index++)
        {
            var day = document.Days[index];
            var column = index + 2;
            var background =
                document.HighlightWeekends && day.IsWeekend
                    ? document.HeaderWeekendBackground
                    : document.HeaderBackground;

            var weekdayCell = sheet.Cell(2, column);
            weekdayCell.Value = SanitizeCellText(day.Weekday);
            ApplyCellStyle(
                weekdayCell,
                background,
                document.SecondaryText,
                document.GridBorder,
                new CellStyleOptions
                {
                    FontSize = ScheduleSecondaryFontSize,
                    Horizontal = XLAlignmentHorizontalValues.Center,
                    Wrap = false,
                }
            );

            var dayCell = sheet.Cell(3, column);
            dayCell.Value = day.Day;
            ApplyCellStyle(
                dayCell,
                background,
                document.PrimaryText,
                document.GridBorder,
                new CellStyleOptions
                {
                    Bold = true,
                    FontSize = 9.5,
                    Horizontal = XLAlignmentHorizontalValues.Center,
                    Wrap = false,
                }
            );
        }

        sheet.Row(2).Height = 17;
        sheet.Row(3).Height = 19;

        for (var employeeIndex = 0; employeeIndex < document.Employees.Count; employeeIndex++)
        {
            var employee = document.Employees[employeeIndex];
            var row = employeeIndex + 4;

            var employeeCell = sheet.Cell(row, 1);
            FillEmployeeCell(employeeCell, employee, document);

            var maxLines = EstimateEmployeeLines(employee, document.ShowPosition);
            for (var dayIndex = 0; dayIndex < document.Days.Count; dayIndex++)
            {
                var cell = sheet.Cell(row, dayIndex + 2);
                var source = dayIndex < employee.Cells.Count ? employee.Cells[dayIndex] : null;
                if (source is null)
                {
                    ApplyCellStyle(
                        cell,
                        document.PageBackground,
                        document.PrimaryText,
                        document.GridBorder,
                        new CellStyleOptions
                        {
                            FontSize = ScheduleBodyFontSize,
                            Horizontal = XLAlignmentHorizontalValues.Center,
                        }
                    );
                    continue;
                }

                if (!string.IsNullOrEmpty(source.DisplayText))
                {
                    cell.Value = SanitizeCellText(source.DisplayText);
                }

                ApplyCellStyle(
                    cell,
                    source.Background,
                    source.Foreground,
                    source.Border,
                    new CellStyleOptions
                    {
                        FontSize = ScheduleBodyFontSize,
                        Horizontal = XLAlignmentHorizontalValues.Center,
                        Wrap = true,
                        Bold = source.HasConflict,
                        BorderStyle = source.HasConflict ? XLBorderStyleValues.Medium : XLBorderStyleValues.Thin,
                    }
                );
                maxLines = Math.Max(maxLines, EstimateWrappedLines(source.DisplayText, 5));
            }

            sheet.Row(row).Height = Math.Clamp(maxLines * 11 + 7, 28, 66);
        }

        if (document.Employees.Count == 0)
        {
            sheet.Row(4).Height = 24;
        }

        sheet.SheetView.Freeze(3, 1);
        ApplyPageSetup(sheet, settings, document, 1, 1, lastRow, lastColumn, keepTitles: true);
    }

    private static void BuildLegendSheet(IXLWorksheet sheet, ScheduleExportDocument document, ExportSettings settings)
    {
        var lastColumn = 3;
        var row = 1;
        WriteSheetTitle(sheet, document, document.Labels.LegendTitle, lastColumn);

        row = 2;
        WriteTableHeader(
            sheet,
            row,
            document,
            [
                document.Labels.LegendSampleColumn,
                document.Labels.LegendNameColumn,
                document.Labels.LegendDescriptionColumn,
            ]
        );
        sheet.Column(1).Width = 18;
        sheet.Column(2).Width = 26;
        sheet.Column(3).Width = 68;
        sheet.Row(row).Height = 20;
        row++;

        foreach (var item in document.Legend)
        {
            var sampleCell = sheet.Cell(row, 1);
            if (!string.IsNullOrEmpty(item.SampleText))
            {
                sampleCell.Value = SanitizeCellText(item.SampleText);
            }

            ApplyCellStyle(
                sampleCell,
                item.Background,
                item.Foreground,
                item.Border,
                new CellStyleOptions
                {
                    FontSize = 9,
                    Horizontal = XLAlignmentHorizontalValues.Center,
                    Wrap = true,
                    Bold = item.HasConflict,
                    BorderStyle = item.HasConflict ? XLBorderStyleValues.Medium : XLBorderStyleValues.Thin,
                }
            );

            var nameCell = sheet.Cell(row, 2);
            nameCell.Value = SanitizeCellText(item.Title);
            ApplyCellStyle(
                nameCell,
                document.PageBackground,
                document.PrimaryText,
                document.GridBorder,
                new CellStyleOptions
                {
                    FontSize = 9,
                    Bold = true,
                    Horizontal = XLAlignmentHorizontalValues.Left,
                    Wrap = true,
                }
            );

            var descriptionCell = sheet.Cell(row, 3);
            descriptionCell.Value = SanitizeCellText(item.Description);
            ApplyCellStyle(
                descriptionCell,
                document.PageBackground,
                document.PrimaryText,
                document.GridBorder,
                new CellStyleOptions
                {
                    FontSize = 9,
                    Horizontal = XLAlignmentHorizontalValues.Left,
                    Wrap = true,
                }
            );

            sheet.Row(row).Height = Math.Clamp(
                Math.Max(EstimateWrappedLines(item.Title, 28), EstimateWrappedLines(item.Description, 64)) * 12 + 8,
                24,
                60
            );
            row++;
        }

        row++;
        var noteRange = sheet.Range(row, 1, row, 3);
        noteRange.Merge();
        noteRange.Value = SanitizeCellText(document.Labels.LegendNote);
        ApplyRangeStyle(
            noteRange,
            document.PageBackground,
            document.SecondaryText,
            document.PageBackground,
            new RangeStyleOptions
            {
                FontSize = 9,
                Horizontal = XLAlignmentHorizontalValues.Left,
                Wrap = true,
            }
        );
        sheet.Row(row).Height = Math.Clamp(EstimateWrappedLines(document.Labels.LegendNote, 100) * 12 + 8, 24, 60);

        ApplyPageSetup(sheet, settings, document, 1, 1, row, lastColumn, keepTitles: false);
    }

    private static void BuildTotalsSheet(IXLWorksheet sheet, ScheduleExportDocument document, ExportSettings settings)
    {
        var includePosition = document.ShowPosition;
        var columnCount = includePosition ? 5 : 4;
        var headers = new List<string> { document.Labels.TotalsEmployeeColumn };
        if (includePosition)
        {
            headers.Add(document.Labels.TotalsPositionColumn);
        }

        headers.Add(document.Labels.TotalsWorkHoursColumn);
        headers.Add(document.Labels.TotalsShiftsColumn);
        headers.Add(document.Labels.TotalsNightHoursColumn);

        WriteSheetTitle(sheet, document, document.Labels.TotalsTitle, columnCount);
        WriteTableHeader(sheet, 2, document, headers);
        sheet.Row(2).Height = 20;

        sheet.Column(1).Width = 30;
        if (includePosition)
        {
            sheet.Column(2).Width = 26;
            sheet.Column(3).Width = 18;
            sheet.Column(4).Width = 14;
            sheet.Column(5).Width = 18;
        }
        else
        {
            sheet.Column(2).Width = 18;
            sheet.Column(3).Width = 14;
            sheet.Column(4).Width = 18;
        }

        var row = 3;
        foreach (var employee in document.Employees)
        {
            var column = 1;
            var nameCell = sheet.Cell(row, column++);
            nameCell.Value = SanitizeCellText(employee.Name);
            ApplyTableBodyCell(nameCell, document, horizontal: XLAlignmentHorizontalValues.Left, bold: false);

            if (includePosition)
            {
                var positionCell = sheet.Cell(row, column++);
                positionCell.Value = SanitizeCellText(employee.Position);
                ApplyTableBodyCell(positionCell, document, horizontal: XLAlignmentHorizontalValues.Left, bold: false);
            }

            var workCell = sheet.Cell(row, column++);
            workCell.Value = SanitizeCellText(employee.WorkHoursText);
            ApplyTableBodyCell(workCell, document, horizontal: XLAlignmentHorizontalValues.Right, bold: false);

            var shiftsCell = sheet.Cell(row, column++);
            shiftsCell.Value = SanitizeCellText(employee.ShiftsText);
            ApplyTableBodyCell(shiftsCell, document, horizontal: XLAlignmentHorizontalValues.Center, bold: false);

            var nightCell = sheet.Cell(row, column);
            nightCell.Value = SanitizeCellText(employee.NightHoursText);
            ApplyTableBodyCell(nightCell, document, horizontal: XLAlignmentHorizontalValues.Right, bold: false);
            row++;
        }

        var totalColumn = 1;
        var totalNameCell = sheet.Cell(row, totalColumn++);
        totalNameCell.Value = SanitizeCellText(document.Labels.TotalsTotalRow);
        ApplyTableBodyCell(totalNameCell, document, horizontal: XLAlignmentHorizontalValues.Left, bold: true);

        if (includePosition)
        {
            var emptyCell = sheet.Cell(row, totalColumn++);
            ApplyTableBodyCell(emptyCell, document, horizontal: XLAlignmentHorizontalValues.Left, bold: true);
        }

        var totalWorkCell = sheet.Cell(row, totalColumn++);
        totalWorkCell.Value = SanitizeCellText(document.Totals.WorkHoursText);
        ApplyTableBodyCell(totalWorkCell, document, horizontal: XLAlignmentHorizontalValues.Right, bold: true);

        var totalShiftsCell = sheet.Cell(row, totalColumn++);
        totalShiftsCell.Value = SanitizeCellText(document.Totals.ShiftsText);
        ApplyTableBodyCell(totalShiftsCell, document, horizontal: XLAlignmentHorizontalValues.Center, bold: true);

        var totalNightCell = sheet.Cell(row, totalColumn);
        totalNightCell.Value = SanitizeCellText(document.Totals.NightHoursText);
        ApplyTableBodyCell(totalNightCell, document, horizontal: XLAlignmentHorizontalValues.Right, bold: true);

        sheet.Row(row).Height = 22;
        ApplyPageSetup(sheet, settings, document, 1, 1, row, columnCount, keepTitles: false);
    }

    private static void BuildConflictsSheet(
        IXLWorksheet sheet,
        ScheduleExportDocument document,
        ExportSettings settings
    )
    {
        var columnCount = 3;
        WriteSheetTitle(sheet, document, document.Labels.ConflictsTitle, columnCount);
        sheet.Column(1).Width = 30;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 78;

        var row = 2;
        row = WriteSectionHeader(sheet, row, document, document.Labels.ConflictsSection, columnCount);
        row = WriteTableHeader(
            sheet,
            row,
            document,
            [
                document.Labels.ConflictEmployeeColumn,
                document.Labels.ConflictDateColumn,
                document.Labels.ConflictDescriptionColumn,
            ]
        );

        if (document.Conflicts.Count == 0)
        {
            var emptyRange = sheet.Range(row, 1, row, columnCount);
            emptyRange.Merge();
            emptyRange.Value = SanitizeCellText(document.Labels.NoConflicts);
            ApplyRangeStyle(
                emptyRange,
                document.PageBackground,
                document.SecondaryText,
                document.GridBorder,
                new RangeStyleOptions
                {
                    FontSize = 9,
                    Horizontal = XLAlignmentHorizontalValues.Left,
                    Wrap = true,
                }
            );
            sheet.Row(row).Height = 22;
            row++;
        }
        else
        {
            foreach (var conflict in document.Conflicts)
            {
                var employeeCell = sheet.Cell(row, 1);
                employeeCell.Value = SanitizeCellText(conflict.EmployeeName);
                ApplyTableBodyCell(employeeCell, document, horizontal: XLAlignmentHorizontalValues.Left, bold: false);

                var dateCell = sheet.Cell(row, 2);
                dateCell.Value = SanitizeCellText(conflict.DateText);
                ApplyTableBodyCell(dateCell, document, horizontal: XLAlignmentHorizontalValues.Center, bold: false);

                var descriptionCell = sheet.Cell(row, 3);
                descriptionCell.Value = SanitizeCellText(conflict.Description);
                ApplyTableBodyCell(
                    descriptionCell,
                    document,
                    horizontal: XLAlignmentHorizontalValues.Left,
                    bold: false
                );

                sheet.Row(row).Height = Math.Clamp(EstimateWrappedLines(conflict.Description, 74) * 12 + 8, 22, 60);
                row++;
            }
        }

        row++;
        row = WriteSectionHeader(sheet, row, document, document.Labels.WarningsSection, columnCount);
        if (document.Warnings.Count == 0)
        {
            var emptyRange = sheet.Range(row, 1, row, columnCount);
            emptyRange.Merge();
            emptyRange.Value = SanitizeCellText(document.Labels.NoWarnings);
            ApplyRangeStyle(
                emptyRange,
                document.PageBackground,
                document.SecondaryText,
                document.GridBorder,
                new RangeStyleOptions
                {
                    FontSize = 9,
                    Horizontal = XLAlignmentHorizontalValues.Left,
                    Wrap = true,
                }
            );
            sheet.Row(row).Height = 22;
            row++;
        }
        else
        {
            foreach (var warning in document.Warnings)
            {
                var warningRange = sheet.Range(row, 1, row, columnCount);
                warningRange.Merge();
                warningRange.Value = SanitizeCellText(warning.Text);
                ApplyRangeStyle(
                    warningRange,
                    document.PageBackground,
                    document.PrimaryText,
                    document.GridBorder,
                    new RangeStyleOptions
                    {
                        FontSize = 9,
                        Horizontal = XLAlignmentHorizontalValues.Left,
                        Wrap = true,
                    }
                );
                sheet.Row(row).Height = Math.Clamp(EstimateWrappedLines(warning.Text, 100) * 12 + 8, 22, 60);
                row++;
            }
        }

        ApplyPageSetup(sheet, settings, document, 1, 1, Math.Max(2, row - 1), columnCount, keepTitles: false);
    }

    private static void WriteSheetTitle(
        IXLWorksheet sheet,
        ScheduleExportDocument document,
        string title,
        int columnCount
    )
    {
        var range = sheet.Range(1, 1, 1, columnCount);
        range.Merge();
        range.Value = SanitizeCellText(title);
        ApplyRangeStyle(
            range,
            document.HeaderBackground,
            document.PrimaryText,
            document.GridBorder,
            new RangeStyleOptions
            {
                Bold = true,
                FontSize = 13,
                Horizontal = XLAlignmentHorizontalValues.Left,
                Wrap = false,
            }
        );
        sheet.Row(1).Height = 24;
    }

    private static int WriteSectionHeader(
        IXLWorksheet sheet,
        int row,
        ScheduleExportDocument document,
        string title,
        int columnCount
    )
    {
        var range = sheet.Range(row, 1, row, columnCount);
        range.Merge();
        range.Value = SanitizeCellText(title);
        ApplyRangeStyle(
            range,
            document.PageBackground,
            document.PrimaryText,
            document.GridBorder,
            new RangeStyleOptions
            {
                Bold = true,
                FontSize = 10,
                Horizontal = XLAlignmentHorizontalValues.Left,
                Wrap = false,
            }
        );
        sheet.Row(row).Height = 20;
        return row + 1;
    }

    private static int WriteTableHeader(
        IXLWorksheet sheet,
        int row,
        ScheduleExportDocument document,
        IReadOnlyList<string> headers
    )
    {
        for (var index = 0; index < headers.Count; index++)
        {
            var cell = sheet.Cell(row, index + 1);
            cell.Value = SanitizeCellText(headers[index]);
            ApplyCellStyle(
                cell,
                document.HeaderBackground,
                document.PrimaryText,
                document.GridBorder,
                new CellStyleOptions
                {
                    Bold = true,
                    FontSize = 9,
                    Horizontal = XLAlignmentHorizontalValues.Left,
                    Wrap = true,
                }
            );
        }

        return row + 1;
    }

    private static void FillEmployeeCell(IXLCell cell, ScheduleExportEmployee employee, ScheduleExportDocument document)
    {
        var name = SanitizeCellText(employee.Name);
        var position = employee.Position?.Trim() ?? string.Empty;
        var showPosition = document.ShowPosition && position.Length > 0;

        if (showPosition)
        {
            var richText = cell.CreateRichText();
            richText
                .AddText(name)
                .SetBold()
                .SetFontColor(ParseColor(document.PrimaryText))
                .SetFontSize(ScheduleBodyFontSize);
            richText.AddNewLine();
            richText
                .AddText(SanitizeCellText(position))
                .SetFontColor(ParseColor(document.SecondaryText))
                .SetFontSize(ScheduleSecondaryFontSize);
        }
        else if (!string.IsNullOrEmpty(name))
        {
            cell.Value = name;
        }

        ApplyCellStyle(
            cell,
            document.PageBackground,
            document.PrimaryText,
            document.GridBorder,
            new CellStyleOptions
            {
                FontSize = ScheduleBodyFontSize,
                Horizontal = XLAlignmentHorizontalValues.Left,
                Wrap = true,
            }
        );
    }

    private static void ApplyTableBodyCell(
        IXLCell cell,
        ScheduleExportDocument document,
        XLAlignmentHorizontalValues horizontal,
        bool bold
    )
    {
        ApplyCellStyle(
            cell,
            document.PageBackground,
            document.PrimaryText,
            document.GridBorder,
            new CellStyleOptions
            {
                FontSize = 9,
                Horizontal = horizontal,
                Wrap = true,
                Bold = bold,
            }
        );
    }

    private static void ApplyCellStyle(
        IXLCell cell,
        string background,
        string foreground,
        string border,
        CellStyleOptions options
    )
    {
        var fill = ParseColor(background);
        var fontColor = ParseColor(foreground);
        var borderColor = ParseColor(border);

        cell.Style.Fill.BackgroundColor = fill;
        cell.Style.Font.FontName = FontName;
        cell.Style.Font.FontSize = options.FontSize;
        cell.Style.Font.FontColor = fontColor;
        cell.Style.Font.Bold = options.Bold;
        cell.Style.Alignment.Horizontal = options.Horizontal;
        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        cell.Style.Alignment.WrapText = options.Wrap;

        var borderStyle = options.BorderStyle;
        var styleBorder = cell.Style.Border;
        styleBorder.LeftBorder = borderStyle;
        styleBorder.RightBorder = borderStyle;
        styleBorder.TopBorder = borderStyle;
        styleBorder.BottomBorder = borderStyle;
        styleBorder.LeftBorderColor = borderColor;
        styleBorder.RightBorderColor = borderColor;
        styleBorder.TopBorderColor = borderColor;
        styleBorder.BottomBorderColor = borderColor;
    }

    private static void ApplyRangeStyle(
        IXLRange range,
        string background,
        string foreground,
        string border,
        RangeStyleOptions options
    )
    {
        var fill = ParseColor(background);
        var fontColor = ParseColor(foreground);
        var borderColor = ParseColor(border);

        range.Style.Fill.BackgroundColor = fill;
        range.Style.Font.FontName = FontName;
        range.Style.Font.FontSize = options.FontSize;
        range.Style.Font.FontColor = fontColor;
        range.Style.Font.Bold = options.Bold;
        range.Style.Alignment.Horizontal = options.Horizontal;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = options.Wrap;

        var styleBorder = range.Style.Border;
        styleBorder.LeftBorder = XLBorderStyleValues.Thin;
        styleBorder.RightBorder = XLBorderStyleValues.Thin;
        styleBorder.TopBorder = XLBorderStyleValues.Thin;
        styleBorder.BottomBorder = XLBorderStyleValues.Thin;
        styleBorder.LeftBorderColor = borderColor;
        styleBorder.RightBorderColor = borderColor;
        styleBorder.TopBorderColor = borderColor;
        styleBorder.BottomBorderColor = borderColor;
    }

    private static void ApplyPageSetup(
        IXLWorksheet sheet,
        ExportSettings settings,
        ScheduleExportDocument document,
        int firstRow,
        int firstColumn,
        int lastRow,
        int lastColumn,
        bool keepTitles
    )
    {
        var setup = sheet.PageSetup;
        setup.PaperSize = settings.PaperSize == ExportPaperSize.A3 ? XLPaperSize.A3Paper : XLPaperSize.A4Paper;
        setup.PageOrientation = XLPageOrientation.Landscape;
        setup.FitToPages(1, 0);
        setup.CenterHorizontally = true;
        setup.PageOrder = XLPageOrderValues.DownThenOver;
        setup.ShowGridlines = false;
        setup.Margins.Left = 0.2;
        setup.Margins.Right = 0.2;
        setup.Margins.Top = 0.2;
        setup.Margins.Bottom = 0.25;
        setup.Margins.Header = 0.1;
        setup.Margins.Footer = 0.1;

        setup.PrintAreas.Clear();
        setup.PrintAreas.Add(firstRow, firstColumn, lastRow, lastColumn);
        if (keepTitles)
        {
            setup.SetRowsToRepeatAtTop(1, 3);
            setup.SetColumnsToRepeatAtLeft(1, 1);
        }

        AddFooter(setup, document.Labels.PageFooterFormat);
    }

    private static void AddFooter(IXLPageSetup setup, string footerFormat)
    {
        var center = setup.Footer.Center;
        center.Clear(XLHFOccurrence.AllPages);

        var pagePlaceholder = footerFormat.IndexOf("{0}", StringComparison.Ordinal);
        var countPlaceholder = footerFormat.IndexOf("{1}", StringComparison.Ordinal);
        if (pagePlaceholder < 0 || countPlaceholder < 0 || countPlaceholder < pagePlaceholder)
        {
            center.AddText(footerFormat, XLHFOccurrence.AllPages);
            return;
        }

        var prefix = footerFormat[..pagePlaceholder];
        var middle = footerFormat[(pagePlaceholder + 3)..countPlaceholder];
        var suffix = footerFormat[(countPlaceholder + 3)..];

        if (prefix.Length > 0)
        {
            center.AddText(prefix, XLHFOccurrence.AllPages);
        }

        center.AddText(XLHFPredefinedText.PageNumber, XLHFOccurrence.AllPages);
        if (middle.Length > 0)
        {
            center.AddText(middle, XLHFOccurrence.AllPages);
        }

        center.AddText(XLHFPredefinedText.NumberOfPages, XLHFOccurrence.AllPages);
        if (suffix.Length > 0)
        {
            center.AddText(suffix, XLHFOccurrence.AllPages);
        }
    }

    private static int EstimateEmployeeLines(ScheduleExportEmployee employee, bool showPosition)
    {
        var lines = EstimateWrappedLines(employee.Name, 24);
        if (showPosition && !string.IsNullOrWhiteSpace(employee.Position))
        {
            lines += EstimateWrappedLines(employee.Position, 26);
        }

        return Math.Max(1, lines);
    }

    private static int EstimateWrappedLines(string? text, int maxCharactersPerLine)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        var total = 0;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var length = Math.Max(1, line.Length);
            total += Math.Max(1, (int)Math.Ceiling(length / (double)Math.Max(1, maxCharactersPerLine)));
        }

        return Math.Max(1, total);
    }

    private static string SanitizeCellText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var cleaned = new string(text.Where(IsValidXmlChar).ToArray());
        return cleaned.Length <= MaxCellTextLength ? cleaned : cleaned[..MaxCellTextLength];
    }

    private static bool IsValidXmlChar(char value) =>
        value is '\t' or '\n' or '\r' || (value >= 0x20 && value <= 0xD7FF) || (value >= 0xE000 && value <= 0xFFFD);

    private static string UniqueSheetName(string requestedName, HashSet<string> usedNames)
    {
        var name = SanitizeSheetName(requestedName, "Sheet");
        if (usedNames.Add(name))
        {
            return name;
        }

        for (var index = 2; index < 1000; index++)
        {
            var suffix = " (" + index.ToString(CultureInfo.InvariantCulture) + ")";
            var baseName = name.Length + suffix.Length <= 31 ? name : name[..(31 - suffix.Length)];
            var candidate = baseName + suffix;
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }

        return Guid.NewGuid().ToString("N")[..31];
    }

    private static string SanitizeSheetName(string? requestedName, string fallback)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var character in requestedName ?? string.Empty)
        {
            if (character is '\\' or '/' or '?' or '*' or '[' or ']' or ':')
            {
                continue;
            }

            if (IsValidXmlChar(character))
            {
                builder.Append(character);
            }
        }

        var name = builder.ToString().Trim().Trim('\'');
        if (name.Length == 0)
        {
            name = fallback;
        }

        return name.Length <= 31 ? name : name[..31];
    }

    private static XLColor ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return XLColor.Black;
        }

        var text = hex.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        try
        {
            return XLColor.FromHtml("#" + text);
        }
        catch (Exception)
        {
            return XLColor.Black;
        }
    }

    private sealed class CellStyleOptions
    {
        public double FontSize { get; init; } = 9;

        public bool Bold { get; init; }

        public XLAlignmentHorizontalValues Horizontal { get; init; } = XLAlignmentHorizontalValues.Left;

        public bool Wrap { get; init; } = true;

        public XLBorderStyleValues BorderStyle { get; init; } = XLBorderStyleValues.Thin;
    }

    private sealed class RangeStyleOptions
    {
        public double FontSize { get; init; } = 9;

        public bool Bold { get; init; }

        public XLAlignmentHorizontalValues Horizontal { get; init; } = XLAlignmentHorizontalValues.Left;

        public bool Wrap { get; init; } = true;
    }
}
