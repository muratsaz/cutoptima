using System.Globalization;
using System.Text;
using System.Text.Json;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CutOptima.Infrastructure.Pdf;

public sealed class QuestPdfCutSheetGenerator : ICutSheetPdfGenerator
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] PieceColors =
    [
        "#DBEAFE", "#E0E7FF", "#FCE7F3", "#FEF3C7", "#CCFBF1", "#EDE9FE", "#FFEDD5", "#E0F2FE"
    ];

    static QuestPdfCutSheetGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = true;
    }

    public byte[] GenerateCutSheetPdf(CuttingJob job)
    {
        var orders = ParseOrdersFromRequest(job.RequestPayloadJson, job.Mode);
        var unfulfilled = ParseUnfulfilledOrders(job.UnfulfilledOrdersJson);
        var orderedPatterns = job.Patterns.OrderBy(p => p.PatternIndex).ToList();

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9).FontColor("#0F172A"));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("CutOptima — Üretim Kesim Emri (Cut Sheet)")
                                .FontSize(14).Bold().FontColor("#0F172A");
                            c.Item().Text($"İş No: {job.JobNumber}  |  Mod: {(job.Mode == CuttingMode.Roll1D ? "1D Rulo Dilimleme" : "2D Levha Giyotin Kesimi")}")
                                .FontSize(9).FontColor("#475569");
                        });
                        row.ConstantItem(150).AlignRight().Column(c =>
                        {
                            var statusText = job.ProductionStatus switch
                            {
                                ProductionStatus.Approved => "ONAYLANDI (REZERVE)",
                                ProductionStatus.Executed => "TAMAMLANDI (TÜKETİLDİ)",
                                _ => "TASLAK"
                            };
                            c.Item().Background(job.ProductionStatus == ProductionStatus.Executed ? "#DCFCE7" : "#DBEAFE")
                                .Padding(4)
                                .Text(statusText).FontSize(8).Bold().FontColor("#1E3A8A").AlignCenter();
                            c.Item().PaddingTop(2)
                                .Text($"Tarih (UTC): {(job.ApprovedAtUtc ?? job.CreatedAtUtc):yyyy-MM-dd HH:mm}")
                                .FontSize(8).FontColor("#64748B").AlignRight();
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1).LineColor("#CBD5E1");
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(10);

                    // 1. Machine & KPI Summary
                    col.Item().Row(row =>
                    {
                        row.Spacing(10);
                        row.RelativeItem().Border(1).BorderColor("#CBD5E1").Padding(8).Column(c =>
                        {
                            c.Spacing(3);
                            c.Item().Text("Makine Profili ve Ölçü Birimleri").Bold().FontSize(10);
                            c.Item().Text($"Makine: {job.MachineProfile?.Name ?? "-"} ({job.MachineProfile?.Code ?? "-"})");
                            c.Item().Text($"Kerf (Bıçak Kalınlığı): {Fmt(job.MachineProfile?.KerfMm ?? 0m)} mm");
                            if (job.Mode == CuttingMode.Roll1D)
                            {
                                c.Item().Text($"Kenar Firesi (Sol/Sağ): {Fmt(job.MachineProfile?.EdgeTrimLeftMm ?? 0m)} / {Fmt(job.MachineProfile?.EdgeTrimRightMm ?? 0m)} mm");
                                c.Item().Text($"Maks. Bıçak: {job.MachineProfile?.MaxKnives ?? 0}  |  Min. Artık Eni: {Fmt(job.MachineProfile?.MinRemnantWidthMm ?? 0m)} mm");
                                c.Item().Text("Birimler: En (mm), Rulo Boyu (m)");
                            }
                            else
                            {
                                c.Item().Text($"2D Kenar Firesi: {Fmt(job.MachineProfile?.EdgeTrim2DMm ?? 0m)} mm");
                                c.Item().Text($"Min. Artık Eşiği: {Fmt(job.MachineProfile?.MinRemnantWidthMm ?? 0m)} × {Fmt(job.MachineProfile?.MinRemnantHeightMm ?? 0m)} mm");
                                c.Item().Text("Birimler: En/Boy (mm), Alan (mm²)");
                            }
                        });

                        row.RelativeItem().Border(1).BorderColor("#CBD5E1").Padding(8).Column(c =>
                        {
                            c.Spacing(3);
                            c.Item().Text("Plan Özeti ve Verimlilik").Bold().FontSize(10);
                            var stockUnit = job.Mode == CuttingMode.Roll1D ? "Rulo" : "Levha";
                            c.Item().Text($"Kullanılan Stok: {job.TotalStockUsed} {stockUnit}  |  Desen Sayısı: {orderedPatterns.Count}");
                            c.Item().Text($"Verimlilik: %{Fmt(job.TotalEfficiencyPercent)}  |  Atık Fire: %{Fmt(job.TotalWastePercent)}");
                            c.Item().Text(job.Mode == CuttingMode.Roll1D
                                ? $"Kullanılabilir Artık: {Fmt(job.TotalReusableRemnant)} mm  |  Setup: {job.UniqueSetups ?? 0} (Değişim: {job.KnifeChanges ?? 0})"
                                : $"Kullanılabilir Artık Alanı: {Fmt(job.TotalReusableRemnant)} mm²");
                            c.Item().Text($"Çözüm Durumu: {job.SolverStatus}  |  Strateji: {job.SelectedStrategy}");
                            c.Item().Text($"Toplam Maliyet: {Fmt(job.TotalCost)}");
                        });
                    });

                    // 2. Reserved / Used Stock Table
                    col.Item().Text("Kullanılan / Rezerve Edilen Stoklar").Bold().FontSize(10);
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(1);
                            cols.RelativeColumn(1.5f);
                        });
                        table.Header(h =>
                        {
                            HeaderCell(h, "Stok Kodu");
                            HeaderCell(h, job.Mode == CuttingMode.Roll1D ? "Ölçü (En × Boy)" : "Ölçü (En × Boy)");
                            HeaderCell(h, "Adet");
                            HeaderCell(h, "Rezervasyon Durumu");
                        });

                        var stockRows = orderedPatterns
                            .GroupBy(p => p.StockCode)
                            .Select(g => new
                            {
                                Code = g.Key,
                                First = g.First(),
                                Qty = job.Mode == CuttingMode.Roll1D ? g.Sum(x => Math.Max(1, x.RepeatCount)) : g.Count()
                            }).ToList();

                        foreach (var sr in stockRows)
                        {
                            var res = job.Reservations.FirstOrDefault(r => r.StockItem?.Code == sr.Code || r.StockItemId == sr.First.StockItemId);
                            var dimText = job.Mode == CuttingMode.Roll1D
                                ? $"{Fmt(sr.First.StockWidthMm)} mm × {Fmt(sr.First.StockLengthM ?? 0m)} m"
                                : $"{Fmt(sr.First.StockWidthMm)} × {Fmt(sr.First.StockHeightMm ?? 0m)} mm";
                            BodyCell(table, sr.Code);
                            BodyCell(table, dimText);
                            BodyCell(table, $"{sr.Qty} {(job.Mode == CuttingMode.Roll1D ? "Rulo" : "Levha")}");
                            BodyCell(table, res is null ? "-" : res.Status.ToString());
                        }
                    });

                    // 3. Order Items Table
                    col.Item().Text("Sipariş Kalemleri ve Adetleri").Bold().FontSize(10);
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(2.5f);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(1.5f);
                            cols.RelativeColumn(1);
                        });
                        table.Header(h =>
                        {
                            HeaderCell(h, "Parça / Şerit Etiketi");
                            HeaderCell(h, job.Mode == CuttingMode.Roll1D ? "Genişlik (mm)" : "En × Boy (mm)");
                            HeaderCell(h, job.Mode == CuttingMode.Roll1D ? "Gerekli Boy (m)" : "Dönüş İzni");
                            HeaderCell(h, "Talep Adedi");
                        });

                        foreach (var o in orders)
                        {
                            BodyCell(table, o.Label);
                            BodyCell(table, job.Mode == CuttingMode.Roll1D
                                ? $"{Fmt(o.WidthMm)} mm"
                                : $"{Fmt(o.WidthMm)} × {Fmt(o.HeightMm ?? 0m)} mm");
                            BodyCell(table, job.Mode == CuttingMode.Roll1D
                                ? (o.RequiredLengthM.HasValue ? $"{Fmt(o.RequiredLengthM.Value)} m" : "Standart")
                                : (o.AllowRotation ? "Serbest (90°)" : "Kilitli (Lif Yönü)"));
                            BodyCell(table, o.Quantity.ToString(Inv));
                        }
                    });

                    if (unfulfilled.Count > 0)
                    {
                        col.Item().Background("#FEF3C7").Border(1).BorderColor("#F59E0B").Padding(6).Column(c =>
                        {
                            c.Item().Text("Kısmi Plan Uyarısı — Karşılanamayan Sipariş Kalemleri").Bold().FontColor("#92400E");
                            foreach (var u in unfulfilled)
                                c.Item().Text($"• {u.Label}: İstenen {u.Requested}, Karşılanan {u.Fulfilled}, Eksik {u.Shortfall}").FontColor("#92400E");
                        });
                    }

                    // 4. Pattern Pages (one page per pattern for clean multi-pattern readability)
                    foreach (var p in orderedPatterns)
                    {
                        col.Item().PageBreak();
                        RenderPatternSection(col, job, p);
                    }
                });

                page.Footer().AlignCenter().Text(txt =>
                {
                    txt.Span($"CutOptima Üretim Emri  •  {job.JobNumber}  •  Sayfa ").FontSize(8).FontColor("#64748B");
                    txt.CurrentPageNumber().FontSize(8).FontColor("#64748B");
                    txt.Span(" / ").FontSize(8).FontColor("#64748B");
                    txt.TotalPages().FontSize(8).FontColor("#64748B");
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static void RenderPatternSection(ColumnDescriptor col, CuttingJob job, CuttingPattern p)
    {
        var is1D = job.Mode == CuttingMode.Roll1D;
        var title = is1D
            ? $"Desen #{p.PatternIndex} — Stok: {p.StockCode} ({Fmt(p.StockWidthMm)} mm × {Fmt(p.StockLengthM ?? 0m)} m) — Tekrar: {p.RepeatCount} Rulo"
            : $"Desen #{p.PatternIndex} — Stok: {p.StockCode} ({Fmt(p.StockWidthMm)} × {Fmt(p.StockHeightMm ?? 0m)} mm)";

        col.Item().Background("#F1F5F9").Padding(6).Column(h =>
        {
            h.Item().Text(title).Bold().FontSize(11);
            h.Item().Text(is1D
                ? $"Verimlilik: %{Fmt(p.EfficiencyPercent)}  |  Atık Fire: %{Fmt(p.WastePercent)}  |  Kullanılan Bıçak: {p.KnivesUsed ?? 0}  |  Setup Anahtarı: {p.PhysicalSetupKey ?? "-"}"
                : $"Verimlilik: %{Fmt(p.EfficiencyPercent)}  |  Atık Fire: %{Fmt(p.WastePercent)}  |  Desen İmzası: {p.PatternSignature}")
                .FontSize(8.5f).FontColor("#475569");
        });

        if (is1D)
        {
            var layout1D = Parse1DLayout(p.LayoutJson);
            var remnants1D = Parse1DRemnants(p.RemnantsJson);
            var svg1D = Build1DSvg(p, layout1D, remnants1D);

            col.Item().Border(1).BorderColor("#CBD5E1").Padding(6)
                .Svg(svg1D).FitWidth();

            // Knife positions summary
            var knivesStr = layout1D.KnifePositions.Count > 0
                ? string.Join(" mm, ", layout1D.KnifePositions.Select(k => Fmt(k))) + " mm"
                : "Yok";
            col.Item().Text($"Bıçak Konumları (X): {knivesStr}   |   Tekrar Sayısı: {p.RepeatCount} Rulo").Bold().FontSize(9);

            // Strips table
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.RelativeColumn(2.5f);
                    cols.RelativeColumn(1.5f);
                    cols.RelativeColumn(1.5f);
                    cols.RelativeColumn(1.5f);
                });
                table.Header(h =>
                {
                    HeaderCell(h, "Şerit Etiketi");
                    HeaderCell(h, "Genişlik (mm)");
                    HeaderCell(h, "Başlangıç X (mm)");
                    HeaderCell(h, "Bitiş X (mm)");
                });
                foreach (var s in layout1D.Strips)
                {
                    BodyCell(table, s.Label);
                    BodyCell(table, Fmt(s.WidthMm));
                    BodyCell(table, Fmt(s.XStartMm));
                    BodyCell(table, Fmt(s.XEndMm));
                }
            });

            if (remnants1D.Count > 0)
            {
                col.Item().Text("Oluşan Kullanılabilir Artıklar (1D)").Bold().FontSize(9);
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(1.5f);
                        cols.RelativeColumn(1.5f);
                        cols.RelativeColumn(2);
                        cols.RelativeColumn(1);
                    });
                    table.Header(h =>
                    {
                        HeaderCell(h, "Artık Genişliği (mm)");
                        HeaderCell(h, "Rulo Boyu (m)");
                        HeaderCell(h, "Konum (X Başlangıç–Bitiş)");
                        HeaderCell(h, "Adet (Tekrar)");
                    });
                    foreach (var r in remnants1D)
                    {
                        BodyCell(table, Fmt(r.WidthMm));
                        BodyCell(table, Fmt(p.StockLengthM ?? 0m));
                        BodyCell(table, $"{Fmt(r.XStartMm)} – {Fmt(r.XEndMm)} mm");
                        BodyCell(table, p.RepeatCount.ToString(Inv));
                    }
                });
            }
        }
        else
        {
            var pieces2D = Parse2DPieces(p.LayoutJson);
            var steps2D = Parse2DCutSteps(p.CutStepsJson);
            var remnants2D = Parse2DRemnants(p.RemnantsJson);
            var stockH = p.StockHeightMm ?? 1000m;
            var bounds = ComputeSubSheetBounds(p.StockWidthMm, stockH, steps2D);
            var svg2D = Build2DSvg(p.StockWidthMm, stockH, pieces2D, steps2D, remnants2D, bounds);

            col.Item().Border(1).BorderColor("#CBD5E1").Padding(6)
                .Svg(svg2D).FitWidth();

            // Sequential guillotine cut steps table
            col.Item().Text($"Sıralı Giyotin Kesim Adımları ({steps2D.Count} Adım)").Bold().FontSize(9);
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.ConstantColumn(32);
                    cols.RelativeColumn(1);
                    cols.RelativeColumn(1);
                    cols.RelativeColumn(1.2f);
                    cols.RelativeColumn(2);
                    cols.RelativeColumn(1.5f);
                });
                table.Header(h =>
                {
                    HeaderCell(h, "#");
                    HeaderCell(h, "Üst Levha");
                    HeaderCell(h, "Yön");
                    HeaderCell(h, "Konum (mm)");
                    HeaderCell(h, "Alt Levha Sınırı (mm)");
                    HeaderCell(h, "Alt Parçalar");
                });
            foreach (var st in steps2D)
            {
                var hasParent = bounds.TryGetValue(st.ParentNodeId, out var rect);
                var isVert = st.IsVertical;
                var dir = isVert ? "Dikey (V)" : "Yatay (H)";
                var spanText = hasParent
                    ? (isVert
                        ? $"X={Fmt(st.PositionMm)}, Y:[{Fmt(rect.Y)}..{Fmt(rect.Y + rect.H)}]"
                        : $"Y={Fmt(st.PositionMm)}, X:[{Fmt(rect.X)}..{Fmt(rect.X + rect.W)}]")
                    : $"{Fmt(st.PositionMm)}";

                BodyCell(table, st.StepIndex.ToString(Inv));
                BodyCell(table, st.ParentNodeId);
                BodyCell(table, dir);
                BodyCell(table, $"{Fmt(st.PositionMm)} (Kerf {Fmt(st.KerfMm)})");
                BodyCell(table, spanText);
                BodyCell(table, string.IsNullOrEmpty(st.ChildBId) ? st.ChildAId : $"{st.ChildAId} / {st.ChildBId}");
            }
            });

            if (remnants2D.Count > 0)
            {
                col.Item().Text("Oluşan Kullanılabilir Artıklar (2D)").Bold().FontSize(9);
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(1.5f);
                        cols.RelativeColumn(2);
                        cols.RelativeColumn(2);
                    });
                    table.Header(h =>
                    {
                        HeaderCell(h, "Düğüm");
                        HeaderCell(h, "Ölçü (En × Boy mm)");
                        HeaderCell(h, "Konum (X, Y mm)");
                    });
                    foreach (var r in remnants2D)
                    {
                        BodyCell(table, r.NodeId);
                        BodyCell(table, $"{Fmt(r.WidthMm)} × {Fmt(r.HeightMm)} mm");
                        BodyCell(table, $"({Fmt(r.XMm)}, {Fmt(r.YMm)})");
                    }
                });
            }
        }
    }

    // -----------------------------------------------------------------------
    // Sub-sheet bounds calculation (exact S0 replay matching Phase 3 SVG map)
    // -----------------------------------------------------------------------
    public readonly record struct SubSheetRect(decimal X, decimal Y, decimal W, decimal H);

    public static Dictionary<string, SubSheetRect> ComputeSubSheetBounds(
        decimal stockWidthMm,
        decimal stockHeightMm,
        List<CutStep2D> cutSteps)
    {
        var map = new Dictionary<string, SubSheetRect>(StringComparer.Ordinal)
        {
            ["S0"] = new SubSheetRect(0m, 0m, stockWidthMm, stockHeightMm)
        };

        foreach (var step in cutSteps.OrderBy(s => s.StepIndex))
        {
            if (!map.TryGetValue(step.ParentNodeId, out var parent))
                continue;

            var kerf = Math.Max(0m, step.KerfMm);
            if (step.IsVertical)
            {
                var offset = step.OffsetMm ?? (step.PositionMm - parent.X);
                var w1 = Math.Max(0m, offset);
                var w2 = Math.Max(0m, parent.W - w1 - kerf);
                if (!string.IsNullOrEmpty(step.ChildAId))
                    map[step.ChildAId] = new SubSheetRect(parent.X, parent.Y, w1, parent.H);
                if (!string.IsNullOrEmpty(step.ChildBId))
                    map[step.ChildBId] = new SubSheetRect(parent.X + w1 + kerf, parent.Y, w2, parent.H);
            }
            else
            {
                var offset = step.OffsetMm ?? (step.PositionMm - parent.Y);
                var h1 = Math.Max(0m, offset);
                var h2 = Math.Max(0m, parent.H - h1 - kerf);
                if (!string.IsNullOrEmpty(step.ChildAId))
                    map[step.ChildAId] = new SubSheetRect(parent.X, parent.Y, parent.W, h1);
                if (!string.IsNullOrEmpty(step.ChildBId))
                    map[step.ChildBId] = new SubSheetRect(parent.X, parent.Y + h1 + kerf, parent.W, h2);
            }
        }

        return map;
    }

    // -----------------------------------------------------------------------
    // Vectorial SVG Generators (1D & 2D)
    // -----------------------------------------------------------------------
    private static string Build1DSvg(CuttingPattern p, Layout1DData layout, List<Remnant1DData> remnants)
    {
        const double svgW = 720;
        const double svgH = 140;
        const double padL = 24;
        const double padR = 24;
        const double barY = 36;
        const double barH = 62;
        var scaleX = (svgW - padL - padR) / Math.Max(1.0, (double)p.StockWidthMm);

        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {svgW} {svgH}\">");
        // Mother roll background (scrap)
        sb.AppendLine($"<rect x=\"{F(padL)}\" y=\"{F(barY)}\" width=\"{F(svgW - padL - padR)}\" height=\"{F(barH)}\" fill=\"#E2E8F0\" stroke=\"#334155\" stroke-width=\"1.2\" />");

        // Edge trims
        if (layout.EdgeTrimLeftMm > 0)
        {
            var tw = (double)layout.EdgeTrimLeftMm * scaleX;
            sb.AppendLine($"<rect x=\"{F(padL)}\" y=\"{F(barY)}\" width=\"{F(tw)}\" height=\"{F(barH)}\" fill=\"#FECACA\" stroke=\"#DC2626\" stroke-width=\"0.6\" />");
        }
        if (layout.EdgeTrimRightMm > 0)
        {
            var tw = (double)layout.EdgeTrimRightMm * scaleX;
            var tx = padL + ((double)p.StockWidthMm - (double)layout.EdgeTrimRightMm) * scaleX;
            sb.AppendLine($"<rect x=\"{F(tx)}\" y=\"{F(barY)}\" width=\"{F(tw)}\" height=\"{F(barH)}\" fill=\"#FECACA\" stroke=\"#DC2626\" stroke-width=\"0.6\" />");
        }

        // Strips
        for (var i = 0; i < layout.Strips.Count; i++)
        {
            var s = layout.Strips[i];
            var x = padL + (double)s.XStartMm * scaleX;
            var w = Math.Max(1.0, (double)s.WidthMm * scaleX);
            var fill = PieceColors[i % PieceColors.Length];
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(barY)}\" width=\"{F(w)}\" height=\"{F(barH)}\" fill=\"{fill}\" stroke=\"#1D4ED8\" stroke-width=\"1\" />");
            if (w >= 34)
            {
                var cx = x + w / 2.0;
                sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(barY + 26)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"9\" font-weight=\"bold\" fill=\"#0F172A\">{Esc(Truncate(s.Label, 14))}</text>");
                sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(barY + 42)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"8\" fill=\"#334155\">{Fmt(s.WidthMm)} mm</text>");
            }
        }

        // Reusable remnants
        foreach (var r in remnants)
        {
            var x = padL + (double)r.XStartMm * scaleX;
            var w = Math.Max(1.0, (double)r.WidthMm * scaleX);
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(barY)}\" width=\"{F(w)}\" height=\"{F(barH)}\" fill=\"#BBF7D0\" stroke=\"#15803D\" stroke-width=\"1\" stroke-dasharray=\"4,2\" />");
            if (w >= 30)
            {
                var cx = x + w / 2.0;
                sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(barY + 34)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"8\" font-weight=\"bold\" fill=\"#166534\">Artık {Fmt(r.WidthMm)}</text>");
            }
        }

        // Knife positions
        foreach (var k in layout.KnifePositions)
        {
            var kx = padL + (double)k * scaleX;
            sb.AppendLine($"<line x1=\"{F(kx)}\" y1=\"{F(barY - 12)}\" x2=\"{F(kx)}\" y2=\"{F(barY + barH + 12)}\" stroke=\"#DC2626\" stroke-width=\"1.2\" stroke-dasharray=\"3,2\" />");
            sb.AppendLine($"<text x=\"{F(kx)}\" y=\"{F(barY - 15)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"7.5\" fill=\"#B91C1C\">{Fmt(k)}</text>");
        }

        // Ruler endpoints
        sb.AppendLine($"<text x=\"{F(padL)}\" y=\"{F(barY + barH + 26)}\" font-family=\"Arial\" font-size=\"8\" fill=\"#475569\">0 mm</text>");
        sb.AppendLine($"<text x=\"{F(svgW - padR)}\" y=\"{F(barY + barH + 26)}\" text-anchor=\"end\" font-family=\"Arial\" font-size=\"8\" fill=\"#475569\">{Fmt(p.StockWidthMm)} mm (Boy: {Fmt(p.StockLengthM ?? 0m)} m)</text>");
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static string Build2DSvg(
        decimal stockW,
        decimal stockH,
        List<Piece2DData> pieces,
        List<CutStep2D> steps,
        List<Remnant2DData> remnants,
        Dictionary<string, SubSheetRect> bounds)
    {
        const double maxW = 700;
        const double maxH = 220;
        const double pad = 16;
        var scale = Math.Min((maxW - 2 * pad) / Math.Max(1.0, (double)stockW), (maxH - 2 * pad) / Math.Max(1.0, (double)stockH));
        var drawW = (double)stockW * scale;
        var drawH = (double)stockH * scale;
        var ox = (maxW - drawW) / 2.0;
        var oy = (maxH - drawH) / 2.0;

        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {F(maxW)} {F(maxH)}\">");

        // Mother sheet background
        sb.AppendLine($"<rect x=\"{F(ox)}\" y=\"{F(oy)}\" width=\"{F(drawW)}\" height=\"{F(drawH)}\" fill=\"#F1F5F9\" stroke=\"#334155\" stroke-width=\"1.2\" />");

        // Placed pieces
        for (var i = 0; i < pieces.Count; i++)
        {
            var pc = pieces[i];
            var x = ox + (double)pc.XMm * scale;
            var y = oy + (double)pc.YMm * scale;
            var w = Math.Max(1.0, (double)pc.WidthMm * scale);
            var h = Math.Max(1.0, (double)pc.HeightMm * scale);
            var fill = PieceColors[i % PieceColors.Length];
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"{fill}\" stroke=\"#1D4ED8\" stroke-width=\"0.9\" />");
            if (w >= 26 && h >= 16)
            {
                var cx = x + w / 2.0;
                var cy = y + h / 2.0;
                var rotMark = pc.Rotated ? " ↻" : "";
                var maxChars = Math.Max(6, (int)(w / 4.2));
                sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(cy - 1)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"6\" font-weight=\"bold\" fill=\"#0F172A\">{Esc(Truncate(pc.Label, maxChars))}{rotMark}</text>");
                sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(cy + 7)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"5.5\" fill=\"#334155\">{Fmt(pc.WidthMm)}×{Fmt(pc.HeightMm)}</text>");
            }
        }

        // Reusable remnants
        foreach (var r in remnants)
        {
            var x = ox + (double)r.XMm * scale;
            var y = oy + (double)r.YMm * scale;
            var w = Math.Max(1.0, (double)r.WidthMm * scale);
            var h = Math.Max(1.0, (double)r.HeightMm * scale);
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"#BBF7D0\" stroke=\"#15803D\" stroke-width=\"0.9\" stroke-dasharray=\"3,2\" />");
            if (w >= 28 && h >= 14)
            {
                sb.AppendLine($"<text x=\"{F(x + w / 2.0)}\" y=\"{F(y + h / 2.0 + 2)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"6.8\" font-weight=\"bold\" fill=\"#166534\">Artık {Fmt(r.WidthMm)}×{Fmt(r.HeightMm)}</text>");
            }
        }

        // Guillotine cut lines bounded strictly within parent_node_id sub-sheet
        foreach (var st in steps)
        {
            if (!bounds.TryGetValue(st.ParentNodeId, out var rect))
                continue;

            if (st.IsVertical)
            {
                var cx = ox + (double)st.PositionMm * scale;
                var y1 = oy + (double)rect.Y * scale;
                var y2 = oy + (double)(rect.Y + rect.H) * scale;
                sb.AppendLine($"<line x1=\"{F(cx)}\" y1=\"{F(y1)}\" x2=\"{F(cx)}\" y2=\"{F(y2)}\" stroke=\"#DC2626\" stroke-width=\"1.2\" stroke-dasharray=\"4,2\" />");
                sb.AppendLine($"<text x=\"{F(cx + 2)}\" y=\"{F((y1 + y2) / 2.0)}\" font-family=\"Arial\" font-size=\"6.5\" font-weight=\"bold\" fill=\"#B91C1C\">#{st.StepIndex}</text>");
            }
            else
            {
                var cy = oy + (double)st.PositionMm * scale;
                var x1 = ox + (double)rect.X * scale;
                var x2 = ox + (double)(rect.X + rect.W) * scale;
                sb.AppendLine($"<line x1=\"{F(x1)}\" y1=\"{F(cy)}\" x2=\"{F(x2)}\" y2=\"{F(cy)}\" stroke=\"#DC2626\" stroke-width=\"1.2\" stroke-dasharray=\"4,2\" />");
                sb.AppendLine($"<text x=\"{F((x1 + x2) / 2.0)}\" y=\"{F(cy - 2)}\" text-anchor=\"middle\" font-family=\"Arial\" font-size=\"6.5\" font-weight=\"bold\" fill=\"#B91C1C\">#{st.StepIndex}</text>");
            }
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    // -----------------------------------------------------------------------
    // Helpers & JSON Parsers
    // -----------------------------------------------------------------------
    private static void HeaderCell(TableCellDescriptor h, string text) =>
        h.Cell().Background("#E2E8F0").Border(0.5f).BorderColor("#CBD5E1").Padding(4)
            .Text(text).Bold().FontSize(8);

    private static void BodyCell(TableDescriptor t, string text) =>
        t.Cell().Border(0.5f).BorderColor("#E2E8F0").Padding(4)
            .Text(text).FontSize(8);

    private static string Fmt(decimal v) => v.ToString("0.##", Inv);
    private static string F(double v) => v.ToString("0.##", Inv);
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    private static string Esc(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private sealed record OrderRow(string Label, decimal WidthMm, decimal? HeightMm, decimal? RequiredLengthM, int Quantity, bool AllowRotation);
    private sealed record UnfulfilledRow(string Label, int Requested, int Fulfilled, int Shortfall);
    private sealed record Strip1DData(string Label, decimal WidthMm, decimal XStartMm, decimal XEndMm);
    private sealed record Layout1DData(List<Strip1DData> Strips, List<decimal> KnifePositions, decimal EdgeTrimLeftMm, decimal EdgeTrimRightMm);
    private sealed record Remnant1DData(decimal WidthMm, decimal XStartMm, decimal XEndMm);
    private sealed record Piece2DData(string Label, decimal XMm, decimal YMm, decimal WidthMm, decimal HeightMm, bool Rotated);
    public sealed record CutStep2D(int StepIndex, string ParentNodeId, string Axis, decimal PositionMm, decimal? OffsetMm, decimal KerfMm, string ChildAId, string ChildBId)
    {
        public bool IsVertical => Axis.Equals("vertical", StringComparison.OrdinalIgnoreCase)
                                  || Axis.Equals("V", StringComparison.OrdinalIgnoreCase);
    }
    private sealed record Remnant2DData(string NodeId, decimal XMm, decimal YMm, decimal WidthMm, decimal HeightMm);

    private static List<OrderRow> ParseOrdersFromRequest(string json, CuttingMode mode)
    {
        var list = new List<OrderRow>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("orders", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var o in arr.EnumerateArray())
        {
            var label = GetStr(o, "label");
            var w = GetDec(o, "width_mm");
            var h = mode == CuttingMode.Sheet2D ? GetNullableDec(o, "height_mm") : null;
            var len = mode == CuttingMode.Roll1D ? GetNullableDec(o, "required_length_m") : null;
            var qty = GetInt(o, "quantity");
            var rot = o.TryGetProperty("allow_rotation", out var rp) && rp.ValueKind == JsonValueKind.True;
            list.Add(new OrderRow(label, w, h, len, qty, rot));
        }
        return list;
    }

    private static List<UnfulfilledRow> ParseUnfulfilledOrders(string json)
    {
        var list = new List<UnfulfilledRow>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var u in doc.RootElement.EnumerateArray())
        {
            var label = GetStr(u, "label");
            if (string.IsNullOrWhiteSpace(label)) label = GetStr(u, "order_item_id");
            var shortfall = u.TryGetProperty("unfulfilled_quantity", out _)
                ? GetInt(u, "unfulfilled_quantity")
                : GetInt(u, "shortfall_quantity");
            list.Add(new UnfulfilledRow(
                label,
                GetInt(u, "requested_quantity"),
                GetInt(u, "fulfilled_quantity"),
                shortfall));
        }
        return list;
    }

    private static Layout1DData Parse1DLayout(string json)
    {
        var strips = new List<Strip1DData>();
        var knives = new List<decimal>();
        decimal trimL = 0m, trimR = 0m;
        if (string.IsNullOrWhiteSpace(json)) return new(strips, knives, trimL, trimR);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        trimL = GetDec(root, "edge_trim_left_mm");
        trimR = GetDec(root, "edge_trim_right_mm");

        if (root.TryGetProperty("strips", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in sArr.EnumerateArray())
                strips.Add(new Strip1DData(GetStr(s, "label"), GetDec(s, "width_mm"), GetDec(s, "x_start_mm"), GetDec(s, "x_end_mm")));
        }
        if (root.TryGetProperty("knife_positions_mm", out var kArr) && kArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var k in kArr.EnumerateArray())
                if (k.TryGetDecimal(out var kv)) knives.Add(kv);
        }
        return new(strips, knives, trimL, trimR);
    }

    private static List<Remnant1DData> Parse1DRemnants(string json)
    {
        var list = new List<Remnant1DData>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in doc.RootElement.EnumerateArray())
            list.Add(new Remnant1DData(GetDec(r, "width_mm"), GetDec(r, "x_start_mm"), GetDec(r, "x_end_mm")));
        return list;
    }

    private static List<Piece2DData> Parse2DPieces(string json)
    {
        var list = new List<Piece2DData>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("pieces", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var p in arr.EnumerateArray())
        {
            var rot = p.TryGetProperty("rotated", out var rp) && rp.ValueKind == JsonValueKind.True;
            list.Add(new Piece2DData(GetStr(p, "label"), GetDec(p, "x_mm"), GetDec(p, "y_mm"), GetDec(p, "width_mm"), GetDec(p, "height_mm"), rot));
        }
        return list;
    }

    private static List<CutStep2D> Parse2DCutSteps(string json)
    {
        var list = new List<CutStep2D>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            var axis = GetStr(s, "axis");
            if (string.IsNullOrWhiteSpace(axis)) axis = GetStr(s, "orientation");
            var childA = GetStr(s, "child_a_id");
            if (string.IsNullOrWhiteSpace(childA)) childA = GetStr(s, "child1_node_id");
            var childB = GetStr(s, "child_b_id");
            if (string.IsNullOrWhiteSpace(childB)) childB = GetStr(s, "child2_node_id");

            list.Add(new CutStep2D(
                GetInt(s, "step_index"),
                GetStr(s, "parent_node_id"),
                axis,
                GetDec(s, "position_mm"),
                GetNullableDec(s, "offset_mm"),
                GetDec(s, "kerf_mm"),
                childA,
                childB));
        }
        return list;
    }

    private static List<Remnant2DData> Parse2DRemnants(string json)
    {
        var list = new List<Remnant2DData>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in doc.RootElement.EnumerateArray())
            list.Add(new Remnant2DData(GetStr(r, "node_id"), GetDec(r, "x_mm"), GetDec(r, "y_mm"), GetDec(r, "width_mm"), GetDec(r, "height_mm")));
        return list;
    }

    private static string GetStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static decimal GetDec(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.TryGetDecimal(out var v) ? v : 0m;

    private static decimal? GetNullableDec(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.TryGetDecimal(out var v) ? v : null;

    private static int GetInt(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.TryGetInt32(out var v) ? v : 0;
}
