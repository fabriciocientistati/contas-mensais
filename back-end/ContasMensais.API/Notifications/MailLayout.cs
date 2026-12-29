using System.Net;

namespace ContasMensais.API.Notifications;

/// <summary>Moldura comum dos e-mails. O Outlook usa o motor do Word: a estrutura depende de tabelas,
/// estilos embutidos e bgcolor. O símbolo é desenhado em células porque imagens remotas vêm bloqueadas.</summary>
internal static class MailLayout
{
    internal const string AppUrl = "https://contas-mensais.netlify.app/";
    internal const string Font = "font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif";
    internal const string Table = "role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"";

    /// <param name="content">Linhas de tabela já codificadas para HTML.</param>
    internal static string Page(string title, string preheader, string? spaceName, string content, string footer) => $$"""
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <meta name="color-scheme" content="light"><meta name="supported-color-schemes" content="light">
        <title>{{Encode(title)}}</title>
        <style>@media(max-width:480px){.outer{padding:12px 8px!important}.pad{padding-left:18px!important;padding-right:18px!important}.total{font-size:28px!important;line-height:34px!important} }</style>
        </head><body style="margin:0;padding:0;background:#f5f7fa" bgcolor="#f5f7fa">
        <div style="display:none;max-height:0;overflow:hidden;mso-hide:all">{{Encode(preheader)}}</div>
        <table {{Table}} bgcolor="#f5f7fa"><tr><td class="outer" align="center" style="padding:28px 12px">
        <!--[if mso]><table role="presentation" width="600" cellpadding="0" cellspacing="0" border="0"><tr><td><![endif]-->
        <table {{Table}} bgcolor="#ffffff" style="max-width:600px;background:#ffffff;border:1px solid #e3e9ed;mso-border-alt:none;border-radius:16px;border-collapse:separate;overflow:hidden;color:#172936;text-align:left">
        <tr><td class="pad" style="padding:22px 28px">
        <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
        <td width="40" height="40" align="center" valign="middle" bgcolor="#08785f" style="width:40px;height:40px;border-radius:12px">{{Symbol}}</td>
        <td style="padding-left:12px;{{Font}}"><div style="font-size:16px;line-height:21px;font-weight:700">Contas Mensais</div>
        {{(spaceName == null ? "" : $"<div style=\"font-size:13px;line-height:18px;color:#526475\">{Encode(spaceName)}</div>")}}</td>
        </tr></table></td></tr>
        {{content}}
        <tr><td class="pad" bgcolor="#f5f8fa" style="padding:18px 28px;border-top:1px solid #e3e9ed;{{Font}};font-size:12px;line-height:19px;color:#526475">{{Encode(footer)}}</td></tr>
        </table>
        <!--[if mso]></td></tr></table><![endif]-->
        </td></tr></table></body></html>
        """;

    internal static string Encode(string value) => WebUtility.HtmlEncode(value);

    internal static string Hero(string label, string total, string detail) => $"""
        <tr><td class="pad" style="padding:0 28px 6px">
        <table {Table}><tr><td bgcolor="#08785f" style="padding:20px 22px;border-radius:12px;{Font};color:#ffffff">
        <div style="font-size:14px;line-height:20px;color:#d8f5e9">{Encode(label)}</div>
        <div class="total" style="font-size:32px;line-height:40px;font-weight:700">{Encode(total)}</div>
        <div style="font-size:14px;line-height:20px;color:#d8f5e9">{Encode(detail)}</div>
        </td></tr></table></td></tr>
        """;

    /// <param name="rows">Resultado de <see cref="Row"/>.</param>
    internal static string Section(string title, string aside, string color, string rows) => $"""
        <tr><td class="pad" style="padding:20px 28px 0">
        <table {Table}><tr>
        <td style="padding-bottom:8px;border-bottom:2px solid {color};{Font};font-size:15px;line-height:22px;font-weight:700;color:{color}">{Encode(title)}</td>
        <td align="right" nowrap style="white-space:nowrap;padding-bottom:8px;border-bottom:2px solid {color};{Font};font-size:15px;line-height:22px;font-weight:700;color:{color}">{Encode(aside)}</td>
        </tr>{rows}</table></td></tr>
        """;

    /// <param name="status">Situação antes do detalhe, em destaque quando houver cor.</param>
    internal static string Row(string name, string detail, string amount, string status = "", string? color = null)
    {
        // O espaço de largura zero impede que o leitor de e-mail crie links em nomes como "loja.com".
        var label = Encode(name).Replace(".", "&#8203;.");
        var state = color == null ? Encode(status) : $"<b style=\"color:{color}\">{Encode(status)}</b>";
        var text = state + (status != "" && detail != "" ? " · " : "") + Encode(detail);
        var note = text == "" ? "" : $"<div style=\"font-size:13px;line-height:19px;color:#526475\">{text}</div>";
        return $"""
            <tr><td style="padding:12px 12px 12px 0;border-bottom:1px solid #e3e9ed;{Font};font-size:15px;line-height:21px;color:#172936;word-break:break-word">{label}{note}</td>
            <td align="right" valign="top" nowrap style="padding:12px 0;border-bottom:1px solid #e3e9ed;{Font};font-size:15px;line-height:21px;font-weight:700;color:#172936;white-space:nowrap">{Encode(amount)}</td></tr>
            """;
    }

    internal static string OpenApp => $"""
        <tr><td class="pad" align="center" style="padding:26px 28px 28px">
        <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td align="center" bgcolor="#08785f" style="border-radius:10px;mso-padding-alt:12px 26px">
        <a href="{AppUrl}" target="_blank" style="display:inline-block;padding:12px 26px;{Font};font-size:15px;line-height:20px;font-weight:700;color:#ffffff;text-decoration:none">Abrir o aplicativo</a>
        </td></tr></table></td></tr>
        """;
    private static string Symbol
    {
        get
        {
            static string Bar(int height, string color) =>
                $"<td valign=\"bottom\" style=\"padding:0 1px\"><table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>" +
                $"<td width=\"5\" height=\"{height}\" bgcolor=\"{color}\" style=\"width:5px;height:{height}px;font-size:0;line-height:0\">&nbsp;</td></tr></table></td>";
            return "<table role=\"presentation\" align=\"center\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>" +
                Bar(12, "#a1f1ce") + Bar(17, "#ffffff") + Bar(21, "#ffffff") + "</tr></table>";
        }
    }
}
