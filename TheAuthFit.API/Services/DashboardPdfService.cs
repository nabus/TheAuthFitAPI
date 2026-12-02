using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Services;

public interface IDashboardPdfService
{
    /// <summary>Renders the admin dashboard's current view (stat tiles, daily revenue, top
    /// products, order-status breakdown) as a single PDF report for the given date window.
    /// "since"/"until" are the inclusive calendar-date bounds actually used for the query, so
    /// the PDF's own header always matches what was aggregated - not just whatever the caller
    /// asked for (a requested range gets clamped/swapped before this is called).</summary>
    byte[] GenerateReport(DashboardSummaryDto summary, DateTime since, DateTime until);
}

/// <summary>
/// Built with QuestPDF (same library and Community license as InvoiceService) rather than a
/// client-side export, since the figures are computed server-side anyway and a PDF generated
/// from the same source data the admin is looking at is more trustworthy than a screenshot.
/// </summary>
public class DashboardPdfService : IDashboardPdfService
{
    private readonly IConfiguration _config;
    public DashboardPdfService(IConfiguration config) => _config = config;

    public byte[] GenerateReport(DashboardSummaryDto summary, DateTime since, DateTime until)
    {
        var legalName = _config["Business:LegalName"] ?? "The Auth Fit";

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(10));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(legalName).FontSize(18).Bold();
                            c.Item().Text("Admin Dashboard Report").FontSize(9);
                        });
                        row.ConstantItem(200).Column(c =>
                        {
                            c.Item().AlignRight().Text($"{since:dd MMM yyyy} - {until:dd MMM yyyy}").FontSize(10).Bold();
                            c.Item().AlignRight().Text($"Generated {DateTime.UtcNow:dd MMM yyyy HH:mm} UTC").FontSize(8);
                        });
                    });
                    col.Item().PaddingTop(10).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Spacing(14);

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(10).Column(c =>
                        {
                            c.Item().Text("Revenue").FontColor(Colors.Grey.Darken1).FontSize(9);
                            c.Item().Text($"Rs. {summary.TotalRevenue:N0}").Bold().FontSize(16);
                        });
                        row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(10).Column(c =>
                        {
                            c.Item().Text("Paid orders").FontColor(Colors.Grey.Darken1).FontSize(9);
                            c.Item().Text(summary.OrderCount.ToString()).Bold().FontSize(16);
                        });
                        row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(10).Column(c =>
                        {
                            c.Item().Text("Avg. order value").FontColor(Colors.Grey.Darken1).FontSize(9);
                            c.Item().Text($"Rs. {summary.AvgOrderValue:N0}").Bold().FontSize(16);
                        });
                    });

                    col.Item().Column(c =>
                    {
                        c.Item().Text("Order status").Bold().FontSize(12);
                        c.Item().PaddingTop(4).Table(table =>
                        {
                            table.ColumnsDefinition(cd => { cd.RelativeColumn(3); cd.RelativeColumn(1); });
                            table.Header(h =>
                            {
                                h.Cell().Text("Status").Bold();
                                h.Cell().AlignRight().Text("Count").Bold();
                                h.Cell().ColumnSpan(2).PaddingTop(4).BorderBottom(1).BorderColor(Colors.Grey.Lighten1);
                            });
                            if (summary.StatusBreakdown.Count == 0)
                            {
                                table.Cell().ColumnSpan(2).PaddingVertical(4).Text("No orders in this window.").FontColor(Colors.Grey.Darken1);
                            }
                            foreach (var s in summary.StatusBreakdown)
                            {
                                table.Cell().PaddingVertical(3).Text(s.Status);
                                table.Cell().PaddingVertical(3).AlignRight().Text(s.Count.ToString());
                            }
                        });
                    });

                    col.Item().Column(c =>
                    {
                        c.Item().Text("Top products").Bold().FontSize(12);
                        c.Item().PaddingTop(4).Table(table =>
                        {
                            table.ColumnsDefinition(cd => { cd.RelativeColumn(4); cd.RelativeColumn(2); cd.RelativeColumn(2); });
                            table.Header(h =>
                            {
                                h.Cell().Text("Product").Bold();
                                h.Cell().AlignRight().Text("Units sold").Bold();
                                h.Cell().AlignRight().Text("Revenue").Bold();
                                h.Cell().ColumnSpan(3).PaddingTop(4).BorderBottom(1).BorderColor(Colors.Grey.Lighten1);
                            });
                            if (summary.TopProducts.Count == 0)
                            {
                                table.Cell().ColumnSpan(3).PaddingVertical(4).Text("No sales in this window yet.").FontColor(Colors.Grey.Darken1);
                            }
                            foreach (var p in summary.TopProducts)
                            {
                                table.Cell().PaddingVertical(3).Text(p.ProductName);
                                table.Cell().PaddingVertical(3).AlignRight().Text(p.UnitsSold.ToString());
                                table.Cell().PaddingVertical(3).AlignRight().Text($"Rs. {p.Revenue:F2}");
                            }
                        });
                    });

                    col.Item().Column(c =>
                    {
                        c.Item().Text("Daily revenue").Bold().FontSize(12);

                        // Only days with at least one order - "Daily" is a dense series (every
                        // calendar day in the window, zero-filled) so the chart on screen has no
                        // gaps, but printing every zero day for a 90/180/365-day range makes an
                        // unreadably long, mostly-empty chart/table in the PDF.
                        var activeDays = summary.Daily.Where(d => d.Orders > 0).ToList();

                        if (activeDays.Count == 0)
                        {
                            c.Item().PaddingTop(4).Text("No paid orders in this window.").FontColor(Colors.Grey.Darken1);
                        }
                        else
                        {
                            // A PDF can't render a hover tooltip, so instead of the on-screen
                            // chart's hover-to-reveal behaviour, each bar prints its own revenue
                            // figure and date directly above/below it. Capped to a sane number of
                            // bars so they stay legible and the row doesn't overflow the page width
                            // (every day is still in the table below, uncapped).
                            const int maxChartBars = 60;
                            var chartDays = activeDays.Count > maxChartBars
                                ? activeDays.Skip(activeDays.Count - maxChartBars).ToList()
                                : activeDays;
                            if (activeDays.Count > maxChartBars)
                                c.Item().PaddingTop(2).Text($"Chart shows the most recent {maxChartBars} of {activeDays.Count} days with sales - every day is listed in the table below.")
                                    .FontSize(8).FontColor(Colors.Grey.Darken1);

                            var maxRevenue = chartDays.Max(d => d.Revenue);
                            var barWidth = chartDays.Count <= 12 ? 32 : chartDays.Count <= 30 ? 18 : 10;

                            c.Item().PaddingTop(10).Height(150).Row(row =>
                            {
                                row.Spacing(3);
                                foreach (var d in chartDays)
                                {
                                    var barHeight = maxRevenue <= 0 ? 4f : Math.Max(4f, (float)(d.Revenue / maxRevenue) * 90f);
                                    row.ConstantItem(barWidth).AlignBottom().Column(bar =>
                                    {
                                        bar.Item().AlignCenter().Text($"{d.Revenue:N0}").FontSize(5).FontColor(Colors.Grey.Darken2);
                                        bar.Item().PaddingTop(2).Height(barHeight).Background("#B8863F");
                                        bar.Item().PaddingTop(2).AlignCenter().Text(d.Date.ToString("d MMM")).FontSize(5).FontColor(Colors.Grey.Darken1);
                                    });
                                }
                            });
                        }

                        c.Item().PaddingTop(14).Table(table =>
                        {
                            table.ColumnsDefinition(cd => { cd.RelativeColumn(2); cd.RelativeColumn(2); cd.RelativeColumn(1); });
                            table.Header(h =>
                            {
                                h.Cell().Text("Date").Bold();
                                h.Cell().AlignRight().Text("Revenue").Bold();
                                h.Cell().AlignRight().Text("Orders").Bold();
                                h.Cell().ColumnSpan(3).PaddingTop(4).BorderBottom(1).BorderColor(Colors.Grey.Lighten1);
                            });
                            if (activeDays.Count == 0)
                            {
                                table.Cell().ColumnSpan(3).PaddingVertical(4).Text("No paid orders in this window.").FontColor(Colors.Grey.Darken1);
                            }
                            foreach (var d in activeDays)
                            {
                                table.Cell().PaddingVertical(2).Text(d.Date.ToString("dd MMM yyyy"));
                                table.Cell().PaddingVertical(2).AlignRight().Text($"Rs. {d.Revenue:F2}");
                                table.Cell().PaddingVertical(2).AlignRight().Text(d.Orders.ToString());
                            }
                        });
                    });
                });

                page.Footer().AlignCenter()
                    .DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1))
                    .Text(x =>
                    {
                        x.Span("Page ");
                        x.CurrentPageNumber();
                        x.Span(" of ");
                        x.TotalPages();
                    });
            });
        });

        return document.GeneratePdf();
    }
}
