using System.Net;
using System.Text;
using DbComparer.Core.Schema;
using DiffPlex.DiffBuilder;
using LineType = DiffPlex.DiffBuilder.Model.ChangeType;

namespace DbComparer.Core.Reports;

public sealed record ReportTarget(string Name, bool IsProduction, SchemaComparison? Comparison, string? Error);
public sealed record DataReportRow(string Table, int Add, int Update, int Delete, long Same, string? Error);

/// <summary>Tek dosyalık, internetsiz açılan rapor. Veri ekranının raporunda yalnızca satır sayıları bulunur.</summary>
public static class HtmlReport
{
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Schema(string workspace, string reference, IReadOnlyList<ReportTarget> targets)
    {
        var b = Head(L.F($"Şema farkları: {workspace}"), L.F($"Referans: {reference}"));
        var maps = targets.Select(t => t.Comparison?.Diffs.ToDictionary(d => d.Key)).ToList();
        b.Append("<div class=cards>");
        foreach (var t in targets)
            b.Append($"<div class=card><b>{H(t.Name)}</b>{(t.IsProduction ? "<span class='tag bad'>PROD</span>" : "")}<p class='{(t.Error != null ? "bad" : t.Comparison!.Diffs.Count == 0 ? "good" : "mid")}'>{H(t.Error ?? (t.Comparison!.Diffs.Count == 0 ? L.T("Kaynakla aynı") : L.F($"{t.Comparison.Diffs.Count} nesne farklı")))}</p></div>");
        b.Append("</div>");

        var keys = maps.Where(m => m != null).SelectMany(m => m!.Keys).Distinct().OrderBy(k => k.Kind).ThenBy(k => k.ToString(), StringComparer.Ordinal).ToList();
        if (keys.Count > 0)
        {
            b.Append($"<table><thead><tr><th>{H(L.T("Tür"))}<th>{H(L.T("Nesne"))}").Append(string.Concat(targets.Select(t => $"<th>{H(t.Name)}"))).Append("</thead><tbody>");
            foreach (var k in keys)
            {
                b.Append($"<tr><td class=mut>{H(ObjectText.Kind(k.Kind))}<td>{H(k.ToString())}");
                for (var i = 0; i < maps.Count; i++)
                    b.Append(maps[i] is not { } m ? $"<td class=mut>{H(L.T("okunamadı"))}" : !m.TryGetValue(k, out var d) ? $"<td class=good>{H(L.T("aynı"))}"
                        : $"<td class={(d.State == DiffState.OnlyInSource ? "bad" : "mid")}><a href='#{i}-{Id(k)}'>{H(State(d))}</a>");
            }
            b.Append("</tbody></table>");
        }

        foreach (var (t, i) in targets.Select((t, i) => (t, i)).Where(x => x.t.Comparison?.Diffs.Count > 0))
        {
            b.Append($"<h2>{H(t.Name)}</h2>");
            foreach (var d in t.Comparison!.Diffs)
            {
                b.Append($"<details id='{i}-{Id(d.Key)}'><summary><span class=mut>{H(ObjectText.Kind(d.Key.Kind))}</span> <b>{H(d.Key.ToString())}</b> <span class='tag {(d.State == DiffState.OnlyInSource ? "bad" : "mid")}'>{H(State(d))}</span></summary><ul>");
                foreach (var c in d.Changes) b.Append($"<li>{H(c.Description)}{(c.Warning == null ? "" : $" <span class=mid>⚠ {H(c.Warning)}</span>")}");
                b.Append("</ul><pre>");
                foreach (var l in InlineDiffBuilder.Diff(d.TargetSql, d.SourceSql, ignoreWhiteSpace: false).Lines)
                    b.Append(l.Type switch { LineType.Inserted => "<ins>+ ", LineType.Deleted => "<del>- ", _ => "<span>  " }).Append(H(l.Text)).Append(l.Type switch { LineType.Inserted => "</ins>", LineType.Deleted => "</del>", _ => "</span>" });
                b.Append("</pre></details>");
            }
        }
        var notes = targets.Where(t => t.Comparison != null).SelectMany(t => t.Comparison!.Source.Warnings.Select(w => $"{reference}: {w}").Concat(t.Comparison.Target.Warnings.Select(w => $"{t.Name}: {w}"))).Distinct().ToList();
        if (notes.Count > 0) b.Append($"<h2>{H(L.T("Karşılaştırılamayanlar"))}</h2><ul>").Append(string.Concat(notes.Select(n => $"<li>{H(n)}"))).Append("</ul>");
        b.Append($"<p class=mut>{H(L.F($"+ satırlar {reference} ortamında olan, - satırlar karşılaştırılan ortamda şu an bulunan haldir."))}</p>");
        return Foot(b);
    }

    public static string Data(string workspace, string source, string target, IReadOnlyList<DataReportRow> rows)
    {
        var b = Head(L.F($"Veri farkları: {workspace}"), $"{source} → {target}");
        b.Append($"<table><thead><tr><th>{H(L.T("Tablo"))}<th>{H(L.T("Ekle"))}<th>{H(L.T("Güncelle"))}<th>{H(L.T("Sil"))}<th>{H(L.T("Aynı"))}</thead><tbody>");
        string N(long n, string c) => $"<td class='num {(n > 0 ? c : "mut")}'>{H(n.ToString("N0", L.Culture))}";
        foreach (var r in rows)
            b.Append($"<tr><td>{H(r.Table)}").Append(r.Error is { } e ? $"<td colspan=4 class=bad>{H(e)}" : N(r.Add, "good") + N(r.Update, "mid") + N(r.Delete, "bad") + N(r.Same, ""));
        b.Append($"</tbody></table><p class=mut>{H(L.T("Rapor yalnızca satır sayılarını içerir; veri değerleri yazılmaz."))}</p>");
        return Foot(b);
    }

    static string Id(ObjectKey k) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{k.Kind}|{k.Schema}|{k.Name}")))[..16];
    static string State(ObjectDiff d) => d.State switch { DiffState.OnlyInSource => L.T("yok"), DiffState.OnlyInTarget => L.T("yalnızca burada"), _ => L.F($"{d.Changes.Count} fark") };

    static StringBuilder Head(string title, string sub) => new($$"""
        <!DOCTYPE html><html lang="{{(L.IsEnglish ? "en" : "tr")}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>{{H(title)}}</title><style>
        :root{color-scheme:light dark;--bg:#f6f7f9;--p:#fff;--fg:#1c2430;--mut:#667;--ln:#dfe3e9;--good:#16794a;--bad:#b3261e;--mid:#8a5a00;--ins:#dff5e7;--del:#fde4e1}
        @media(prefers-color-scheme:dark){:root{--bg:#14171c;--p:#1c2027;--fg:#e6e9ee;--mut:#9aa3b0;--ln:#2e343e;--good:#5fd39a;--bad:#ff9a90;--mid:#f0bd62;--ins:#17392a;--del:#45211f} }
        body{margin:0 auto;max-width:1180px;padding:32px 24px;background:var(--bg);color:var(--fg);font:14px/1.5 Inter,Segoe UI,system-ui,sans-serif}
        h1{font-size:26px;margin:0}h2{margin:32px 0 10px;font-size:18px}.mut{color:var(--mut)}.good{color:var(--good)}.bad{color:var(--bad)}.mid{color:var(--mid)}a{color:inherit}
        .cards{display:flex;flex-wrap:wrap;gap:12px;margin:22px 0}.card{background:var(--p);border:1px solid var(--ln);border-radius:10px;padding:12px 16px;min-width:170px}.card p{margin:4px 0 0}
        .tag{font-size:12px;margin-left:6px}table{width:100%;border-collapse:collapse;background:var(--p);border:1px solid var(--ln)}th,td{text-align:left;padding:7px 12px;border-bottom:1px solid var(--ln);overflow-wrap:anywhere}th{font-size:12px;color:var(--mut)}.num{text-align:right}
        details{background:var(--p);border:1px solid var(--ln);border-radius:8px;margin:6px 0;padding:8px 14px}summary{cursor:pointer}pre{font:12px/1.55 Cascadia Mono,Consolas,monospace;overflow-x:auto}pre>*{display:block;text-decoration:none;white-space:pre-wrap}ins{background:var(--ins)}del{background:var(--del)}
        </style></head><body><h1>{{H(title)}}</h1><p class=mut>{{H(sub)}} · {{H(DateTime.Now.ToString("g", L.Culture))}} · DbComparer</p>
        """);

    static string Foot(StringBuilder b) => b.Append("<script>addEventListener('hashchange',()=>{const d=document.getElementById(location.hash.slice(1));if(d)d.open=true})</script></body></html>").ToString();
}

public static class ObjectText
{
    public static string Kind(ObjectKind k) => k switch
    {
        ObjectKind.Role => L.T("Rol"), ObjectKind.Schema => L.T("Şema"), ObjectKind.Extension => L.T("Eklenti"), ObjectKind.Type => L.T("Tip"), ObjectKind.Sequence => "Sequence",
        ObjectKind.Function => L.T("Fonksiyon"), ObjectKind.Table => L.T("Tablo"), ObjectKind.View => "View", ObjectKind.MaterializedView => "Materialized view",
        ObjectKind.Procedure => L.T("Prosedür"), ObjectKind.Package => "Package", ObjectKind.PackageBody => "Package body", ObjectKind.Trigger => "Trigger", _ => L.T("Yetki"),
    };
}
