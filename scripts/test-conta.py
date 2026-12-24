"""Primeira página: quanto vendeu, quanto pagou e quanto ficou, pela API e pelas duas telas (app da equipe e painel).
Uso: python -X utf8 scripts/test-conta.py http://localhost:5191 [pasta-para-prints]   (só servidor local, banco descartável)"""
import json, os, re, sys, uuid, urllib.request, urllib.error
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 else None
assert re.fullmatch(r"http://(localhost|127\.0\.0\.1):(?!5080$)\d+", BASE), "somente servidor local descartável"
fails, total = [], 0
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.9.{total % 250}.7"})
    if t: r.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return {"erro": e.code, "corpo": e.read()[:300].decode("utf8", "ignore")}
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:400]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
conta = lambda r="today": api("GET", f"/api/finance/overview?range={r}", adm)["simple"]
for h in api("GET", "/api/delivery/availability")["days"][0]["slots"]: api("POST", "/api/delivery/slots", adm, {"id": h["id"], "label": h["label"], "capacity": 500})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in api("GET", "/api/delivery/availability")["days"] for s in d["slots"] if s["open"])
ps = [p for p in api("GET", "/api/products", adm) if p["active"] and p["cost"] > 0][:3]
def compra(prods):
    u = api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"ct-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Teste12345", "phone": "11900000000"})["token"]
    o = api("POST", "/api/orders", u, {"items": [{"productId": p["id"], "quantity": 3, "label": p["unit"]} for p in prods], "paymentMethod": "pix", "customerName": "Cliente Teste", "requestKey": uuid.uuid4().hex,
        "address": "Rua Exemplo, 10 - Centro, Jundiaí - SP", **vaga})
    assert "id" in o, o
    api("POST", f"/api/orders/{o['id']}/pay", u, {"method": "pix"}); r = api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "approved"}); assert "erro" not in r, r
    return o, u
q = lambda v: round(float(v), 2)
zero = conta(); inicio = zero["orders"] == 0; check("base descartável sem venda hoje: tudo zero", (zero["sold"], zero["paid"], zero["kept"], zero["orders"]) == (0, 0, 0, 0), zero)
if not inicio: sys.exit("Use um banco novo.")
a, cli = compra(ps[:2]); c1 = conta(); custo = q(sum(p["cost"] * 3 for p in ps[:2]))
check("vendeu = total do pedido", q(c1["sold"]) == q(a["total"]), (c1, a["total"])); check("pagou = custo dos produtos vendidos", q(c1["paid"]) == custo, (c1, custo))
check("ficou = vendeu menos pagou", q(c1["kept"]) == q(c1["sold"] - c1["paid"]), c1)
sem = ps[2]; r = api("PATCH", f"/api/products/{sem['id']}", adm, {"cost": 0, "reason": "correcao"})
b, _ = compra([sem]); c2 = conta()
if c2["pendingOrders"]:
    check("venda sem custo entra no vendido e fica fora da sobra", (q(c2["sold"]), q(c2["paid"]), q(c2["kept"]), c2["pendingOrders"], q(c2["pendingValue"])) == (q(a["total"] + b["total"]), custo, q(c1["kept"]), 1, q(b["total"])), c2)
else: check("venda sem custo aparece como pendente", False, (r, c2))
for p in ("7d", "month", "all"): check(f"período {p} soma as mesmas vendas", conta(p) == c2, conta(p))
check("ontem não tem venda", conta("yesterday")["orders"] == 0)
check("cliente não vê a conta", api("GET", "/api/finance/overview?range=all", cli).get("erro") == 403); check("sem entrar, não vê", api("GET", "/api/finance/overview?range=all").get("erro") == 401)
r = api("POST", f"/api/orders/{b['id']}/cancel", adm, {"reason": "teste"}); c3 = conta()
if "erro" not in r: check("pedido cancelado sai da conta", c3["orders"] == 1 and q(c3["sold"]) == q(a["total"]), c3)
else: print("aviso: cancelar pela API:", r)
brl = lambda v: f"{v:,.2f}".replace(",", "x").replace(".", ",").replace("x", ".")
with sync_playwright() as pw:
    br = pw.chromium.launch()
    def abre(url, chave, w, h):
        cx = br.new_context(viewport={"width": w, "height": h}, locale="pt-BR", service_workers="block"); pg = cx.new_page(); pg.set_default_timeout(20000); pg.erros = []; pg.on("pageerror", lambda e: pg.erros.append(str(e)))
        pg.add_init_script(f"localStorage.setItem('{chave}', '{adm}')"); pg.goto(BASE + url, wait_until="domcontentloaded"); return pg
    foto = lambda pg, n: OUT and (os.makedirs(OUT, exist_ok=True), pg.screenshot(path=f"{OUT}/{n}.png"))
    for w, h in ((390, 844), (360, 740), (1280, 900)):
        pg = abre("/equipe/", "fruvi_equipe_jwt", w, h); pg.wait_for_selector("#conta"); t = pg.locator("#conta").inner_text(); c = conta()
        check(f"app {w}: mostra os três valores", all(brl(c[k]) in t for k in ("sold", "paid", "kept")), t); foto(pg, f"app-{w}")
        pg.locator("[data-conta=all]").click(); pg.wait_for_function("document.querySelector('[data-conta=all]').classList.contains('on') && conta"); pg.wait_for_timeout(500)
        check(f"app {w}: período fica marcado", pg.locator("[data-conta=all].on").count() == 1); m = pg.evaluate("[document.documentElement.scrollWidth <= innerWidth, Math.min(...[...document.querySelectorAll('[data-conta]')].map(b => b.offsetHeight))]")
        check(f"app {w}: sem rolar de lado e botões grandes", m[0] and m[1] >= 44, m); check(f"app {w}: sem erro na página", not pg.erros, pg.erros); pg.close()
    for w, h in ((1366, 860), (390, 844)):
        pg = abre("/painel", "_", w, h); pg.wait_for_function("window.FruviApi && FruviApi.login"); pg.evaluate("() => FruviApi.login('rafael@fruvi.com.br', 'fruvi123')"); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("document.querySelector('#osContaCard')?.innerText.includes('R$')"); t = pg.locator("#osContaCard").inner_text(); c = conta()
        check(f"painel {w}: mostra os três valores", all(brl(c[k]) in t for k in ("sold", "paid", "kept")), t); foto(pg, f"painel-{w}")
        pg.locator("#osContaCard button", has_text="Tudo").click(); pg.wait_for_function("document.querySelector('#osContaCard')?.innerText.includes('R$')")
        check(f"painel {w}: período fica marcado", pg.locator("#osContaCard .active").inner_text() == "Tudo"); check(f"painel {w}: sem erro na página", not pg.erros, pg.erros); pg.close()
    br.close()
print(f"\n{total - len(fails)}/{total}"); sys.exit(1 if fails else 0)
