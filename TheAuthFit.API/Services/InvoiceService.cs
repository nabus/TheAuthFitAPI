using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Services;

public interface IInvoiceService
{
    /// <summary>Renders a GST-style tax invoice PDF for one order. Used by both
    /// OrdersController (customer's own order, payment must have succeeded) and
    /// AdminOrdersController (any order, no payment-status check - admin may need a copy
    /// regardless). Order must have its Items loaded (.Include(o => o.Items)).</summary>
    byte[] GenerateInvoice(Order order, AppUser user, UserAddress? address);
}

/// <summary>
/// Built with QuestPDF (Community license - free at this project's revenue scale, see
/// Program.cs) rather than a heavier reporting library, since the layout here is a single
/// fixed-shape page. Business details (legal name/GSTIN/address) come from the Business:*
/// appsettings section, which ships with placeholder values - fill in the real GSTIN before
/// this goes to production, since an invoice without one isn't a valid GST tax invoice.
/// </summary>
public class InvoiceService : IInvoiceService
{
    private readonly IConfiguration _config;
    public InvoiceService(IConfiguration config) => _config = config;

    public byte[] GenerateInvoice(Order order, AppUser user, UserAddress? address)
    {
        var legalName = _config["Business:LegalName"] ?? "The Auth Fit";
        var gstin = _config["Business:Gstin"];
        var bizAddress = _config["Business:Address"];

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
                            if (!string.IsNullOrWhiteSpace(bizAddress) && bizAddress != "REPLACE_ME")
                                c.Item().Text(bizAddress).FontSize(9);
                            if (!string.IsNullOrWhiteSpace(gstin) && gstin != "REPLACE_ME")
                                c.Item().Text($"GSTIN: {gstin}").FontSize(9);
                        });
                        row.ConstantItem(170).Column(c =>
                        {
                            c.Item().AlignRight().Text("TAX INVOICE").FontSize(14).Bold();
                            c.Item().AlignRight().Text($"Invoice #: {order.OrderNumber}").FontSize(9);
                            c.Item().AlignRight().Text($"Date: {order.PlacedAt:dd MMM yyyy}").FontSize(9);
                        });
                    });
                    col.Item().PaddingTop(10).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("Bill To").Bold();
                            c.Item().Text(string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName);
                            c.Item().Text(user.Phone);
                            if (address != null)
                            {
                                c.Item().Text(address.Line1);
                                if (!string.IsNullOrWhiteSpace(address.Line2)) c.Item().Text(address.Line2!);
                                c.Item().Text($"{address.City}, {address.State} {address.Pincode}");
                            }
                        });
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().AlignRight().Text($"Order status: {order.Status}");
                            c.Item().AlignRight().Text($"Payment status: {order.PaymentStatus}");
                        });
                    });

                    col.Item().PaddingTop(15).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(4);
                            c.RelativeColumn(2);
                            c.RelativeColumn(1);
                            c.RelativeColumn(2);
                            c.RelativeColumn(2);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Text("Item").Bold();
                            h.Cell().Text("Size / Color").Bold();
                            h.Cell().AlignRight().Text("Qty").Bold();
                            h.Cell().AlignRight().Text("Unit Price").Bold();
                            h.Cell().AlignRight().Text("Line Total").Bold();
                            h.Cell().ColumnSpan(5).PaddingTop(4).BorderBottom(1).BorderColor(Colors.Grey.Lighten1);
                        });

                        foreach (var item in order.Items)
                        {
                            var variant = string.Join(" / ", new[] { item.SizeSnapshot, item.ColorSnapshot }
                                .Where(s => !string.IsNullOrWhiteSpace(s)));
                            table.Cell().PaddingVertical(3).Text(item.ProductNameSnapshot);
                            table.Cell().PaddingVertical(3).Text(variant.Length > 0 ? variant : "-");
                            table.Cell().PaddingVertical(3).AlignRight().Text(item.Quantity.ToString());
                            table.Cell().PaddingVertical(3).AlignRight().Text($"Rs. {item.UnitPrice:F2}");
                            table.Cell().PaddingVertical(3).AlignRight().Text($"Rs. {item.LineTotal:F2}");
                        }
                    });

                    col.Item().PaddingTop(15).AlignRight().Column(c =>
                    {
                        c.Item().Text($"Subtotal: Rs. {order.Subtotal:F2}");
                        if (order.DiscountAmount > 0) c.Item().Text($"Discount: -Rs. {order.DiscountAmount:F2}");
                        c.Item().Text(order.ShippingFee > 0 ? $"Shipping: Rs. {order.ShippingFee:F2}" : "Shipping: Rs. 0.00 (Free)");
                        // Prices are GST-inclusive - this is the GST portion already counted in
                        // Subtotal above, shown for the buyer's reference only. It is NOT added
                        // again below: Total = Subtotal - Discount + Shipping.
                        c.Item().Text($"(Inclusive of GST: Rs. {order.TaxAmount:F2})").FontSize(9);
                        c.Item().PaddingTop(4).Text($"Total: Rs. {order.TotalAmount:F2}").Bold().FontSize(12);
                        if (!string.IsNullOrWhiteSpace(order.RefundId))
                            c.Item().PaddingTop(4).Text($"Refunded: Rs. {order.RefundedAmount:F2} on {order.RefundedAt:dd MMM yyyy}");
                    });
                });

                page.Footer().AlignCenter().Text("This is a computer-generated invoice and does not require a signature.")
                    .FontSize(8).FontColor(Colors.Grey.Darken1);
            });
        });

        return document.GeneratePdf();
    }
}
