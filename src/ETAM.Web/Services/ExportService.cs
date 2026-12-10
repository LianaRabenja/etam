using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ETAM.Web.Services;

/// <summary>Une colonne d'export : titre, valeur, et alignement à droite pour les montants.</summary>
public record ColonneExport<T>(string Titre, Func<T, string> Valeur, bool AlignerDroite = false);

/// <summary>
/// Génère les exports PDF (QuestPDF) et Excel (ClosedXML) de n'importe quelle liste,
/// avec la même présentation partout (listes, prévisions, rapports, fiches...).
/// </summary>
public static class ExportService
{
    private const string Bleu = "#2563eb";

    /// <summary>
    /// Ligne de total prête à passer à <see cref="Pdf"/> ou <see cref="Excel"/> :
    /// le libellé dans la première colonne, le montant dans la colonne nommée.
    /// </summary>
    public static string?[] Total<T>(IList<ColonneExport<T>> colonnes, string colonneMontant, decimal montant,
        string libelle = "TOTAL")
    {
        var ligne = new string?[colonnes.Count];
        ligne[0] = libelle;
        var i = colonnes.ToList().FindIndex(c => c.Titre == colonneMontant);
        if (i >= 0) ligne[i] = montant.ToString("N0");
        return ligne;
    }

    /// <param name="total">Ligne de total en bas du tableau (une valeur par colonne), ou null.</param>
    public static byte[] Pdf<T>(string titre, string? sousTitre,
        IEnumerable<T> lignes, IList<ColonneExport<T>> colonnes, string? piedDePage = null,
        bool paysage = false, IReadOnlyList<string?>? total = null)
    {
        var data = lignes.ToList();

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(paysage ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(25);
                page.DefaultTextStyle(x => x.FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().Text(titre).FontSize(16).Bold().FontColor(Bleu);
                    if (!string.IsNullOrWhiteSpace(sousTitre))
                        col.Item().Text(sousTitre).FontSize(9).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"ETAM · Généré le {DateTime.Now:dd/MM/yyyy HH:mm}")
                        .FontSize(8).FontColor(Colors.Grey.Medium);
                });

                page.Content().PaddingVertical(12).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        foreach (var _ in colonnes) c.RelativeColumn();
                    });

                    // En-tête (l'alignement doit être appliqué AVANT d'écrire le texte)
                    foreach (var col in colonnes)
                    {
                        var cell = table.Cell().Background(Bleu).Padding(4);
                        var zone = col.AlignerDroite ? cell.AlignRight() : cell;
                        zone.Text(col.Titre).FontColor(Colors.White).Bold().FontSize(8);
                    }

                    // Lignes
                    var pair = false;
                    foreach (var item in data)
                    {
                        foreach (var col in colonnes)
                        {
                            var cell = table.Cell()
                                .Background(pair ? Colors.Grey.Lighten4 : Colors.White)
                                .BorderBottom(1).BorderColor(Colors.Grey.Lighten2).Padding(4);
                            if (col.AlignerDroite) cell = cell.AlignRight();
                            cell.Text(col.Valeur(item) ?? "").FontSize(8);
                        }
                        pair = !pair;
                    }

                    // Ligne de total, en gras, à la fin du tableau.
                    if (total is not null)
                    {
                        for (var c = 0; c < colonnes.Count; c++)
                        {
                            var cell = table.Cell().Background(Colors.Blue.Lighten5)
                                .BorderTop(1).BorderColor(Bleu).Padding(4);
                            if (colonnes[c].AlignerDroite) cell = cell.AlignRight();
                            cell.Text(c < total.Count ? total[c] ?? "" : "").Bold().FontSize(8);
                        }
                    }
                });

                page.Footer().Column(col =>
                {
                    if (!string.IsNullOrWhiteSpace(piedDePage))
                        col.Item().Text(piedDePage).Bold().FontSize(9);
                    col.Item().AlignCenter().Text(x =>
                    {
                        x.Span("Page ").FontSize(8);
                        x.CurrentPageNumber().FontSize(8);
                        x.Span(" / ").FontSize(8);
                        x.TotalPages().FontSize(8);
                    });
                });
            });
        });

        return document.GeneratePdf();
    }

    
/// <param name="total">Ligne de total en bas de la feuille (une valeur par colonne), ou null.</param>
public static byte[] Excel<T>(string nomFeuille,
    IEnumerable<T> lignes, IList<ColonneExport<T>> colonnes, IReadOnlyList<string?>? total = null)
{
    using var wb = new XLWorkbook();

    var feuille = new string(nomFeuille.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
    if (feuille.Length > 31) feuille = feuille[..31];

    var ws = wb.Worksheets.Add(
        string.IsNullOrWhiteSpace(feuille) ? "Export" : feuille);

    for (int c = 0; c < colonnes.Count; c++)
        ws.Cell(1, c + 1).Value = colonnes[c].Titre;

    ws.Row(1).Style.Font.Bold = true;
    ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml(Bleu);
    ws.Row(1).Style.Font.FontColor = XLColor.White;

    int r = 2;

    foreach (var item in lignes)
    {
        for (int c = 0; c < colonnes.Count; c++)
        {
            var brut = colonnes[c].Valeur(item) ?? "";

            // Les colonnes de montants sont converties en nombres.
            var nettoye = brut
                .Replace(" ", "")
                .Replace("\u00A0", "")
                .Replace("\u202F", "")
                .Replace(",", "");

            if (colonnes[c].AlignerDroite &&
                decimal.TryParse(
                    nettoye,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var val))
            {
                ws.Cell(r, c + 1).Value = val;
                ws.Cell(r, c + 1).Style.NumberFormat.Format = "#,##0.00";
            }
            else
            {
                ws.Cell(r, c + 1).Value = brut;
            }
        }

        r++;
    }

    var derniereLigneDonnees = r - 1;

    // Ligne de total, en gras, sous les données (hors du filtre automatique).
    if (total is not null)
    {
        for (int c = 0; c < colonnes.Count; c++)
        {
            var brut = c < total.Count ? total[c] ?? "" : "";
            var nettoye = brut.Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "").Replace(",", "");
            if (colonnes[c].AlignerDroite && brut != "" && decimal.TryParse(nettoye,
                    System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val))
            {
                ws.Cell(r, c + 1).Value = val;
                ws.Cell(r, c + 1).Style.NumberFormat.Format = "#,##0.00";
            }
            else
            {
                ws.Cell(r, c + 1).Value = brut;
            }
        }
        ws.Row(r).Style.Font.Bold = true;
        ws.Range(r, 1, r, colonnes.Count).Style.Border.TopBorder = XLBorderStyleValues.Medium;
        ws.Range(r, 1, r, colonnes.Count).Style.Fill.BackgroundColor = XLColor.FromHtml("#e8efff");
    }

    ws.Columns().AdjustToContents();
    ws.SheetView.FreezeRows(1);

    if (derniereLigneDonnees > 1)
        ws.Range(1, 1, derniereLigneDonnees, colonnes.Count).SetAutoFilter();

    using var stream = new MemoryStream();
    wb.SaveAs(stream);

    return stream.ToArray();
}


    // =====================================================================
    //  Export GROUPÉ PAR RUBRIQUE — même présentation que la fiche du plan du
    //  projet : pour chaque rubrique, son titre et son sous-total, puis ses lignes
    //  (désignation, unité, quantité, prix unitaire, total) ; en bas, le total général.
    // =====================================================================

    private const string GrisEntete = "#eef2f7";
    private const string BleuClair = "#eaf1ff";

    /// <summary>
    /// Fiche groupée par rubrique, en PDF. Les colonnes sont celles de chaque tableau de
    /// rubrique ; <paramref name="montant"/> donne le montant d'une ligne pour les sous-totaux.
    /// </summary>
    public static byte[] PdfParRubrique<T>(string titre, string? sousTitre,
        IEnumerable<T> lignes, Func<T, string> rubrique, Func<T, decimal> montant,
        IList<ColonneExport<T>> colonnes, string libelleTotal, Func<string, int>? ordre = null,
        string? piedDePage = null, bool paysage = false, Func<string, decimal?>? sousTotalImpose = null)
    {
        var groupes = Grouper(lignes, rubrique, ordre);
        // Sous-total imposé (enveloppe Imprévus) : le détail de la rubrique y est compris.
        decimal SousTotal(string rub, IEnumerable<T> l) => sousTotalImpose?.Invoke(rub) ?? l.Sum(montant);
        var totalGeneral = groupes.Sum(g => SousTotal(g.Rubrique, g.Lignes));

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(paysage ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(25);
                page.DefaultTextStyle(x => x.FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().Text(titre).FontSize(16).Bold().FontColor(Bleu);
                    if (!string.IsNullOrWhiteSpace(sousTitre))
                        col.Item().Text(sousTitre).FontSize(9).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"ETAM · Généré le {DateTime.Now:dd/MM/yyyy HH:mm}")
                        .FontSize(8).FontColor(Colors.Grey.Medium);
                });

                page.Content().PaddingVertical(10).Column(contenu =>
                {
                    foreach (var g in groupes)
                    {
                        // Titre de la rubrique et sous-total, comme à l'écran.
                        contenu.Item().PaddingTop(10).PaddingBottom(4).Text(t =>
                        {
                            t.Span(g.Rubrique).Bold().FontSize(11).FontColor(Colors.Grey.Darken4);
                            t.Span(sousTotalImpose?.Invoke(g.Rubrique) is decimal env
                                    ? $"  — enveloppe {env:N0} Ar (détail compris : {g.Lignes.Sum(montant):N0} Ar)"
                                    : $"  — sous-total {g.Lignes.Sum(montant):N0} Ar")
                                .FontSize(9).FontColor(Colors.Grey.Darken1);
                        });

                        contenu.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                for (var i = 0; i < colonnes.Count; i++)
                                    if (i == 0) c.RelativeColumn(3); else c.RelativeColumn();
                            });

                            foreach (var col in colonnes)
                            {
                                var cell = table.Cell().Background(GrisEntete)
                                    .BorderBottom(1).BorderColor(Colors.Grey.Lighten1).Padding(4);
                                var zone = col.AlignerDroite ? cell.AlignRight() : cell;
                                zone.Text(col.Titre).Bold().FontSize(8);
                            }

                            foreach (var item in g.Lignes)
                            {
                                for (var i = 0; i < colonnes.Count; i++)
                                {
                                    var col = colonnes[i];
                                    var cell = table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(4);
                                    if (col.AlignerDroite) cell = cell.AlignRight();
                                    var texte = cell.Text(col.Valeur(item) ?? "").FontSize(8.5f);
                                    // La désignation et le total en gras, comme sur l'écran.
                                    if (i == 0 || i == colonnes.Count - 1) texte.Bold();
                                }
                            }
                        });
                    }

                    // Total général.
                    contenu.Item().PaddingTop(14).Background(BleuClair).Padding(8).Row(r =>
                    {
                        r.RelativeItem().Text(libelleTotal).Bold().FontSize(11);
                        r.AutoItem().Text($"{totalGeneral:N0} Ar").Bold().FontSize(11).FontColor(Bleu);
                    });

                    if (!string.IsNullOrWhiteSpace(piedDePage))
                        contenu.Item().PaddingTop(6).Text(piedDePage).FontSize(8.5f).FontColor(Colors.Grey.Darken1);
                });

                page.Footer().AlignCenter().Text(x =>
                {
                    x.Span("Page ").FontSize(8);
                    x.CurrentPageNumber().FontSize(8);
                    x.Span(" / ").FontSize(8);
                    x.TotalPages().FontSize(8);
                });
            });
        });

        return document.GeneratePdf();
    }

    /// <summary>Fiche groupée par rubrique, en Excel : même découpage que le PDF.</summary>
    public static byte[] ExcelParRubrique<T>(string nomFeuille, string titre, string? sousTitre,
        IEnumerable<T> lignes, Func<T, string> rubrique, Func<T, decimal> montant,
        IList<ColonneExport<T>> colonnes, string libelleTotal, Func<string, int>? ordre = null,
        string? piedDePage = null, Func<string, decimal?>? sousTotalImpose = null)
    {
        var groupes = Grouper(lignes, rubrique, ordre);
        decimal SousTotal(string rub, IEnumerable<T> l) => sousTotalImpose?.Invoke(rub) ?? l.Sum(montant);
        var totalGeneral = groupes.Sum(g => SousTotal(g.Rubrique, g.Lignes));
        var nbCol = colonnes.Count;

        using var wb = new XLWorkbook();
        var feuille = new string(nomFeuille.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
        if (feuille.Length > 31) feuille = feuille[..31];
        var ws = wb.Worksheets.Add(string.IsNullOrWhiteSpace(feuille) ? "Export" : feuille);

        int r = 1;
        ws.Cell(r, 1).Value = titre;
        ws.Cell(r, 1).Style.Font.Bold = true;
        ws.Cell(r, 1).Style.Font.FontSize = 14;
        ws.Cell(r, 1).Style.Font.FontColor = XLColor.FromHtml(Bleu);
        r++;
        if (!string.IsNullOrWhiteSpace(sousTitre))
        {
            ws.Cell(r, 1).Value = sousTitre;
            ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray;
            r++;
        }
        r++;

        foreach (var g in groupes)
        {
            // Titre de la rubrique et sous-total.
            var titreRub = ws.Range(r, 1, r, nbCol - 1).Merge();
            var envRub = sousTotalImpose?.Invoke(g.Rubrique);
            titreRub.Value = envRub is decimal
                ? $"{g.Rubrique} — enveloppe (détail compris : {g.Lignes.Sum(montant):N0} Ar)"
                : $"{g.Rubrique} — sous-total";
            ws.Cell(r, nbCol).Value = SousTotal(g.Rubrique, g.Lignes);
            ws.Cell(r, nbCol).Style.NumberFormat.Format = "#,##0";
            var bandeau = ws.Range(r, 1, r, nbCol);
            bandeau.Style.Font.Bold = true;
            bandeau.Style.Font.FontSize = 12;
            bandeau.Style.Fill.BackgroundColor = XLColor.FromHtml(BleuClair);
            r++;

            for (int c = 0; c < nbCol; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.Value = colonnes[c].Titre;
                if (colonnes[c].AlignerDroite) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
            var entete = ws.Range(r, 1, r, nbCol);
            entete.Style.Font.Bold = true;
            entete.Style.Fill.BackgroundColor = XLColor.FromHtml(GrisEntete);
            entete.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            r++;

            foreach (var item in g.Lignes)
            {
                for (int c = 0; c < nbCol; c++)
                    EcrireCellule(ws.Cell(r, c + 1), colonnes[c], colonnes[c].Valeur(item) ?? "");
                ws.Cell(r, 1).Style.Font.Bold = true;
                ws.Cell(r, nbCol).Style.Font.Bold = true;
                ws.Range(r, 1, r, nbCol).Style.Border.BottomBorder = XLBorderStyleValues.Hair;
                r++;
            }
            r++;
        }

        // Total général.
        ws.Range(r, 1, r, nbCol - 1).Merge().Value = libelleTotal;
        ws.Cell(r, nbCol).Value = totalGeneral;
        ws.Cell(r, nbCol).Style.NumberFormat.Format = "#,##0";
        var total = ws.Range(r, 1, r, nbCol);
        total.Style.Font.Bold = true;
        total.Style.Font.FontSize = 12;
        total.Style.Fill.BackgroundColor = XLColor.FromHtml(BleuClair);
        total.Style.Border.TopBorder = XLBorderStyleValues.Medium;
        r++;

        if (!string.IsNullOrWhiteSpace(piedDePage))
        {
            r++;
            ws.Cell(r, 1).Value = piedDePage;
            ws.Cell(r, 1).Style.Font.FontColor = XLColor.Gray;
        }

        ws.Columns(1, nbCol).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 30);

        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        return stream.ToArray();
    }

    private sealed record Groupe<T>(string Rubrique, List<T> Lignes);

    private static List<Groupe<T>> Grouper<T>(IEnumerable<T> lignes, Func<T, string> rubrique, Func<string, int>? ordre)
    {
        var groupes = lignes
            .GroupBy(l => string.IsNullOrWhiteSpace(rubrique(l)) ? "Divers" : rubrique(l).Trim())
            .Select(g => new Groupe<T>(g.Key, g.ToList()));
        return (ordre is null
                ? groupes.OrderBy(g => g.Rubrique)
                : groupes.OrderBy(g => ordre(g.Rubrique)).ThenBy(g => g.Rubrique))
            .ToList();
    }

    // Les colonnes de chiffres deviennent de vrais nombres dans Excel.
    private static void EcrireCellule<T>(IXLCell cell, ColonneExport<T> col, string brut)
    {
        var nettoye = brut.Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "").Replace(",", "");
        if (col.AlignerDroite && brut != "" && decimal.TryParse(nettoye,
                System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val))
        {
            cell.Value = val;
            cell.Style.NumberFormat.Format = val == Math.Round(val) ? "#,##0" : "#,##0.###";
        }
        else
        {
            cell.Value = brut;
        }
        if (col.AlignerDroite) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
    }

    public const string MimeExcel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string MimePdf = "application/pdf";

    public static string NomFichier(string prefixe, string extension)
        => $"ETAM_{prefixe}_{DateTime.Now:yyyyMMdd_HHmm}.{extension}";
}
