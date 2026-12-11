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
    public static string Render(ReportSnapshot snapshot, string? echartsScript = null)
    {
        var script = string.IsNullOrEmpty(echartsScript)
            ? "<script src=\"https://cdn.jsdelivr.net/npm/echarts@6/dist/echarts.min.js\"></script>"
            : "<script>" + echartsScript.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase) + "</script>";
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
  .v h3 { margin: 0 0 4px; font-size: 13px; font-weight: 600; }
  .v .body { flex: 1; min-height: 0; overflow: auto; }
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
      box.appendChild(el('h3', '', w.title)); var body = el('div', 'body'); box.appendChild(body); grid.appendChild(box);
      var r = byId[w.id];
      if (!r) { body.appendChild(el('div', 'err', '沒有資料')); return; }
      if (r.error) { body.appendChild(el('div', 'err', r.error)); return; }
      var cols = r.columns.map(function (c) { return c.name; });
      var num = r.columns.filter(function (c) { return c.type === 'number'; }).map(function (c) { return c.name; });
      if (w.type === 'kpi') { var y = (w.y && w.y[0]) || cols[0]; body.appendChild(el('div', 'kpi', r.rows[0] ? fmt(r.rows[0][y], w.format) : '—')); return; }
      if (w.type === 'table' || w.type === 'slicer') {
        var t = el('table'), hr = el('tr'); cols.forEach(function (c) { hr.appendChild(el('th', num.indexOf(c) >= 0 ? 'n' : '', c)); });
        var th = el('thead'); th.appendChild(hr); t.appendChild(th); var tb = el('tbody');
        r.rows.forEach(function (row) { var tr = el('tr'); cols.forEach(function (c) { tr.appendChild(el('td', num.indexOf(c) >= 0 ? 'n' : '', fmt(row[c], typeof row[c] === 'number' && /率|rate/i.test(c) ? 'percent' : undefined))); }); tb.appendChild(tr); });
        t.appendChild(tb); body.appendChild(t); return;
      }
      body.style.overflow = 'hidden';
      var x = w.x || cols.filter(function (c) { return num.indexOf(c) < 0; })[0] || cols[0];
      var ys = (w.y && w.y.length) ? w.y : num.filter(function (c) { return c !== x; }).slice(0, 1);
      var chart = echarts.init(body); charts.push(chart);
      var tip = function (v) { return fmt(v, w.format); };
      if (w.type === 'pie' || w.type === 'donut') {
        chart.setOption({ color: palette, tooltip: { trigger: 'item', valueFormatter: tip }, legend: { type: 'scroll', bottom: 0 },
          series: [{ type: 'pie', radius: w.type === 'donut' ? ['42%', '66%'] : [0, '66%'], center: ['50%', '45%'], label: { formatter: '{d}%' },
            data: r.rows.map(function (row) { return { name: String(row[x]), value: row[ys[0]] }; }) }] });
        return;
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
      var cat = { type: 'category', data: cats, inverse: h }, val = { type: 'value', axisLabel: { formatter: function (v) { return fmt(v, w.format, true); } } };
      chart.setOption({ color: palette, grid: { left: 4, right: 12, top: series.length > 1 ? 28 : 12, bottom: 4, containLabel: true },
        tooltip: { trigger: 'axis', valueFormatter: tip }, legend: series.length > 1 ? { type: 'scroll', top: 0 } : undefined,
        xAxis: h ? val : cat, yAxis: h ? cat : val,
        series: series.map(function (s) { return { name: s.name, type: line ? 'line' : 'bar', data: s.data, stack: w.type === 'stacked' ? 't' : undefined, areaStyle: w.type === 'area' ? { opacity: .2 } : undefined, barMaxWidth: 40 }; }) });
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
