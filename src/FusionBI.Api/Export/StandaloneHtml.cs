using System.Net;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;

namespace FusionBI.Api.Export;

/// <summary>
/// 把報表快照輸出成單一 HTML 檔：資料以 JSON 內嵌，圖表用 ECharts（CDN）繪製。
/// 不需要後端、可以直接放在電視牆 / 內部網頁 / 寄給別人常駐顯示。
/// </summary>
public static class StandaloneHtml
{
    /// <param name="echartsScript">echarts.min.js 內容；提供時內嵌（離線可用），否則使用 CDN。</param>
    /// <param name="visualsScript">fusion-visuals.js 內容（熱力圖、甘特圖等內建組件的繪圖，前端建置時產生）。</param>
    public static string Render(ReportSnapshot snapshot, string? echartsScript = null, string? visualsScript = null)
    {
        static string Inline(string js) => "<script>" + js.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase) + "</script>";
        var script = string.IsNullOrEmpty(echartsScript)
            ? "<script src=\"https://cdn.jsdelivr.net/npm/echarts@6/dist/echarts.min.js\"></script>"
            : Inline(echartsScript);
        if (!string.IsNullOrEmpty(visualsScript)) script += "\n" + Inline(visualsScript);
        // 避免資料中的 </script> 提前結束 script 區塊
        var json = FusionJson.Serialize(snapshot).Replace("</", "<\\/", StringComparison.Ordinal);
        var title = WebUtility.HtmlEncode(snapshot.Spec.Title);
        return Template.Replace("__ECHARTS__", script, StringComparison.Ordinal)
                       .Replace("__TITLE__", title, StringComparison.Ordinal)
                       .Replace("__DATA__", json, StringComparison.Ordinal);
    }

    private const string Template = """
<!doctype html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>__TITLE__ · FusionBI</title>
__ECHARTS__
<style>
  :root { font-family: 'Segoe UI', 'Microsoft JhengHei', 'PingFang TC', sans-serif; color: #252423; }
  body { margin: 0; background: #EAEAEA; }
  header { background: #252423; color: #fff; padding: 10px 20px; display: flex; align-items: center; gap: 16px; }
  header h1 { margin: 0; font-size: 16px; font-weight: 600; flex: 1; }
  header .meta { font-size: 12px; color: #C8C6C4; }
  nav { background: #fff; display: flex; gap: 2px; padding: 0 12px; border-bottom: 1px solid #E1DFDD; }
  nav button { border: none; background: none; padding: 9px 16px; font: inherit; font-size: 13px; cursor: pointer; border-bottom: 3px solid transparent; color: #605E5C; }
  nav button.on { border-bottom-color: #F2C811; color: #252423; font-weight: 600; }
  main { max-width: 1400px; margin: 20px auto; background: #fff; padding: 14px; box-shadow: 0 2px 6px rgba(0,0,0,.12); }
  .grid { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); grid-auto-rows: 70px; gap: 12px; }
  .v { background: #fff; box-shadow: 0 1px 2px rgba(0,0,0,.08); padding: 8px 10px; display: flex; flex-direction: column; min-width: 0; min-height: 0; }
  .v .sub { font-size: 12px; opacity: .65; margin: -2px 0 4px; }
  .delta { text-align: center; font-size: 12px; padding-bottom: 6px; } .delta.good { color: #067647; } .delta.bad { color: #B42318; }
  .v h3 { margin: 0 0 4px; font-size: 13px; font-weight: 600; }
  .v .body { flex: 1; min-height: 0; overflow: auto; }
  iframe.html { width: 100%; height: 100%; border: 0; display: block; }
  .kpi { display: flex; align-items: center; justify-content: center; height: 100%; font-size: 34px; font-weight: 600; }
  table { width: 100%; border-collapse: collapse; font-size: 12px; }
  th { text-align: left; position: sticky; top: 0; background: #fff; border-bottom: 1px solid #C8C6C4; padding: 6px 8px; }
  td { padding: 5px 8px; border-bottom: 1px solid #F3F2F1; white-space: nowrap; }
  td.n, th.n { text-align: right; }
  .err { color: #A4262C; font-size: 12px; }
  @media (max-width: 1000px) { .grid > * { grid-column: span 12 !important; } }
</style>
</head>
<body>
<header><h1 id="title"></h1><span class="meta" id="meta"></span></header>
<nav id="tabs"></nav>
<main><div class="grid" id="grid"></div></main>
<script id="data" type="application/json">__DATA__</script>
<script>
(function () {
  var snap = JSON.parse(document.getElementById('data').textContent);
  var spec = snap.spec, palette = ['#118DFF','#12239E','#E66C37','#6B007B','#E044A7','#744EC2','#D9B300','#D64550','#197278','#1AAB40'];
  // 報表主題（只接受 #RRGGBB 這類顏色）
  var th = spec.theme || {}, ok = function (c) { return typeof c === 'string' && /^#([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/i.test(c); };
  if (th.palette && th.palette.filter(ok).length) palette = th.palette.filter(ok);
  var accent = ok(th.accent) ? th.accent : null, textColor = ok(th.text) ? th.text : null;
  if (ok(th.background)) { document.querySelector('main').style.background = th.background; document.body.style.background = th.background; }
  // 傳統（企業看板）風格：細框、直角、表格長條用灰色
  var classic = th.look === 'classic';
  if (classic) {
    var rs = document.documentElement.style;
    rs.setProperty('--rt-bar', '#A6A6A6'); rs.setProperty('--rt-bar-radius', '0px');
    rs.setProperty('--rt-band', '#F2F2F2'); rs.setProperty('--rt-group', '#E7E7E7'); rs.setProperty('--rt-line', '#D9D9D9');
  }
  function themeBox(box) {
    if (classic) { box.style.border = '1px solid #D9D9D9'; box.style.boxShadow = 'none'; }
    if (ok(th.card)) box.style.background = th.card;
    if (textColor) box.style.color = textColor;
    if (typeof th.radius === 'number' && th.radius >= 0 && th.radius <= 24) box.style.borderRadius = th.radius + 'px';
  }
  var axisText = textColor ? { color: textColor } : undefined;
  // 內建組件（熱力圖、甘特圖）：繪圖程式和報表畫面共用（fusion-visuals.js）
  var components = ['heatmap', 'gantt', 'gauge', 'barlist'], themeCard = ok(th.card) ? th.card : '#FFFFFF';
  function fade(a) { var h = textColor.slice(1); if (h.length < 6) h = h.split('').map(function (x) { return x + x; }).join('');
    return 'rgba(' + parseInt(h.slice(0, 2), 16) + ',' + parseInt(h.slice(2, 4), 16) + ',' + parseInt(h.slice(4, 6), 16) + ',' + a + ')'; }
  // 文字區塊：純文字（textContent，不會被當成 HTML），{{參數}} 換成發佈當下的參數值
  function textBox(w, box, params) {
    var st = w.textStyle || {}, v = { top: 'flex-start', middle: 'center', bottom: 'flex-end' };
    box.className = 'v text';
    box.style.display = 'flex'; box.style.flexDirection = 'column'; box.style.justifyContent = v[st.vAlign] || 'center';
    box.style.padding = '4px 10px';
    if (st.background === 'card') themeBox(box);
    else if (st.background === 'accent') { box.style.background = accent || '#118DFF'; box.style.color = '#fff'; }
    else if (ok(st.background)) box.style.background = st.background;
    else if (st.background === 'soft') {
      // 標題列：傳統風格是灰色橫條（左側深一點的標題區），精緻風格是主題色淡色漸層
      if (classic) { box.style.background = 'linear-gradient(90deg, #BFC3D6 0, #BFC3D6 34%, #D9D9D9 34%, #E4E4E4 100%)'; box.style.boxShadow = 'none'; box.style.color = textColor || '#262626'; }
      else { var a7 = accent && accent.length === 7 ? accent : '#4F46E5'; box.style.background = 'linear-gradient(100deg, ' + a7 + '1F 0%, ' + a7 + '0A 60%, ' + themeCard + ' 100%)'; box.style.boxShadow = 'inset 4px 0 0 ' + a7; if (textColor) box.style.color = textColor; }
    }
    else { box.style.background = 'transparent'; box.style.boxShadow = 'none'; box.style.border = '0'; if (textColor) box.style.color = textColor; }
    if (typeof th.radius === 'number' && st.background) box.style.borderRadius = th.radius + 'px';
    var p = el('div', '', String(w.text || '').replace(/\{\{\s*([\w.-]+)\s*\}\}/g, function (m, k) { return params[k] != null ? String(params[k]) : m; }));
    p.style.whiteSpace = 'pre-wrap'; p.style.overflowWrap = 'anywhere';
    p.style.fontSize = (st.size >= 10 && st.size <= 72 ? st.size : 16) + 'px';
    p.style.fontWeight = st.bold ? '600' : '400'; p.style.fontStyle = st.italic ? 'italic' : 'normal';
    p.style.textAlign = ['left', 'center', 'right'].indexOf(st.align) >= 0 ? st.align : 'left';
    p.style.lineHeight = '1.35';
    if (ok(st.color)) p.style.color = st.color;
    box.appendChild(p);
    return box;
  }
  var nf = new Intl.NumberFormat('zh-TW', { maximumFractionDigits: 2 });
  var cf = new Intl.NumberFormat('zh-TW', { notation: 'compact', maximumFractionDigits: 1 });
  function fmt(v, f, s) {
    if (v === null || v === undefined) return '';
    if (typeof v !== 'number') return String(v);
    if (f === 'percent') return (v * 100).toFixed(1) + '%';
    if (f === 'currency') return '$' + (s ? cf.format(v) : nf.format(Math.round(v)));
    return s ? cf.format(v) : nf.format(v);
  }
  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; }
  document.getElementById('title').textContent = spec.title;
  document.getElementById('meta').textContent = '快照時間 ' + new Date(snap.publishedAt).toLocaleString('zh-TW');
  var charts = [];
  function render(pageId) {
    charts.forEach(function (c) { c.dispose(); }); charts = [];
    var page = spec.pages.filter(function (p) { return p.id === pageId; })[0];
    var result = snap.pages[pageId] || { visuals: [] };
    var byId = {}; result.visuals.forEach(function (v) { byId[v.id] = v; });
    var grid = document.getElementById('grid'); grid.innerHTML = '';
    page.widgets.forEach(function (w) {
      var box = el('section', 'v'); box.style.gridColumn = 'span ' + (w.width || 6); box.style.gridRow = 'span ' + (w.height || 4);
      if (w.type === 'text') { grid.appendChild(textBox(w, box, result.parameters || {})); return; }
      themeBox(box);
      // 「樣式」窗格：卡片底色、隱藏標題列
      var vs = w.style || {};
      if (ok(vs.background)) box.style.background = vs.background;
      if (!vs.hideTitle) { box.appendChild(el('h3', '', w.title)); if (w.subtitle) box.appendChild(el('div', 'sub', w.subtitle)); }
      var body = el('div', 'body'); box.appendChild(body); grid.appendChild(box);
      var r = byId[w.id];
      if (!r) { body.appendChild(el('div', 'err', '沒有資料')); return; }
      if (r.error) { body.appendChild(el('div', 'err', r.error)); return; }
      if (w.type === 'html') { var f = el('iframe', 'html'); f.setAttribute('sandbox', 'allow-popups'); f.srcdoc = r.html || ''; body.appendChild(f); return; }
      if (components.indexOf(w.type) >= 0) {
        body.style.overflow = 'hidden';
        if (!window.FusionVisuals) { body.appendChild(el('div', 'err', '這個版本的匯出檔缺少組件繪圖程式（請重新建置前端後再匯出）。')); return; }
        var built = window.FusionVisuals.build({ widget: w, result: r, highlight: undefined, height: body.clientHeight || (w.height || 4) * 82 - 40, width: body.clientWidth || undefined,
          colors: { palette: palette, text: textColor || '#252423', label: textColor ? fade(.7) : '#605E5C', axis: textColor ? fade(.3) : '#C8C6C4',
            split: textColor ? fade(.12) : '#EDEBE9', accent: accent || palette[0], card: themeCard },
          format: function (v, s) { return fmt(v, w.format, s); } });
        if (built.error) { body.appendChild(el('div', 'err', built.error)); return; }
        var cc = echarts.init(body); charts.push(cc); cc.setOption(built.option); return;
      }
      var cols = r.columns.map(function (c) { return c.name; });
      var num = r.columns.filter(function (c) { return c.type === 'number'; }).map(function (c) { return c.name; });
      if (w.type === 'kpi') {
        // 有 x（期間）且多列：最後一列是目前的值、倒數第二列是比較基準；或 kpiStyle + y 兩個欄位
        var y = (w.y && w.y[0]) || num[0] || cols[0], rows = r.rows, cur, prev;
        if (w.x && rows.length > 1) { cur = rows[rows.length - 1][y]; prev = rows[rows.length - 2][y]; }
        else if (rows[0]) { cur = rows[0][y]; if (w.kpiStyle && w.y && w.y.length === 2) prev = rows[0][w.y[1]]; }
        body.style.display = 'flex'; body.style.flexDirection = 'column';
        var k = el('div', 'kpi', cur === undefined ? '—' : fmt(cur, w.format)); k.style.height = 'auto'; k.style.flex = '1'; if (accent) k.style.color = accent; body.appendChild(k);
        if (typeof cur === 'number' && typeof prev === 'number' && prev !== 0) {
          var pct = (cur - prev) / Math.abs(prev) * 100, good = (pct >= 0) !== !!(w.kpiStyle && w.kpiStyle.invert);
          var d = el('div', 'delta ' + (good ? 'good' : 'bad'), (pct >= 0 ? '▲ ' : '▼ ') + Math.abs(pct).toFixed(1) + '% ' + ((w.kpiStyle && w.kpiStyle.compareLabel) || '較前期'));
          body.appendChild(d);
        }
        return;
      }
      if (w.type === 'table' && window.FusionVisuals && window.FusionVisuals.table) {
        // 表格與報表畫面共用同一份繪製程式（分組合併、長條、增減、燈號）
        if (!document.getElementById('fbt-css')) { var css = el('style'); css.id = 'fbt-css'; css.textContent = window.FusionVisuals.tableCss; document.head.appendChild(css); }
        body.innerHTML = window.FusionVisuals.table(w, r, function (c, v) { return fmt(v, typeof v === 'number' && /率|rate|ratio|pct|percent/i.test(c) ? 'percent' : w.format); });
        return;
      }
      if (w.type === 'table' || w.type === 'slicer') {
        var t = el('table'), hr = el('tr'); cols.forEach(function (c) { hr.appendChild(el('th', num.indexOf(c) >= 0 ? 'n' : '', c)); });
        var th = el('thead'); th.appendChild(hr); t.appendChild(th); var tb = el('tbody');
        r.rows.forEach(function (row) { var tr = el('tr'); cols.forEach(function (c) { tr.appendChild(el('td', num.indexOf(c) >= 0 ? 'n' : '', fmt(row[c], typeof row[c] === 'number' && /率|rate/i.test(c) ? 'percent' : undefined))); }); tb.appendChild(tr); });
        t.appendChild(tb); body.appendChild(t); return;
      }
      body.style.overflow = 'hidden';
      if (window.FusionVisuals && window.FusionVisuals.chart) {
        // 一般圖表和報表畫面共用同一份繪製程式（含配色、圖例、座標軸標題、資料標籤等樣式）
        var ch = echarts.init(body); charts.push(ch);
        ch.setOption(window.FusionVisuals.chart({ widget: w, result: r, colors: window.FusionVisuals.chartColors(th), modern: window.FusionVisuals.isModern(th),
          format: function (v, s) { return fmt(v, w.format, s); } }).option);
        return;
      }
      var x = w.x || cols.filter(function (c) { return num.indexOf(c) < 0; })[0] || cols[0];
      var ys = (w.y && w.y.length) ? w.y : num.filter(function (c) { return c !== x; }).slice(0, 1);
      var chart = echarts.init(body); charts.push(chart);
      var tip = function (v) { return fmt(v, w.format); };
      // 這張圖自己的配色（options.colors）
      var own = (w.options && Array.isArray(w.options.colors) ? w.options.colors : []).filter(ok), palette0 = palette;
      if (own.length) palette = own;
      if (w.type === 'pie' || w.type === 'donut') {
        chart.setOption({ color: palette, textStyle: axisText, tooltip: { trigger: 'item', valueFormatter: tip }, legend: { type: 'scroll', bottom: 0, textStyle: axisText },
          series: [{ type: 'pie', radius: w.type === 'donut' ? ['42%', '66%'] : [0, '66%'], center: ['50%', '45%'], label: { formatter: '{d}%', color: textColor || undefined, textBorderWidth: 0 },
            data: r.rows.map(function (row) { return { name: String(row[x]), value: row[ys[0]] }; }) }] });
        palette = palette0; return;
      }
      var cats = []; r.rows.forEach(function (row) { var k = String(row[x]); if (cats.indexOf(k) < 0) cats.push(k); });
      var series;
      if (w.series) {
        var names = []; r.rows.forEach(function (row) { var n = String(row[w.series]); if (names.indexOf(n) < 0) names.push(n); });
        series = names.map(function (n) { return { name: n, data: cats.map(function (c) { var m = r.rows.filter(function (row) { return String(row[w.series]) === n && String(row[x]) === c; })[0]; return m ? m[ys[0]] : null; }) }; });
      } else {
        series = ys.map(function (yc) { return { name: yc, data: cats.map(function (c) { var m = r.rows.filter(function (row) { return String(row[x]) === c; })[0]; return m ? m[yc] : null; }) }; });
      }
      var line = w.type === 'line' || w.type === 'area', h = w.type === 'hbar';
      var cat = { type: 'category', data: cats, inverse: h, axisLabel: axisText }, val = { type: 'value', axisLabel: { formatter: function (v) { return fmt(v, w.format, true); }, color: axisText && axisText.color } };
      chart.setOption({ color: palette, textStyle: axisText, grid: { left: 4, right: 12, top: series.length > 1 ? 28 : 12, bottom: 4, containLabel: true },
        tooltip: { trigger: 'axis', valueFormatter: tip }, legend: series.length > 1 ? { type: 'scroll', top: 0, textStyle: axisText } : undefined,
        xAxis: h ? val : cat, yAxis: h ? cat : val,
        series: series.map(function (s) { return { name: s.name, type: line ? 'line' : 'bar', data: s.data, stack: w.type === 'stacked' ? 't' : undefined, areaStyle: w.type === 'area' ? { opacity: .2 } : undefined, barMaxWidth: 40 }; }) });
      palette = palette0;
    });
  }
  var tabs = document.getElementById('tabs');
  spec.pages.forEach(function (p, i) {
    var b = el('button', i === 0 ? 'on' : '', p.name);
    b.onclick = function () { Array.prototype.forEach.call(tabs.children, function (c) { c.className = ''; }); b.className = 'on'; render(p.id); };
    tabs.appendChild(b);
  });
  if (spec.pages.length < 2) tabs.style.display = 'none';
  render(spec.pages[0].id);
  window.addEventListener('resize', function () { charts.forEach(function (c) { c.resize(); }); });
})();
</script>
</body>
</html>
""";
}
