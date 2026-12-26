"""Onde a Fruvi entrega: sete cidades compram, o resto não fecha pedido, e o endereço leva a cidade certa até a equipe.
Uso: python -X utf8 scripts/test-cidades.py http://localhost:5191 [pasta-para-prints ou -]   (só servidor local, com Delivery__RequireCoverage=true)"""
import json, os, sys, uuid, urllib.request, urllib.error
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != "-" else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
fails, total = [], 0
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:400]}"), flush=True)
    if not ok: fails.append(n)
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.9.{uuid.uuid4().int % 250}.{uuid.uuid4().int % 250}"})
    if t: r.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return x.status, json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return e.code, json.loads(e.read() or b"{}")
CIDADES = ["Jundiaí", "Várzea Paulista", "Campo Limpo Paulista", "Vinhedo", "Louveira", "Valinhos", "Itupeva"]
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
dias = api("GET", "/api/delivery/availability")[1]["days"]
for h in dias[0]["slots"]: api("POST", "/api/delivery/slots", adm, {"id": h["id"], "label": h["label"], "capacity": 500})
def cliente():
    e = f"cid-{uuid.uuid4().hex[:8]}@exemplo.test"; return e, api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": e, "password": "Teste12345", "phone": "11999990000"})[1]["token"]
end = lambda t, rua, cidade, **k: api("POST", "/api/profile/addresses", t, {"label": "Casa", "street": rua, "neighborhood": "Centro", "isDefault": True, "placeType": "casa", **({"city": cidade} if cidade else {}), **k})
prod = next(p for p in api("GET", "/api/products")[1] if p.get("active") and p.get("price", 0) > 5); qtd = int(200 / prod["price"]) + 1
dia = dias[-1]; vaga = next(s for s in dia["slots"] if s["open"])
pede = lambda t, rua, **k: api("POST", "/api/orders", t, {"address": rua, "deliveryDate": dia["date"], "deliverySlot": vaga["id"], "paymentMethod": "none", "items": [{"productId": prod["id"], "quantity": qtd, "label": "1 un"}], **k})
for c in CIDADES:
    _, t = cliente(); s, r = end(t, "Rua Um, 10", c); s2, o = pede(t, "Rua Um, 10"); o = o.get("order", o)
    check(f"{c}: salva e compra", s == 200 and s2 in (200, 201) and str(o.get("address", "")).endswith(f"Centro · {c}"), (s, r, s2, o))
_, t = cliente()
s, r = end(t, "Rua Um, 10", "VARZEA PAULISTA"); check("aceita sem acento e guarda o nome certo", s == 200 and r.get("neighborhood") == "Centro · Várzea Paulista", r)
for c in ("Campinas", "Cabreúva", "São Paulo", "Jundiaí do Sul"):
    s, r = end(t, "Rua Dois, 20", c); check(f"{c}: não salva o endereço", s == 422 and r.get("code") == "delivery_city" and "Itupeva" in r.get("error", ""), (s, r))
_, t = cliente(); end(t, "Rua Um, 10", None); s, r = pede(t, "Rua Um, 10"); check("endereço sem cidade: pede para confirmar", s == 422 and r.get("code") == "delivery_city", (s, r))
s, r = pede(t, "Rua Solta, 5 · Centro · Campinas"); check("rua solta de fora: não fecha", s == 422, (s, r))
_, t = cliente(); end(t, "Rua Antiga, 1", None, placeType=None, neighborhood="Jundiaí · SP"); s, r = pede(t, "Rua Antiga, 1"); check("endereço da tela antiga: pede para confirmar", s == 422 and r.get("code") == "delivery_city", (s, r))
_, t = cliente(); end(t, "Rua A, 1", "Valinhos"); end(t, "Rua B, 2", "Vinhedo"); s, o = pede(t, "Rua A, 1"); o = o.get("order", o); check("dois endereços: vai a cidade do que foi escolhido", str(o.get("address", "")).endswith("Valinhos"), o)
s, o = pede(t, "Rua A, 1", lat=-22.97, lng=-46.99); check("posição do aparelho longe não barra cidade atendida", s in (200, 201), (s, o))

TAXA = {"Jundiaí": (15, 150), "Várzea Paulista": (15, 150), "Campo Limpo Paulista": (20, 150), "Louveira": (20, 150), "Itupeva": (20, 150), "Vinhedo": (30, 200), "Valinhos": (30, 200)}
em_promo = {x for c in api("GET", "/api/state/bootstrap", adm)[1]["campaigns"] for x in (c.get("productIdsCsv") or "").split(",")}
cat = [p for p in api("GET", "/api/products")[1] if p.get("active") and p.get("price", 0) > 0 and p["id"] not in em_promo]
def sacola(minimo, maximo):  # um produto só, com o total dentro da faixa
    return next((p, q) for p in cat for q in range(1, 60) if minimo <= round(p["price"] * q, 2) < maximo)
for c, (taxa, gratis) in TAXA.items():
    _, t = cliente(); end(t, "Rua Um, 10", c); L = []
    for de, ate in ((90, 149), (150, 199), (200, 260)):
        p, q = sacola(de, ate); corpo = [{"productId": p["id"], "quantity": q, "label": p["unit"]}]
        s, o = pede(t, "Rua Um, 10", items=corpo); o = o.get("order", o); s2, e = api("POST", "/api/coupons/evaluate", t, {"items": [{"productId": p["id"], "quantity": q, "variant": p["unit"]}]}); sub = o.get("subtotal", -1)
        L.append(s in (200, 201) and de <= sub < ate and o["deliveryFee"] == (0 if sub >= gratis else taxa) and abs(o["total"] - sub - o["deliveryFee"]) < .011 and e.get("deliveryFee") == o["deliveryFee"])
    check(f"{c}: taxa R$ {taxa}, grátis em R$ {gratis}, igual na prévia e no pedido", all(L), (L, o, e))
_, t = cliente(); end(t, "Rua Um, 10", "Valinhos"); p, q = sacola(90, 149); s, r = pede(t, "Rua Um, 10", items=[{"productId": p["id"], "quantity": q, "label": p["unit"]}], expectedTotal=round(p["price"] * q + 15, 2))
check("loja aberta com a taxa velha: avisa o total novo em vez de cobrar calado", s == 409 and r.get("code") == "total_changed", (s, r))

CEPS = {"13270000": ("Valinhos", "Rua das Figueiras", "Centro"), "13010000": ("Campinas", "Rua de Fora", "Centro"), "13201000": ("Jundiaí", "Rua do Rosário", "Centro"), "13220000": ("Várzea Paulista", "", "")}
with sync_playwright() as pw:
    br = pw.chromium.launch()
    def loja(email, w=390, h=844):
        cx = br.new_context(viewport={"width": w, "height": h}, locale="pt-BR", service_workers="block", geolocation={"latitude": -23.1, "longitude": -46.9}, permissions=["geolocation"]); pg = cx.new_page(); pg.erros = []; pg.on("pageerror", lambda e: pg.erros.append(str(e)[:200]))
        def cep(rota):
            c = rota.request.url.split("/ws/")[1][:8]; x = CEPS.get(c); rota.fulfill(json={"localidade": x[0], "logradouro": x[1], "bairro": x[2]} if x else {"erro": True})
        cx.route("**/viacep.com.br/**", cep); pg.pos = {"street": "Rua do Mapa", "number": "7", "neighborhood": "Centro", "city": "Louveira", "inCity": True}; cx.route("**/api/delivery/reverse", lambda r: r.fulfill(json=pg.pos))
        ok = lambda: (pg.wait_for_function("window.FruviApi && FruviApi.connected && state.products.length"), pg.wait_for_timeout(900))
        pg.goto(BASE + "/", wait_until="domcontentloaded"); ok(); pg.evaluate("e => FruviApi.login(e, 'Teste12345')", email); pg.reload(wait_until="domcontentloaded"); ok(); pg.evaluate("() => FruviCollect.setConsent(false)"); return pg
    foto = lambda pg, n: OUT and (os.makedirs(OUT, exist_ok=True), pg.screenshot(path=f"{OUT}/cidade-{n}.png"))
    tela = lambda pg: pg.evaluate("() => document.body.innerText")
    e, t = cliente(); pg = loja(e); check("lista da loja é a do servidor", pg.evaluate("() => DD_CITIES") == CIDADES)
    pg.evaluate("() => { ddOpenSetup('endereco'); }"); pg.wait_for_timeout(400)
    cep = lambda c: (pg.locator("input[autocomplete=postal-code]").locator("visible=true").first.fill(c), pg.wait_for_timeout(600))
    cep("13010000"); check("CEP de Campinas: avisa na hora", "Ainda não entregamos em Campinas" in tela(pg), tela(pg)[:300]); foto(pg, "fora")
    pg.locator("#ddcNumber").fill("9"); pg.evaluate("() => { state.setup.check = true; }"); pg.locator("#ddcCity").select_option("Jundiaí"); pg.locator("button.ddc-btn").click(); pg.wait_for_timeout(700)
    check("CEP de fora não passa nem trocando a cidade", api("GET", "/api/profile/addresses", t)[1] is not None and pg.evaluate("() => !!state.setup && !ddHasAddress()"), pg.evaluate("() => state.setup"))
    cep("13220000"); check("CEP geral de Várzea: cidade entra sozinha", pg.locator("#ddcCity").input_value() == "Várzea Paulista")
    cep("13270000"); check("CEP de Valinhos: rua e cidade entram sozinhas", pg.locator("#ddcCity").input_value() == "Valinhos" and pg.evaluate("() => state.setup.street") == "Rua das Figueiras"); pg.locator("#ddcNumber").fill("120"); check("a taxa aparece já no endereço", "Entrega R$ 30,00, grátis a partir de R$ 200,00" in tela(pg).replace("\u00a0", " ")); foto(pg, "valinhos")
    check("formulário não vaza para o lado", pg.evaluate("() => document.documentElement.scrollWidth <= innerWidth"))
    pg.evaluate("() => { ddcSet({ check: true, ref: 'Portão azul' }); }"); pg.locator("button.ddc-btn").click(); pg.wait_for_timeout(1500)
    check("salvou com a cidade", pg.evaluate("() => { const a = ddDefaultAddress(); return [a.city, a.neighborhood, a.ref]; }") == ["Valinhos", "Centro", "Portão azul"], pg.evaluate("() => state.userAddresses"))
    pg.evaluate("() => { ddGo('home'); }"); pg.wait_for_timeout(500); check("topo da loja mostra a cidade da pessoa", "Valinhos, SP" in tela(pg)); foto(pg, "home")
    check("banner de frete fala o valor de Valinhos", pg.evaluate("() => ddFreteTxt('Frete grátis acima de R$ 150')") == "Frete grátis acima de R$ 200" and pg.evaluate("() => ddFreteTxt('Caixa por R$ 150')") == "Caixa por R$ 150")
    pq = sacola(150, 199); pg.evaluate("p => { state.cart = []; const x = getProd(p.id); addCartEntry(x.id, x.unit, ddEffectivePrice(x), p.q); ddGo('sacola'); }", {"id": pq[0]["id"], "q": pq[1]}); pg.wait_for_timeout(700); x = pg.evaluate("() => { const s = getCartStats(); return [ddDeliveryFee(s), s.minOrder, s.unlocked, s.subtotal]; }")
    check("sacola de Valinhos: cobra R$ 30 e mostra quanto falta para R$ 200", x[:3] == [30, 200, False] and 150 <= x[3] < 200 and "R$ 200,00" in tela(pg).replace("\u00a0", " "), (x, tela(pg)[:300])); foto(pg, "sacola"); pg.evaluate("() => { state.cart = []; }")
    # segundo endereço: formulário completo, sem apagar o primeiro
    pg.evaluate("() => { ddGo('enderecos'); }"); pg.wait_for_timeout(400); pg.get_by_text("+ Novo").locator("visible=true").first.click(); pg.wait_for_timeout(500); check("novo endereço abre o formulário completo e vazio", pg.evaluate("() => state.setup && state.setup.street === '' && !state.setup.addrId && !state.setup.city"))
    pg.evaluate("() => ddcLocate()"); pg.wait_for_timeout(1200); check("minha localização traz a cidade", pg.evaluate("() => state.setup.city") == "Louveira", pg.evaluate("() => state.setup"))
    pg.pos = {**pg.pos, "city": "Cabreúva", "inCity": False}; pg.evaluate("() => ddcLocate()"); pg.wait_for_timeout(1200); check("localização de fora: avisa e não escolhe cidade", "Ainda não entregamos em Cabreúva" in tela(pg) and not pg.evaluate("() => state.setup.city"))
    pg.evaluate("() => ddcSet({ street: 'Rua Nova', number: '8', bairro: 'Centro', check: true })"); pg.locator("button.ddc-btn").click(); pg.wait_for_timeout(400); check("sem cidade não salva", "Escolha a cidade." in tela(pg))
    pg.locator("#ddcCity").select_option("Itupeva"); pg.locator("button.ddc-btn").click(); pg.wait_for_timeout(1500); check("os dois endereços ficam, e volta para Meus endereços", pg.evaluate("() => [state.tab, state.userAddresses.filter(a => a.city).map(a => a.city).sort().join()]") == ["enderecos", "Itupeva,Valinhos"], pg.evaluate("() => [state.tab, state.userAddresses]")); foto(pg, "enderecos")
    check("nenhum erro na página", not pg.erros, pg.erros)
    # cliente de antes, sem cidade: a loja pede só a cidade, sem perder o apto
    e, t = cliente(); end(t, "Rua Velha, 33", None, complement="Apto 12"); pg = loja(e)
    pg.evaluate("""p => { const a = state.products.find(x => x.id === p.id); for (let i = 0; i < p.q; i++) addQuickProduct(a.id); state.payMethod = 'delivery'; ddRcv().ack = true; const d = state.deliveryAvail.days ? state.deliveryAvail.days : state.deliveryAvail; const u = d[d.length - 1], dd = DELIVERY_DAYS.find(x => x.iso === u.date); state.orderDayId = dd.id; state.orderSlot = u.slots.find(s => s.open).label; placeOrder(); }""", {"id": prod["id"], "q": qtd}); pg.wait_for_timeout(900)
    x = pg.evaluate("() => state.setup && { rua: state.setup.street, n: state.setup.number, ref: state.setup.ref, passo: state.setup.step, cidade: state.setup.city }"); check("cliente antigo: abre o endereço preenchido, faltando só a cidade", x == {"rua": "Rua Velha", "n": "33", "ref": "Apto 12", "passo": 3, "cidade": ""}, x); foto(pg, "antigo")
    pg.evaluate("() => ddcSet({ check: true })"); pg.locator("#ddcCity").select_option("Vinhedo"); pg.locator("button.ddc-btn").click(); pg.wait_for_timeout(1500); a = pg.evaluate("() => state.userAddresses.filter(a => a.city).map(a => [a.street, a.ref, a.city])"); check("cliente antigo: confirmou sem duplicar o endereço", a == [["Rua Velha, 33", "Apto 12", "Vinhedo"]], a)
    check("nenhum erro na página do cliente antigo", not pg.erros, pg.erros)
    for w in (320, 360): pq = loja(e, w, 640); pq.evaluate("() => ddOpenSetup('endereco')"); pq.wait_for_timeout(400); check(f"formulário cabe em {w}px", pq.evaluate("() => { const s = document.getElementById('ddcCity').getBoundingClientRect(); return document.documentElement.scrollWidth <= innerWidth && s.width > 150 && s.right <= innerWidth; }"))
    br.close()
# mapa de quem entrega
for f, js in (("equipe/index.html", None), ("fornecedor/index.html", None)):
    with urllib.request.urlopen(f"{BASE}/{f}") as x: h = x.read().decode(); check(f"{f}: mapa conhece as sete cidades", all(f"'{c}'" in h for c in CIDADES) and ", Jundiaí SP')" not in h)
print(f"{total - len(fails)}/{total} certas" + (" · falhas: " + "; ".join(fails) if fails else "")); sys.exit(bool(fails))
