using System.Net;
using ETAM.Domain.Common;
using Microsoft.AspNetCore.Html;

namespace ETAM.Web.Helpers;

/// <summary>Affichage du prix unitaire d'une ligne avec sa remise éventuelle.</summary>
public static class RemiseHtml
{
    /// <summary>« 18 750 » et, s'il y a une remise, « 20 833,33 − 10 % » en petit dessous.</summary>
    public static IHtmlContent Prix(decimal net, decimal? avant, decimal pourcent)
    {
        var texte = WebUtility.HtmlEncode(net.ToString("#,0.##"));
        if (pourcent <= 0 || avant is null) return new HtmlString(texte);
        return new HtmlString(texte
            + "<div class=\"small text-muted fw-normal\"><s>" + WebUtility.HtmlEncode(avant.Value.ToString("#,0.##"))
            + "</s> − " + WebUtility.HtmlEncode(Remise.Libelle(pourcent)) + "</div>");
    }

    /// <summary>Ligne « dont remises » sous un total ; vide s'il n'y en a pas.</summary>
    public static IHtmlContent Economie(decimal economie) =>
        economie < 0.5m
            ? HtmlString.Empty
            : new HtmlString("<div class=\"d-flex justify-content-between small text-success mb-2\"><span>dont remises fournisseurs</span><span>− "
                             + WebUtility.HtmlEncode(economie.ToString("N0")) + " Ar</span></div>");
}
