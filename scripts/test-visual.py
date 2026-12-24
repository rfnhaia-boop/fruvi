"""Fase 04F: passa por todas as telas em oito larguras e aponta o que quebra. Só em servidor local de teste.
Uso: python -X utf8 scripts/test-visual.py http://localhost:5191 larguras(ex: 320,390) [pasta-para-prints] [loja|painel|paginas|equipe|fornecedor|todas]"""
import json, os, sys, time, uuid, urllib.request
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); WIDTHS = [int(x) for x in sys.argv[2].split(",")]; OUT = sys.argv[3] if len(sys.argv) > 3 and sys.argv[3] != "-" else None; QUAIS = sys.argv[4] if len(sys.argv) > 4 else "todas"
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
achados, telas = [], 0
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.9.{WIDTHS[0] % 250}.{int(time.time() * 7) % 250 + 1}"})
    if t: r.add_header("Authorization", "Bearer " + t)
    with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else None
OLHA = r"""() => { const W = document.documentElement.clientWidth, out = {}, nome = e => (e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + ' "' + (e.getAttribute('aria-label') || e.innerText || e.placeholder || e.getAttribute('src') || '').trim().replace(/\s+/g,' ').slice(0, 40) + '"');
  const add = (k, v) => (out[k] = out[k] || []).length < 6 && !out[k].includes(v) && out[k].push(v);
  const vis = e => { const r = e.getBoundingClientRect(), s = getComputedStyle(e); return r.width > 1 && r.height > 1 && s.visibility !== 'hidden' && +s.opacity > .05 && !(e.closest('[aria-hidden="true"],[inert]')) && e.checkVisibility({opacityProperty: true}); };
  const rola = e => { for (let p = e.parentElement; p; p = p.parentElement) { const s = getComputedStyle(p); if (/(auto|scroll|hidden|clip)/.test(s.overflowX)) return p; } return null; };
  if (document.documentElement.scrollWidth > W + 1) add('rolagem lateral da página', document.documentElement.scrollWidth - W + 'px');
  const lum = c => { const f = v => (v /= 255) <= .03928 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4; return .2126 * f(c[0]) + .7152 * f(c[1]) + .0722 * f(c[2]); };
  const cv = document.createElement('canvas').getContext('2d', {willReadFrequently: true}); const cache = {}; const cor = s => cache[s] || (cv.clearRect(0,0,1,1), cv.fillStyle = s, cv.fillRect(0,0,1,1), cache[s] = [...cv.getImageData(0,0,1,1).data]);
  const fundo = e => { for (let p = e; p; p = p.parentElement) { const s = getComputedStyle(p); if (s.backgroundImage !== 'none' || s.backdropFilter !== 'none') return null; const c = cor(s.backgroundColor); if (c[3] > 250) return c; if (c[3] > 8) return null; if (/(absolute|fixed)/.test(s.position)) return null; } return [255,255,255,255]; };
  for (const e of document.querySelectorAll('button,a[href],input:not([type=hidden]),select,textarea,[onclick]')) { if (!vis(e)) continue; const r = e.getBoundingClientRect();
    const p = rola(e), s = p && getComputedStyle(p); if ((r.left < -2 || r.right > W + 2) && !(p && /(auto|scroll)/.test(s.overflowX))) add('controle fora da tela', nome(e));
    if (/^(BUTTON|A)$/.test(e.tagName) && !(e.innerText || '').trim() && !e.getAttribute('aria-label') && !e.title && !e.querySelector('img[alt]:not([alt=""]),title')) add('botão sem nome para leitor de tela', e.outerHTML.slice(0, 110));
    if (/^(INPUT|SELECT|TEXTAREA)$/.test(e.tagName) && !/^(checkbox|radio|file|range)$/.test(e.type) && !(e.labels && e.labels.length) && !e.getAttribute('aria-label') && !e.getAttribute('aria-labelledby') && !e.title && !e.placeholder) add('campo sem nome', e.outerHTML.slice(0, 110));
    if (W < 768 && Math.min(r.width, r.height) < 24 && !/^(checkbox|radio)$/.test(e.type) && !(e.tagName === 'A' && getComputedStyle(e).display === 'inline')) add('toque menor que 24px', nome(e) + ` ${r.width | 0}x${r.height | 0}`);
    if (W < 768 && /^(INPUT|SELECT|TEXTAREA)$/.test(e.tagName) && !/^(checkbox|radio|range|file)$/.test(e.type) && parseFloat(getComputedStyle(e).fontSize) < 16) add('campo com letra < 16px (iPhone dá zoom)', nome(e) + ' ' + getComputedStyle(e).fontSize); }
  const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT); let n;
  while (n = w.nextNode()) { const t = n.nodeValue.trim(); if (t.length < 2) continue; const e = n.parentElement; if (!e || /^(SCRIPT|STYLE|NOSCRIPT|OPTION|TITLE)$/.test(e.tagName) || !vis(e)) continue; const s = getComputedStyle(e);
    if (/\b(undefined|NaN|null|\[object)\b/.test(t)) add('texto quebrado', t.slice(0, 60));
    if (e.scrollWidth > e.clientWidth + 3 && e.clientWidth > 0 && /(hidden|clip)/.test(s.overflowX) && s.textOverflow !== 'ellipsis' && s.whiteSpace === 'nowrap') add('texto cortado', nome(e));
    if (parseFloat(s.fontSize) < 10) add('letra menor que 10px', t.slice(0, 30) + ' ' + s.fontSize);
    const b = fundo(e), c = cor(s.color); if (b && c[3] > 250) { const a = lum(c), d = lum(b), k = (Math.max(a, d) + .05) / (Math.min(a, d) + .05), g = parseFloat(s.fontSize) >= 24 || (parseFloat(s.fontSize) >= 18.6 && +s.fontWeight >= 700); if (k < (g ? 3 : 4.5) && !e.closest('[disabled]')) add(k < 3 ? 'contraste fraco (<3)' : 'contraste abaixo de 4,5', `${t.slice(0, 28)} ${k.toFixed(1)}`); } }
  for (const i of document.images) if (vis(i) && i.complete && !i.naturalWidth) add('foto quebrada', i.src.slice(-60)); else if (vis(i) && i.naturalWidth) { const r = i.getBoundingClientRect(), s = getComputedStyle(i); if (s.objectFit === 'fill' && Math.abs(r.width / r.height - i.naturalWidth / i.naturalHeight) > .06 * (i.naturalWidth / i.naturalHeight)) add('foto distorcida', i.src.slice(-50)); }
  for (const d of document.querySelectorAll('[role=dialog],dialog[open],.fk-pop')) if (vis(d)) { const r = d.getBoundingClientRect(); if (r.bottom > innerHeight + 2 || r.top < -2) add('janela maior que a tela', nome(d)); }
  return out; }"""
def olha(pg, onde, w, erros):
    global telas; telas += 1
    try: r = pg.evaluate(OLHA)
    except Exception as e: r = {"não deu para olhar": [str(e)[:120]]}
    for f in [f for f in pg.frames if f != pg.main_frame and f.url.startswith(BASE)]:
        try:
            for k, v in f.evaluate(OLHA).items(): r.setdefault(k, []).extend(v)
        except Exception: pass
    if erros: r["erro de programa"] = list(dict.fromkeys(erros)); erros.clear()
    for k, v in r.items(): achados.append((k, onde, w, v))
    if OUT and w in (320, 390, 768, 1280, 1920): os.makedirs(OUT, exist_ok=True); pg.screenshot(path=f"{OUT}/{onde.replace(' ', '-').replace('/', '-')}-{w}.jpg", type="jpeg", quality=55)
def tenta(pg, js, espera=450):
    try: pg.evaluate(js); pg.wait_for_timeout(espera); return True
    except Exception as e: achados.append(("ação falhou", js[:70], pg.viewport_size["width"], [str(e)[:140]])); return False

with sync_playwright() as pw:
    br = pw.chromium.launch(); conta = f"vis-{uuid.uuid4().hex[:8]}@exemplo.test"
    adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
    cli = api("POST", "/api/auth/register", None, {"name": "Cliente Visual", "email": conta, "password": "Teste12345", "phone": "11999990000"})["token"]
    prods = [p for p in api("GET", "/api/products") if p["active"]][:3]
    for h in api("GET", "/api/delivery/availability")["days"][0]["slots"]: api("POST", "/api/delivery/slots", adm, {"id": h["id"], "label": h["label"], "capacity": 500})
    vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in reversed(api("GET", "/api/delivery/availability")["days"]) for s in d["slots"] if s["open"])
    ped = api("POST", "/api/orders", cli, {"items": [{"productId": p["id"], "quantity": 2, "label": p["unit"]} for p in prods], "paymentMethod": "pix", "customerName": "Cliente Visual", "requestKey": uuid.uuid4().hex, **vaga})
    guardado = {}
    def fora(rota):
        # letra e estilo que vêm da internet: baixa uma vez só
        u = rota.request.url
        if u.startswith(BASE) or not u.startswith("http"): return rota.fallback()
        if u not in guardado:
            try: x = rota.fetch(timeout=12000); guardado[u] = dict(status=x.status, headers={k: v for k, v in x.headers.items() if k in ("content-type", "access-control-allow-origin")}, body=x.body())
            except Exception: guardado[u] = None
        return rota.fulfill(**guardado[u]) if guardado[u] else rota.abort()
    def nova(w):
        cx = br.new_context(viewport={"width": w, "height": 740 if w < 768 else 900}, locale="pt-BR", reduced_motion="reduce", has_touch=w < 768); cx.route("**/*", fora); pg = cx.new_page(); pg.set_default_timeout(25000); erros = []
        pg.on("pageerror", lambda e: erros.append(str(e)[:160])); pg.on("response", lambda r: r.status >= 500 and erros.append(f"{r.status} {r.url[-60:]}")); return pg, erros
    for w in WIDTHS:
        if QUAIS in ("todas", "loja"):
            pg, er = nova(w); pg.goto(BASE + "/", wait_until="domcontentloaded"); pg.wait_for_function("typeof ddGo === 'function' && state.products.length > 0"); pg.wait_for_timeout(700); olha(pg, "loja primeiro acesso", w, er)
            for t in ("home", "busca", "cestas", "sacola", "lista", "login"): tenta(pg, f"() => ddGo('{t}')") and olha(pg, f"loja visitante {t}", w, er)
            pg.evaluate("([e,s]) => FruviApi.login(e,s)", [conta, "Teste12345"]); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof ddGo === 'function' && state.products.length > 0"); pg.wait_for_timeout(900)
            for t in ("home", "busca", "cestas", "perfil", "notificacoes", "rastreio", "completar", "cuidado", "selecao"): tenta(pg, f"() => ddGo('{t}')") and olha(pg, f"loja {t}", w, er)
            tenta(pg, "() => { state.selectedProductId = state.products.find(p => p.active).id; (window.openProduct || window.ddOpenProduct || (() => ddGo('product')))(state.selectedProductId); }") and olha(pg, "loja produto", w, er)
            pg.context.close()
        if QUAIS in ("todas", "painel"):
            pg, er = nova(w); pg.goto(BASE + "/painel", wait_until="domcontentloaded"); pg.wait_for_function("window.FruviApi && FruviApi.login"); olha(pg, "painel entrada", w, er)
            pg.evaluate("() => FruviApi.login('rafael@fruvi.com.br','fruvi123')"); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof osSetProdView === 'function' && window.FruviApi && FruviApi.token && state.products.length > 0"); pg.wait_for_timeout(1200)
            for t in pg.evaluate("() => OS_TABS.map(t => t.id).filter(t => innerWidth >= 1024 || !['finance', 'compras', 'gestao'].includes(t))"):
                if not tenta(pg, f"() => setOsTab('{t}')", 1100): continue
                olha(pg, f"painel {t}", w, er)
                if t == "overview":
                    pg.wait_for_timeout(900); fin = api("GET", "/api/finance/overview?range=today", adm); tela = pg.evaluate("() => [...document.querySelectorAll('div')].find(d => !d.children.length && /^A gente vendeu/.test(d.textContent))?.nextElementSibling?.innerText || ''"); certo = f"R$ {fin['revenue']:,.2f}".replace(",", "x").replace(".", ",").replace("x", ".")
                    if tela.replace("\xa0", " ") != certo: achados.append(("número diferente do financeiro", "painel overview", w, [f"tela {tela}, financeiro {certo}"]))
                if t == "products":
                    for v in pg.evaluate("() => [...new Set([...document.querySelectorAll('[onclick*=osSetProdView]')].map(b => b.getAttribute('onclick').match(/'(\\w+)'/)[1]))]"): tenta(pg, f"() => osSetProdView('{v}')", 900) and olha(pg, f"painel produtos {v}", w, er)
                if t == "products":
                    # inteligência comercial: cada aba, o que abre dentro dela e as janelas
                    tenta(pg, "() => osSetProdView('inteligencia')", 500); pg.wait_for_function("window.FruviPrecos && document.querySelector('.lg-seg')")
                    pronto = "() => document.querySelector('#osWorkspace .iq') && !document.querySelector('.iq [aria-busy]')"
                    for aba, depois in (("radar", "FruviIntel.setFilter('radar', 'decided')"), ("mercado", "document.querySelector('.iq-mrow').click()"), ("compra", "document.querySelector('.iq-mrow').click()"), ("simulador", "FruviIntel.run()"), ("abc", "FruviIntel.setFilter('abcView', 'roles')"), ("sacola", "0")):
                        tenta(pg, f"() => FruviPrecos.setTab('{aba}')", 300); pg.wait_for_function(pronto, timeout=20000); pg.wait_for_timeout(250); olha(pg, f"painel inteligência {aba}", w, er)
                        if depois != "0" and tenta(pg, f"async () => {{ await {depois}; }}", 500): pg.wait_for_function(pronto, timeout=20000); pg.wait_for_timeout(300); olha(pg, f"painel inteligência {aba} aberto", w, er)
                    tenta(pg, "() => FruviIntel.setFilter('radar', 'all')", 100); tenta(pg, "() => FruviIntel.setFilter('abcView', 'curve')", 100)
                    for nome_, js in (("palavras", "FruviIntel.glossary()"), ("perguntas", "FruviIntel.questions()"), ("resposta", "FruviIntel.answer('mais_caros')"), ("faixas", "FruviIntel.settings()"), ("preço", "FruviIntel.product(state.products.find(p => p.active).id)"), ("escolher", "FruviIntel.choose()")):
                        tenta(pg, f"async () => {{ await {js}; }}", 500) and olha(pg, f"painel inteligência janela {nome_}", w, er)
                    tenta(pg, "() => { FruviIntel.close(); FruviPrecos.setTab('produtos'); }", 200)
                if t == "vitrines":
                    pg.wait_for_function("document.querySelector('[onclick*=\"FruviLoja.pick\"]')") and tenta(pg, "() => FruviLoja.pick('premium')", 500) and olha(pg, "painel vitrines escolher", w, er); tenta(pg, "() => FruviLoja.close()", 200)
                if t == "orders":
                    tenta(pg, "() => { state.osOrdersSubTab = 'calendario'; setOsTab('orders'); }", 400) and pg.wait_for_selector(".lj-day") and olha(pg, "painel calendário", w, er)
                    tenta(pg, "() => { const d = [...document.querySelectorAll('[onclick*=\"FruviLoja.day(\"]')]; d[4].click(); FruviLoja.dayset('kind', 'open'); }", 500) and olha(pg, "painel calendário dia", w, er); tenta(pg, "() => { FruviLoja.close(); state.osOrdersSubTab = 'pedidos'; }", 200)
                for f in [f for f in pg.frames if f != pg.main_frame and f.url.startswith(BASE)]:
                    q = f.evaluate("() => [...document.querySelectorAll('[role=tab],nav button,.tabs button,[data-tab],[data-aba]')].filter(b => b.offsetWidth).length")
                    for i in range(1, min(q, 14)):
                        try: nome = f.evaluate("i => { const b = [...document.querySelectorAll('[role=tab],nav button,.tabs button,[data-tab],[data-aba]')].filter(b => b.offsetWidth)[i]; b.click(); return b.innerText.trim().split('\\n')[0].slice(0, 24); }", i)
                        except Exception: break
                        pg.wait_for_timeout(600); olha(pg, f"painel {t} {nome}", w, er)
            pg.context.close()
        if QUAIS in ("todas", "paginas"):
            pg, er = nova(w); pg.goto(BASE + "/termos", wait_until="domcontentloaded"); pg.evaluate("t => localStorage.setItem('fruvi_jwt_painel', t)", adm)
            for app in ("financeiro", "compras", "gestao", "privacidade", "termos", "nao-existe"):
                pg.goto(f"{BASE}/{app}/?solo=1", wait_until="domcontentloaded"); pg.wait_for_timeout(1300); olha(pg, app, w, er); B = "[...document.querySelectorAll('[role=tab],nav button,.tabs button,[data-tab],[data-aba]')].filter(b => b.offsetWidth)"
                for i in range(1, min(pg.evaluate(f"() => {B}.length"), 16)):
                    try: nome = pg.evaluate("i => { const b = " + B + "[i]; b.click(); return b.innerText.trim().split('\\n')[0].slice(0, 24); }", i)
                    except Exception: break
                    pg.wait_for_timeout(650); olha(pg, f"{app} {nome}", w, er)
            pg.context.close()
        for app in ("equipe", "fornecedor"):
            if QUAIS not in ("todas", app): continue
            pg, er = nova(w); pg.goto(f"{BASE}/{app}/", wait_until="domcontentloaded"); pg.wait_for_timeout(900); olha(pg, f"{app} entrada", w, er)
            if app == "equipe":
                pg.evaluate("t => { for (const k of ['fruvi_equipe_jwt']) localStorage.setItem(k, t); }", adm); pg.reload(wait_until="domcontentloaded"); pg.wait_for_timeout(1500)
                q = pg.evaluate("() => [...document.querySelectorAll('nav button, nav a')].filter(b => b.offsetWidth).length"); olha(pg, "equipe início", w, er)
                fin = api("GET", "/api/finance/overview?range=today", adm); pg.wait_for_selector('.heroi .valor'); tela = pg.evaluate("() => document.querySelector('.heroi .valor')?.innerText || ''"); certo = f"R$ {fin['revenue']:,.2f}".replace(",", "x").replace(".", ",").replace("x", ".")
                if tela.replace("\xa0", " ") != certo: achados.append(("número diferente do financeiro", "equipe início", w, [f"tela {tela}, financeiro {certo}"]))
                for i in range(q):
                    try: nome = pg.evaluate("i => { const b = [...document.querySelectorAll('nav button, nav a')].filter(b => b.offsetWidth)[i]; const n = b.innerText.trim() || b.getAttribute('aria-label') || i + ''; b.click(); return n.split('\\n')[0].slice(0, 24); }", i)
                    except Exception: break
                    pg.wait_for_timeout(900); olha(pg, f"equipe {nome}", w, er)
            pg.context.close()
    br.close()
resumo = {}
for k, onde, w, v in achados: resumo.setdefault(k, {}).setdefault(onde, []).append((w, v))
if OUT: os.makedirs(OUT, exist_ok=True)
json.dump(resumo, open((OUT or ".") + f"/achados-{'-'.join(map(str, WIDTHS))}-{QUAIS}.json", "w", encoding="utf8"), ensure_ascii=False, indent=1) if OUT else None
print(f"{telas} telas olhadas em {WIDTHS}")
for k, d in sorted(resumo.items(), key=lambda x: -len(x[1])): print(f"\n{k}: {len(d)} telas"); [print("   ", onde, sorted({w for w, _ in xs}), "|", " ; ".join(xs[0][1][:3])[:260]) for onde, xs in list(d.items())[:9]]
graves = [k for k in resumo if k in ("número diferente do financeiro", "rolagem lateral da página", "controle fora da tela", "texto quebrado", "foto quebrada", "foto distorcida", "erro de programa", "janela maior que a tela", "ação falhou", "não deu para olhar")]
sys.exit(1 if graves else 0)
