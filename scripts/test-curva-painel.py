"""Fase 04F: na Visão geral, o gráfico soma o mesmo valor do cartão de faturamento, em hoje, 7 e 30 dias.
Uso: python -X utf8 scripts/test-curva-painel.py http://localhost:5191 [pasta das fotos]   (só servidor local, banco com vendas)"""
import sys
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 else None; assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
ruins = 0
with sync_playwright() as pw:
    br = pw.chromium.launch(); g = br.new_context(viewport={"width": 1280, "height": 1000}, service_workers="block").new_page(); g.goto(BASE + "/painel", wait_until="domcontentloaded"); g.wait_for_function("window.FruviApi && FruviApi.login")
    g.evaluate("() => FruviApi.login('rafael@fruvi.com.br', 'fruvi123')"); g.reload(wait_until="domcontentloaded"); g.wait_for_function("typeof setOsTab === 'function' && FruviApi.token && FruviApi.connected && state.products.length"); g.evaluate("() => setOsTab('overview')")
    for r in ("hoje", "7d", "30d"):
        g.evaluate("r => { state.osChartRange = r; renderDashboard(); }", r); g.wait_for_function("r => osKpi[r] && osKpi[r].data", arg=r); g.wait_for_timeout(500)
        d = g.evaluate("r => { const v = osKpiReal(osComputeRealOverview(r), r); return { cartao: v.totalNum, grafico: Math.round(v.pts.reduce((a, p) => a + p.v, 0) * 100) / 100, pts: v.pts.map(p => p.l + ' ' + p.v), vendas: v.orders, texto: document.querySelector('#lgChartCard').innerText.split('\\n')[1], top: v.topFruits.map(t => t.prod.name + ' ' + t.sold) }; }", r)
        ok = abs(d["cartao"] - d["grafico"]) < .005 and (d["texto"].startswith(str(d["vendas"])) or d["vendas"] == 0); ruins += not ok; print(("ok   " if ok else "ERRO ") + r, d)
        if OUT: g.locator("#lgChartCard").scroll_into_view_if_needed(); g.screenshot(path=f"{OUT}/curva-{r}.jpg", type="jpeg", quality=80)
    br.close()
print(f"\n{3 - ruins}/3 na curva do painel"); sys.exit(1 if ruins else 0)
