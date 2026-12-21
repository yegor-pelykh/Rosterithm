using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rosterithm.Application.Export;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Services;

namespace Rosterithm.Desktop.Export;

public sealed record ScheduleImageLayoutInfo(double EffectiveBodyFontPoints, double Scale, bool IsHardToRead);

public sealed record ScheduleImageRenderResult(
    byte[] PngBytes,
    int PixelWidth,
    int PixelHeight,
    ScheduleImageLayoutInfo Layout
);

public static class ScheduleImageRenderer
{
    private const double Dpi = 300;
    private const double DipPerInch = 96;
    private const double MmPerInch = 25.4;
    private const double MarginMm = 5;
    private const double MarginDip = MarginMm / MmPerInch * DipPerInch;
    private const double TitleGapDip = 8;
    private const double BodyFontDip = 9.5;
    private const double StatusFontDip = 8.4;
    private const double HeaderWeekdayFontDip = 7.5;
    private const double HeaderDayFontDip = 9.5;
    private const double TitleFontDip = 18;
    private const double EmployeeNameFontDip = 9.5;
    private const double EmployeePositionFontDip = 8;
    private const double CellPadding = 1.5;
    private const double MinBodyFontPoints = 6.0;

    private static readonly Typeface RegularTypeface = new(
        new FontFamily(AppTypography.DefaultFontFamily),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal
    );

    private static readonly Typeface BoldTypeface = new(
        new FontFamily(AppTypography.DefaultFontFamily),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal
    );

    private static readonly Brush TextMeasureBrush = ParseBrush(AppColors.LightPrimaryText);

    public static ScheduleImageLayoutInfo Estimate(ScheduleExportDocument document, ExportPaperSize paperSize)
    {
        var layout = CalculateLayout(document, GetPageWidthDip(paperSize));
        return new ScheduleImageLayoutInfo(layout.EffectiveBodyFontPoints, layout.Scale, layout.IsHardToRead);
    }

    public static ScheduleImageRenderResult RenderPng(ScheduleExportDocument document, ExportPaperSize paperSize)
    {
        ScheduleImageRenderResult? result = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = RenderCore(document, paperSize);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result ?? throw new InvalidOperationException("PNG rendering did not produce a result.");
    }

    private static ScheduleImageRenderResult RenderCore(ScheduleExportDocument document, ExportPaperSize paperSize)
    {
        var pageWidth = GetPageWidthDip(paperSize);
        var layout = CalculateLayout(document, pageWidth);
        var pixelWidth = (int)Math.Round(pageWidth * Dpi / DipPerInch);
        var pixelHeight = (int)Math.Round(layout.ContentHeight * Dpi / DipPerInch);
        var pixelsPerDip = Dpi / DipPerInch;

        var pageBrush = ParseBrush(AppColors.LightSurface);
        var titleBrush = ParseBrush(document.PrimaryText);
        var headerBrush = ParseBrush(document.HeaderBackground);
        var weekendHeaderBrush = ParseBrush(document.HeaderWeekendBackground);
        var gridBorderBrush = ParseBrush(document.GridBorder);
        var secondaryBrush = ParseBrush(document.SecondaryText);
        var titleText = CreateFormattedText(
            document.Title,
            RegularTypeface,
            TitleFontDip,
            titleBrush,
            pixelsPerDip,
            bold: true
        );

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(pageBrush, null, new Rect(-2, -2, pageWidth + 4, layout.ContentHeight + 4));
            dc.DrawText(titleText, new Point(layout.Margin, layout.Margin));

            dc.PushTransform(new TranslateTransform(layout.GridLeft, layout.GridTop));
            dc.PushTransform(new ScaleTransform(layout.Scale, layout.Scale));

            var headerWeekdayHeight = layout.HeaderHeight * 0.42;
            var headerDayHeight = layout.HeaderHeight - headerWeekdayHeight;

            DrawCell(
                dc,
                new Rect(0, 0, layout.EmployeeWidth, layout.HeaderHeight),
                headerBrush,
                gridBorderBrush,
                document.Labels.EmployeeColumn,
                BoldTypeface,
                HeaderWeekdayFontDip + 0.5,
                titleBrush,
                pixelsPerDip,
                horizontal: HorizontalTextAlignment.Left,
                vertical: VerticalTextAlignment.Center,
                padding: 6,
                borderThickness: 1
            );

            for (var dayIndex = 0; dayIndex < document.Days.Count; dayIndex++)
            {
                var day = document.Days[dayIndex];
                var x = layout.EmployeeWidth + dayIndex * layout.DayWidth;
                var background = document.HighlightWeekends && day.IsWeekend ? weekendHeaderBrush : headerBrush;

                DrawCell(
                    dc,
                    new Rect(x, 0, layout.DayWidth, headerWeekdayHeight),
                    background,
                    gridBorderBrush,
                    day.Weekday,
                    RegularTypeface,
                    HeaderWeekdayFontDip,
                    secondaryBrush,
                    pixelsPerDip,
                    horizontal: HorizontalTextAlignment.Center,
                    vertical: VerticalTextAlignment.Center,
                    padding: 2,
                    borderThickness: 1
                );
                DrawCell(
                    dc,
                    new Rect(x, headerWeekdayHeight, layout.DayWidth, headerDayHeight),
                    background,
                    gridBorderBrush,
                    day.Day.ToString(CultureInfo.InvariantCulture),
                    BoldTypeface,
                    HeaderDayFontDip,
                    titleBrush,
                    pixelsPerDip,
                    horizontal: HorizontalTextAlignment.Center,
                    vertical: VerticalTextAlignment.Center,
                    padding: 2,
                    borderThickness: 1
                );
            }

            for (var employeeIndex = 0; employeeIndex < document.Employees.Count; employeeIndex++)
            {
                var employee = document.Employees[employeeIndex];
                var y = layout.HeaderHeight + employeeIndex * layout.RowHeight;

                DrawEmployeeCell(
                    dc,
                    new Rect(0, y, layout.EmployeeWidth, layout.RowHeight),
                    employee,
                    document,
                    gridBorderBrush,
                    titleBrush,
                    secondaryBrush,
                    pixelsPerDip
                );

                for (var dayIndex = 0; dayIndex < document.Days.Count; dayIndex++)
                {
                    var cell = dayIndex < employee.Cells.Count ? employee.Cells[dayIndex] : null;
                    var x = layout.EmployeeWidth + dayIndex * layout.DayWidth;
                    if (cell is null)
                    {
                        DrawCell(
                            dc,
                            new Rect(x, y, layout.DayWidth, layout.RowHeight),
                            ParseBrush(document.PageBackground),
                            gridBorderBrush,
                            string.Empty,
                            RegularTypeface,
                            BodyFontDip,
                            titleBrush,
                            pixelsPerDip,
                            horizontal: HorizontalTextAlignment.Center,
                            vertical: VerticalTextAlignment.Center,
                            padding: CellPadding,
                            borderThickness: 1
                        );
                        continue;
                    }

                    DrawCell(
                        dc,
                        new Rect(x, y, layout.DayWidth, layout.RowHeight),
                        ParseBrush(cell.Background),
                        ParseBrush(cell.Border),
                        cell.DisplayText,
                        RegularTypeface,
                        GetCellFontSize(cell, layout.DayWidth, pixelsPerDip),
                        ParseBrush(cell.Foreground),
                        pixelsPerDip,
                        horizontal: HorizontalTextAlignment.Center,
                        vertical: VerticalTextAlignment.Center,
                        padding: CellPadding,
                        borderThickness: cell.HasConflict ? 2.2 : 1,
                        bold: cell.HasConflict
                    );
                }
            }

            dc.Pop();
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, Dpi, Dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return new ScheduleImageRenderResult(
            stream.ToArray(),
            pixelWidth,
            pixelHeight,
            new ScheduleImageLayoutInfo(layout.EffectiveBodyFontPoints, layout.Scale, layout.IsHardToRead)
        );
    }

    private static void DrawEmployeeCell(
        DrawingContext dc,
        Rect bounds,
        ScheduleExportEmployee employee,
        ScheduleExportDocument document,
        Brush borderBrush,
        Brush primaryBrush,
        Brush secondaryBrush,
        double pixelsPerDip
    )
    {
        dc.DrawRectangle(ParseBrush(document.PageBackground), null, bounds);

        var padding = 6;
        var name = employee.Name ?? string.Empty;
        var position = employee.Position?.Trim() ?? string.Empty;
        var showPosition = document.ShowPosition && position.Length > 0;
        var nameText = CreateEllipsisText(
            name,
            BoldTypeface,
            EmployeeNameFontDip,
            primaryBrush,
            pixelsPerDip,
            Math.Max(1, bounds.Width - padding * 2)
        );
        var nameHeight = nameText.Height;

        if (!showPosition)
        {
            var y = bounds.Y + (bounds.Height - nameHeight) / 2;
            dc.DrawText(nameText, new Point(bounds.X + padding, y));
        }
        else
        {
            var positionText = CreateEllipsisText(
                position,
                RegularTypeface,
                EmployeePositionFontDip,
                secondaryBrush,
                pixelsPerDip,
                Math.Max(1, bounds.Width - padding * 2)
            );
            var totalHeight = nameHeight + positionText.Height;
            var nameY = bounds.Y + (bounds.Height - totalHeight) / 2;
            dc.DrawText(nameText, new Point(bounds.X + padding, nameY));
            dc.DrawText(positionText, new Point(bounds.X + padding, nameY + nameHeight));
        }

        var pen = new Pen(borderBrush, 1);
        pen.Freeze();
        dc.DrawRectangle(null, pen, bounds);
    }

    private static void DrawCell(
        DrawingContext dc,
        Rect bounds,
        Brush background,
        Brush borderBrush,
        string text,
        Typeface typeface,
        double fontSize,
        Brush foreground,
        double pixelsPerDip,
        HorizontalTextAlignment horizontal,
        VerticalTextAlignment vertical,
        double padding,
        double borderThickness,
        bool bold = false
    )
    {
        dc.DrawRectangle(background, null, bounds);

        var lines = string.IsNullOrEmpty(text)
            ? new List<string>()
            : WrapText(text, typeface, fontSize, Math.Max(4, bounds.Width - padding * 2), pixelsPerDip);
        if (lines.Count > 0)
        {
            var lineHeight = MeasureLineHeight(typeface, fontSize, pixelsPerDip);
            var totalHeight = lines.Count * lineHeight;
            var y =
                vertical == VerticalTextAlignment.Center
                    ? bounds.Y + (bounds.Height - totalHeight) / 2
                    : bounds.Y + padding;
            foreach (var line in lines)
            {
                var formatted = CreateFormattedText(line, typeface, fontSize, foreground, pixelsPerDip, bold: bold);
                var x = horizontal switch
                {
                    HorizontalTextAlignment.Center => bounds.X + (bounds.Width - formatted.Width) / 2,
                    HorizontalTextAlignment.Right => bounds.X + bounds.Width - padding - formatted.Width,
                    _ => bounds.X + padding,
                };
                dc.DrawText(formatted, new Point(x, y));
                y += lineHeight;
            }
        }

        var pen = new Pen(borderBrush, borderThickness);
        pen.Freeze();
        dc.DrawRectangle(null, pen, bounds);
    }

    private static LayoutInfo CalculateLayout(ScheduleExportDocument document, double pageWidth)
    {
        const double pixelsPerDip = Dpi / DipPerInch;
        var margin = MarginDip;
        var titleHeight = MeasureLineHeight(RegularTypeface, TitleFontDip, pixelsPerDip, bold: true);
        var gridTop = margin + titleHeight + TitleGapDip;
        var availableWidth = pageWidth - margin * 2;

        var dayWidth = Math.Max(
            31,
            Math.Max(
                MeasureWidth(RegularTypeface, BodyFontDip, "00:00", pixelsPerDip),
                MeasureWidth(RegularTypeface, HeaderWeekdayFontDip, "Wed", pixelsPerDip)
            ) + 10
        );

        var employeeWidth = 100.0;
        foreach (var employee in document.Employees)
        {
            employeeWidth = Math.Max(
                employeeWidth,
                MeasureWidth(BoldTypeface, EmployeeNameFontDip, employee.Name ?? string.Empty, pixelsPerDip)
            );
            if (document.ShowPosition && !string.IsNullOrWhiteSpace(employee.Position))
            {
                employeeWidth = Math.Max(
                    employeeWidth,
                    MeasureWidth(RegularTypeface, EmployeePositionFontDip, employee.Position, pixelsPerDip)
                );
            }
        }

        employeeWidth = Math.Min(190, Math.Max(110, employeeWidth + 16));
        var gridWidth = employeeWidth + document.Days.Count * dayWidth;

        var headerHeight =
            MeasureLineHeight(RegularTypeface, HeaderWeekdayFontDip, pixelsPerDip)
            + 6
            + MeasureLineHeight(BoldTypeface, HeaderDayFontDip, pixelsPerDip)
            + 6;

        var maxContentHeight = MeasureLineHeight(RegularTypeface, BodyFontDip, pixelsPerDip);
        foreach (var employee in document.Employees)
        {
            foreach (var cell in employee.Cells)
            {
                if (string.IsNullOrEmpty(cell.DisplayText))
                {
                    continue;
                }

                var fontSize = GetCellFontSize(cell, dayWidth, pixelsPerDip);
                var lines = WrapText(
                    cell.DisplayText,
                    RegularTypeface,
                    fontSize,
                    dayWidth - CellPadding * 2,
                    pixelsPerDip
                );
                var cellContentHeight = lines.Count * MeasureLineHeight(RegularTypeface, fontSize, pixelsPerDip);
                if (cellContentHeight > maxContentHeight)
                {
                    maxContentHeight = cellContentHeight;
                }
            }
        }

        var rowHeight = Math.Max(30, maxContentHeight + 6);
        var gridHeight = headerHeight + document.Employees.Count * rowHeight;

        var scale = Math.Max(0.1, availableWidth / Math.Max(1, gridWidth));
        var contentHeight = gridTop + gridHeight * scale + margin;
        var effectivePoints = BodyFontDip * scale * 72 / DipPerInch;
        var hardToRead = effectivePoints < MinBodyFontPoints || scale < 0.55;

        return new LayoutInfo
        {
            ContentHeight = contentHeight,
            Margin = margin,
            TitleHeight = titleHeight,
            GridLeft = margin,
            GridTop = gridTop,
            EmployeeWidth = employeeWidth,
            DayWidth = dayWidth,
            HeaderHeight = headerHeight,
            RowHeight = rowHeight,
            GridWidth = gridWidth,
            GridHeight = gridHeight,
            Scale = scale,
            EffectiveBodyFontPoints = effectivePoints,
            IsHardToRead = hardToRead,
        };
    }

    private static double GetCellFontSize(ScheduleExportCell cell, double dayWidth, double pixelsPerDip)
    {
        if (cell.Kind == ScheduleExportCellKind.Work)
        {
            return BodyFontDip;
        }

        var maxWidth = dayWidth - CellPadding * 2;
        var maxLines = cell.HasConflict ? 3 : 2;
        var bestSize = 7.0;
        var bestLines = int.MaxValue;
        for (var size = StatusFontDip; size >= 7.0; size -= 0.3)
        {
            var lines = WrapText(cell.DisplayText, RegularTypeface, size, maxWidth, pixelsPerDip).Count;
            if (lines <= maxLines && lines < bestLines)
            {
                bestLines = lines;
                bestSize = size;
                if (lines == 1)
                {
                    break;
                }
            }
        }

        return bestLines == int.MaxValue ? 7.0 : bestSize;
    }

    private static List<string> WrapText(
        string text,
        Typeface typeface,
        double fontSize,
        double maxWidth,
        double pixelsPerDip
    )
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            if (MeasureWidth(typeface, fontSize, paragraph, pixelsPerDip) <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = string.Empty;
            foreach (var word in words)
            {
                if (MeasureWidth(typeface, fontSize, word, pixelsPerDip) > maxWidth)
                {
                    if (current.Length > 0)
                    {
                        result.Add(current);
                        current = string.Empty;
                    }

                    var totalWidth = MeasureWidth(typeface, fontSize, word, pixelsPerDip);
                    var parts = Math.Max(2, (int)Math.Ceiling(totalWidth / maxWidth));
                    var partLength = (int)Math.Ceiling(word.Length / (double)parts);
                    for (var offset = 0; offset < word.Length; offset += partLength)
                    {
                        var length = Math.Min(partLength, word.Length - offset);
                        result.Add(word.Substring(offset, length));
                    }

                    continue;
                }

                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && MeasureWidth(typeface, fontSize, candidate, pixelsPerDip) > maxWidth)
                {
                    result.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            if (current.Length > 0)
            {
                result.Add(current);
            }
        }

        return result;
    }

    private static FormattedText CreateFormattedText(
        string text,
        Typeface typeface,
        double fontSize,
        Brush brush,
        double pixelsPerDip,
        bool bold
    )
    {
        var effectiveTypeface = bold ? BoldTypeface : typeface;
        return new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            effectiveTypeface,
            fontSize,
            brush,
            pixelsPerDip
        );
    }

    private static FormattedText CreateEllipsisText(
        string text,
        Typeface typeface,
        double fontSize,
        Brush brush,
        double pixelsPerDip,
        double maxWidth
    )
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush,
            pixelsPerDip
        )
        {
            MaxTextWidth = maxWidth,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1,
        };
        return formatted;
    }

    private static double MeasureWidth(Typeface typeface, double fontSize, string text, double pixelsPerDip)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            TextMeasureBrush,
            pixelsPerDip
        );
        return Math.Max(formatted.Width, formatted.WidthIncludingTrailingWhitespace);
    }

    private static double MeasureLineHeight(Typeface typeface, double fontSize, double pixelsPerDip, bool bold = false)
    {
        var formatted = new FormattedText(
            "Ag",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            bold ? BoldTypeface : typeface,
            fontSize,
            TextMeasureBrush,
            pixelsPerDip
        );
        return formatted.Height;
    }

    private static Brush ParseBrush(string? hex)
    {
        if (
            !AppThemeService.TryParseColor(hex, out var color)
            && !AppThemeService.TryParseColor(AppColors.LightPrimaryText, out color)
        )
        {
            return Brushes.Transparent;
        }

        return AppThemeService.CreateBrush(color);
    }

    private static double GetPageWidthDip(ExportPaperSize paperSize)
    {
        var widthMm = paperSize == ExportPaperSize.A3 ? 420.0 : 297.0;
        return widthMm / MmPerInch * DipPerInch;
    }

    private enum HorizontalTextAlignment
    {
        Left,
        Center,
        Right,
    }

    private enum VerticalTextAlignment
    {
        Top,
        Center,
    }

    private sealed class LayoutInfo
    {
        public double ContentHeight { get; init; }

        public double Margin { get; init; }

        public double TitleHeight { get; init; }

        public double GridLeft { get; init; }

        public double GridTop { get; init; }

        public double EmployeeWidth { get; init; }

        public double DayWidth { get; init; }

        public double HeaderHeight { get; init; }

        public double RowHeight { get; init; }

        public double GridWidth { get; init; }

        public double GridHeight { get; init; }

        public double Scale { get; init; }

        public double EffectiveBodyFontPoints { get; init; }

        public bool IsHardToRead { get; init; }
    }
}
