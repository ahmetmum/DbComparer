# Markdown dokümanlardan docs\html altındaki sayfaları üretir. PowerShell 7 yeter; internet gerekmez.
# Mermaid şemaları docs\img\sema-<özet>.svg dosyalarından gelir. Şema değiştiyse sayfa onu internetten çizer
# ve betik hangi dosyanın eksik olduğunu söyler.
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'html'
New-Item -ItemType Directory -Force $out | Out-Null
$pages = [ordered]@{ KULLANIM = 'Kullanım'; KURULUM = 'Kurulum'; MIMARI = 'Mimari' }
$css = @'
:root{color-scheme:light dark;--bg:#fff;--side:#f4f6f8;--fg:#1c2430;--mut:#5d6776;--ln:#dfe3e9;--ac:#1d4ed8;--code:#f1f3f6}
@media(prefers-color-scheme:dark){:root{--bg:#171a20;--side:#111419;--fg:#e6e9ee;--mut:#9aa3b0;--ln:#2c323c;--ac:#8fb0ff;--code:#222730}}
*{box-sizing:border-box}html{scroll-padding-top:20px}body{margin:0;display:grid;grid-template-columns:250px minmax(0,1fr);background:var(--bg);color:var(--fg);font:16px/1.65 Inter,"Segoe UI",system-ui,sans-serif}
nav{position:sticky;top:0;height:100vh;overflow:auto;padding:28px 20px;background:var(--side);font-size:14px}nav b{display:block;font-size:17px;margin-bottom:14px}
nav a{display:block;padding:4px 0;color:var(--mut);text-decoration:none}nav a:hover,nav a.on{color:var(--fg)}nav a.on{font-weight:600}nav .toc{margin:6px 0 14px 12px}
main{max-width:860px;padding:44px 48px 80px}h1{font-size:32px;line-height:1.2;margin:0 0 20px}h2{font-size:22px;margin:44px 0 10px}h3{font-size:17px;margin:28px 0 8px}
a{color:var(--ac)}img{max-width:100%;border:1px solid var(--ln);border-radius:10px}code{background:var(--code);border-radius:5px;padding:2px 5px;font:.88em "Cascadia Mono",Consolas,monospace;overflow-wrap:anywhere}
pre{background:var(--code);border-radius:10px;padding:14px 16px;overflow-x:auto}pre code{padding:0;background:none;overflow-wrap:normal}
table{border-collapse:collapse;width:100%;font-size:15px}th,td{text-align:left;vertical-align:top;padding:8px 12px;border-bottom:1px solid var(--ln)}th{color:var(--mut);font-size:13px}
blockquote{margin:18px 0;padding:10px 18px;background:var(--side);border-radius:10px}.fig{background:#fff;color:#1c2430;border:1px solid var(--ln);border-radius:10px;padding:16px;overflow-x:auto;text-align:center}.fig svg{max-width:100%;height:auto}
@media(max-width:820px){body{display:block}nav{position:static;height:auto}main{padding:28px 20px}}@media print{nav{display:none}body{display:block}}
'@
$missing = @()
foreach ($p in $pages.Keys) {
    $md = Get-Content (Join-Path $PSScriptRoot "$p.md") -Raw
    $figs = [System.Collections.Generic.List[string]]::new()
    $needsScript = $false
    $md = [regex]::Replace($md, '(?s)```mermaid\r?\n(.*?)```', {
        param($m)
        $code = $m.Groups[1].Value.Replace("`r`n", "`n").Trim()
        $id = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($code))).Substring(0, 10).ToLower()
        $svg = Join-Path $PSScriptRoot "img\sema-$id.svg"
        if (Test-Path $svg) { $figs.Add("<div class=`"fig`">$(Get-Content $svg -Raw)</div>") }
        else { $script:missing += "sema-$id.svg ($p)"; Set-Variable needsScript $true -Scope 1; $figs.Add("<div class=`"fig`"><pre class=`"mermaid`">$([Net.WebUtility]::HtmlEncode($code))</pre></div>") }
        "`nFIG$($figs.Count - 1)FIG`n"
    })
    $html = ($md | ConvertFrom-Markdown).Html
    for ($i = 0; $i -lt $figs.Count; $i++) { $html = $html.Replace("<p>FIG${i}FIG</p>", $figs[$i]) }
    $html = $html.Replace('src="img/', 'src="../img/') -replace 'href="([A-Z]+)\.md', 'href="$1.html'
    $title = [regex]::Match($html, '<h1[^>]*>(.*?)</h1>').Groups[1].Value
    $toc = -join ([regex]::Matches($html, '<h2 id="([^"]+)">(.*?)</h2>') | ForEach-Object { "<a href=`"#$($_.Groups[1].Value)`">$($_.Groups[2].Value)</a>" })
    $nav = -join ($pages.Keys | ForEach-Object { $on = if ($_ -eq $p) { ' class="on"' }; "<a$on href=`"$_.html`">$($pages[$_])</a>" + $(if ($_ -eq $p) { "<div class=`"toc`">$toc</div>" }) })
    $script = if ($needsScript) { '<script src="https://cdn.jsdelivr.net/npm/mermaid@11/dist/mermaid.min.js"></script><script>window.mermaid&&mermaid.initialize({startOnLoad:true})</script>' }
    $page = "<!DOCTYPE html>`n<html lang=`"tr`"><head><meta charset=`"utf-8`"><meta name=`"viewport`" content=`"width=device-width, initial-scale=1`"><title>$title · DbComparer</title><style>`n$css`n</style></head><body><nav><b>DbComparer</b>$nav</nav><main>`n$html</main>$script</body></html>`n"
    [IO.File]::WriteAllText((Join-Path $out "$p.html"), $page.Replace("`r`n", "`n"))
}
if ($missing) { Write-Warning "Çizilmemiş şema: $($missing -join ', ')" }
Get-ChildItem $out | ForEach-Object { "$($_.Name) $([math]::Round($_.Length / 1kb)) KB" }
