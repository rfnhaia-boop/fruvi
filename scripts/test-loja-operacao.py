"""Fase 04G: vitrines, calendário de entrega, peso vendido e o que sai para o público, tudo pela API.
Uso: python scripts/test-loja-operacao.py http://127.0.0.1:5191 [http://127.0.0.1:5192]   (a segunda é outra instância no mesmo banco)"""
import base64, json, struct, sys, uuid, zlib, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor
BASES = [u for u in sys.argv[1:] if u.startswith("http")]
if not all(b.startswith(("http://localhost", "http://127.0.0.1")) for b in BASES): sys.exit("Só em servidor local.")
fails, total, seq = [], 0, 0
def raw(m, p, t=None, b=None, base=None):
    global seq; seq += 1
    req = urllib.request.Request((base or BASES[seq % len(BASES)]) + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.8.{seq // 250 % 250}.{seq % 250 + 1}"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=60) as r: return r.status, r.read(), r.headers
    except urllib.error.HTTPError as e: return e.code, e.read(), e.headers
def api(*a, **k):
    c, x, _ = raw(*a, **k)
    return c, json.loads(x) if x[:1] in (b"{", b"[") else x[:300].decode("utf8", "ignore")
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:500]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None: api(m, p, adm, b)
def cliente(_=0): return api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"op-{uuid.uuid4().hex[:10]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
A("PUT", "/api/config", {"maxOpenCashOrders": 60})
boot = A("GET", "/api/state/bootstrap")[1]
prods = [p for p in boot["products"] if p["active"] and p["unit"] == "1 kg" and p["saleMode"] == "kg" and p["price"] > 6][:4] + [p for p in boot["products"] if p["active"] and p["unit"] == "Maço"][:2]
for p in prods: A("PATCH", f"/api/products/{p['id']}/stock", {"quantity": 4000})
dias = lambda: api("GET", "/api/delivery/availability")[1]["days"]
def pedido(tok, dia, vaga, itens=None):
    itens = itens or [(prods[0], "1 kg", 3)]
    return api("POST", "/api/orders", tok, dict(items=[dict(productId=p["id"], label=l, quantity=q) for p, l, q in itens], paymentMethod="none", customerName="Cliente Teste", address="Rua de Teste, 1", deliveryDate=dia, deliverySlot=vaga))
for s in A("GET", "/api/delivery/calendar")[1]["slots"]:
    if s["active"]: A("POST", "/api/delivery/slots?confirm=true", {**s, "capacity": 300})
tok = cliente()

print("== calendário")
D = dias(); d0, d1, d2 = D[0]["date"], D[1]["date"], D[2]["date"]
c, o1 = pedido(tok, d1, "manha"); check("pedido combinado para um dia aberto", c in (200, 201), o1)
c, x = A("PUT", "/api/delivery/calendar/days", dict(date=d1, kind="closed", name="Folga")); check("fechar o dia com pedido pede confirmação e mostra qual", c == 409 and x.get("needsConfirm") and o1["id"] in json.dumps(x), x)
check("sem confirmar, o dia continua na loja", d1 in [d["date"] for d in dias()])
c, x = A("PUT", "/api/delivery/calendar/days", dict(date=d1, kind="closed", name="Folga", confirm=True)); check("confirmando, o dia fecha", c == 200 and d1 not in [d["date"] for d in dias()], x)
v = next(o for o in api("GET", "/api/orders/mine", tok)[1] if o["id"] == o1["id"]) if api("GET", "/api/orders/mine", tok)[0] == 200 else next(o for o in A("GET", "/api/orders")[1] if o["id"] == o1["id"])
check("o pedido combinado não mudou", v["deliveryDate"] == d1 and v["deliverySlotId"] == "manha" if "deliverySlotId" in v else v["deliveryDate"] == d1, v)
check("o painel lista o pedido que ficou fora", o1["id"] in json.dumps(A("GET", "/api/delivery/calendar")[1]))
c, x = pedido(tok, d1, "manha"); check("a API recusa pedido novo no dia fechado e diz o motivo", c >= 400 and "Folga" in json.dumps(x, ensure_ascii=False), (c, x))
c, x = A("PUT", "/api/delivery/calendar/days", dict(date=d1, kind="open", confirm=True)); check("mudar com a versão velha é avisado", c == 409 and not x.get("needsConfirm"), (c, x))
c, x = A("DELETE", f"/api/delivery/calendar/days/{d1}"); check("o dia volta ao normal", c == 200 and d1 in [d["date"] for d in dias()], x)
c, x = A("PUT", "/api/delivery/calendar/days", dict(date=d2, kind="open", name="Especial", slots=[dict(id="manha", capacity=3)], confirm=True)); check("dia especial com 3 vagas", c == 200, x)
check("a loja mostra só o horário do dia especial", [s["id"] for d in dias() if d["date"] == d2 for s in d["slots"] if s["open"]] == ["manha"], dias())
toks = [cliente() for _ in range(4)]
with ThreadPoolExecutor(12) as ex: rs = list(ex.map(lambda i: pedido(toks[i % 4], d2, "manha"), range(12)))
check(f"12 pedidos juntos em {len(BASES)} servidor(es): só 3 entram", sum(r[0] in (200, 201) for r in rs) == 3, [r[0] for r in rs])
c, x = pedido(tok, d2, "almoco"); check("horário fora do dia especial é recusado", c >= 400, (c, x))
fora = next(o[1] for o in rs if o[0] in (200, 201)); c, x = A("PATCH", f"/api/orders/{fora['id']}/stage", {"stage": -3, "reason": "teste"})
if c >= 400: c, x = A("POST", f"/api/orders/{fora['id']}/cancel", {"reason": "teste"})
check("pedido recusado devolve a vaga", any(s["open"] for d in dias() if d["date"] == d2 for s in d["slots"]), (c, x))
A("DELETE", f"/api/delivery/calendar/days/{d2}?confirm=true")
cal = A("GET", "/api/delivery/calendar")[1]["calendar"]; base = dict(weekdays=cal["weekdays"], daysAhead=cal["daysAhead"], minLeadDays=cal["minLeadDays"], orderUntil=cal["orderUntil"])
c, x = A("PUT", "/api/delivery/calendar", {**base, "minLeadDays": 4, "version": cal["version"], "confirm": True}); check("antecedência de quatro dias tira o primeiro dia", c == 200 and d0 not in [d["date"] for d in dias()], (c, x))
c, x = pedido(tok, d0, "manha"); check("a API também recusa antes da antecedência", c >= 400, (c, x))
cal = A("GET", "/api/delivery/calendar")[1]["calendar"]; c, x = A("PUT", "/api/delivery/calendar", {**base, "version": cal["version"], "confirm": True}); check("volta para a regra de antes", c == 200 and d0 in [d["date"] for d in dias()], (c, x))
check("feriado aparece para decidir, sem fechar sozinho", all(h["open"] is not False for h in A("GET", "/api/delivery/calendar")[1]["holidays"][:1]), A("GET", "/api/delivery/calendar")[1]["holidays"][:2])
for m, p, b in [("GET", "/api/delivery/calendar", None), ("PUT", "/api/delivery/calendar/days", dict(date=d1, kind="closed")), ("DELETE", f"/api/delivery/calendar/days/{d1}", None), ("GET", "/api/storefront", None), ("PUT", "/api/storefront", dict(version=1)), ("GET", "/api/finance/weight", None), ("GET", "/api/finance/weight.csv", None)]:
    check(f"{m} {p.split('/2')[0]}: fechado para visitante e cliente", api(m, p, None, b)[0] == 401 and api(m, p, tok, b)[0] == 403, (api(m, p, None, b)[0], api(m, p, tok, b)[0]))

print("== vitrines")
s = A("GET", "/api/storefront")[1]; ver = (s.get("settings") or s)["version"]
ids = [p["id"] for p in prods][::-1]
c, x = A("PUT", "/api/storefront", dict(version=ver, bestMode="editorial", editorial=ids, premium=ids[:3])); check("equipe escolhe as duas vitrines", c == 200, x)
sh = api("GET", "/api/state/bootstrap")[1]["shelves"]
check("a loja mostra na ordem escolhida e não chama de mais vendidos", sh["best"]["ids"] == ids and not sh["best"]["real"] and sh["best"]["title"] != "Mais vendidos" and sh["premium"]["ids"] == ids[:3], sh)
c, x = A("PUT", "/api/storefront", dict(version=ver, bestDays=60)); check("segunda pessoa com a tela velha é avisada", c == 409, (c, x))
c, x = A("PUT", "/api/storefront", dict(version=ver + 1, premium=["nao-existe"])); check("produto que não existe é recusado", c == 400, (c, x))
A("PATCH", f"/api/products/{ids[0]}/stock", {"quantity": 0}); sh = api("GET", "/api/state/bootstrap")[1]["shelves"]; check("produto esgotado sai da vitrine", ids[0] not in sh["best"]["ids"] + sh["premium"]["ids"], sh)
A("PATCH", f"/api/products/{ids[0]}/stock", {"quantity": 4000})
def vender(i):
    c, o = pedido(toks[i % 4], d1, "almoco", [(p, "Maço" if p["unit"] == "Maço" else "1 kg", 3) for n, p in enumerate(prods) if i >= n])
    if c in (200, 201):
        for st in (1, 2, 3, 4):
            if A("PATCH", f"/api/orders/{o['id']}/stage", {"stage": st})[0] >= 400: break
    return c, o
with ThreadPoolExecutor(6) as ex: feitos = list(ex.map(vender, range(26)))
check("26 pedidos feitos para o ranking", all(c in (200, 201) for c, _ in feitos), [x for x in feitos if x[0] >= 400][:2])
c, x = A("PUT", "/api/storefront", dict(version=ver + 1, bestMode="auto", bestRank="orders", bestDays=30, bestMinOrders=20)); check("liga a ordem pelas vendas", c == 200, x)
sh = api("GET", "/api/state/bootstrap")[1]["shelves"]["best"]; pn = A("GET", "/api/storefront")[1]
check("com 26 pedidos, a vitrine vira mais vendidos, na ordem das vendas", sh["real"] and sh["title"] == "Mais vendidos" and sh["ids"][:3] == [p["id"] for p in prods[:3]], sh)
check("a loja não recebe quantas vendas foram", set(sh) == {"title", "real", "ids"}, sh)

print("== peso vendido")
c, w = A("GET", "/api/finance/weight?range=7d"); med = {t["measure"]: t for t in w["totals"]} if c == 200 else {}
print("     ", w["orders"] if c == 200 else w, {k: (t["quantity"], t["revenue"]) for k, t in med.items()})
check("quilo e maço ficam separados", c == 200 and (not w["orders"] or {"kg", "maco"} <= set(med)), w)
check("a soma dos produtos bate com o total de cada medida", all(abs(sum(p["total"]["quantity"] for p in w["products"] if p["total"]["measure"] == m) - t["quantity"]) < .001 and abs(sum(p["total"]["revenue"] for p in w["products"] if p["total"]["measure"] == m) - t["revenue"]) < .01 for m, t in med.items()), med)
check("a soma dos períodos também bate", all(abs(sum(t["revenue"] for p in w["periods"] for t in p["totals"] if t["measure"] == m) - med[m]["revenue"]) < .01 for m in med), w["periods"][:2])
c, x, h = raw("GET", "/api/finance/weight.csv?range=7d", adm); check("planilha privada, sem ficar guardada no caminho", c == 200 and "no-store" in (h.get("Cache-Control") or "") and x[:3] == b"\xef\xbb\xbf", (c, dict(h)))

print("== o que sai para o público")
proibido = ("cost", "markupPct", "supplier", "supplierId", "stockMilli", "boxCost", "marginPct", "reservedMilli", "trackStock")
for url in ("/api/state/bootstrap", "/api/products"):
    x = api("GET", url)[1]; lista = x if isinstance(x, list) else x["products"]
    check(f"{url}: estoque só tem/não tem", all(p["stock"] in (0, 1) for p in lista), {p["stock"] for p in lista})
    check(f"{url}: sem custo, fornecedor ou margem", not [k for p in lista for k in proibido if p.get(k) is not None], [k for p in lista for k in proibido if p.get(k) is not None][:5])
check("vagas do dia não aparecem", all(k not in json.dumps(api("GET", u)[1]) for u in ("/api/delivery/availability", "/api/delivery/slots") for k in ('"capacity"', '"used"', "cutoffMinutes")))
A("PATCH", f"/api/products/{prods[0]['id']}/stock", {"quantity": 5})
c, x = pedido(tok, d1, "almoco", [(prods[0], "1 kg", 6)]); check("comprar mais do que há é barrado no servidor", c == 400 and "unavailable" in x, (c, x))
c, x = pedido(tok, d1, "almoco", [(prods[0], "1 kg", 5)]); check("comprar exatamente o que há passa", c in (200, 201), (c, x))
px = lambda: b"\x89PNG\r\n\x1a\n" + b"".join(struct.pack(">I", len(d)) + k + d + struct.pack(">I", zlib.crc32(k + d)) for k, d in ((b"IHDR", struct.pack(">IIBBBBB", 40, 40, 8, 2, 0, 0, 0)), (b"IDAT", zlib.compress(b"".join(b"\0" + b"\x20\x90\x40" * 40 for _ in range(40)))), (b"IEND", b"")))
key = "foto-" + uuid.uuid4().hex[:8]
c, x = A("POST", "/api/media/upload-base64", dict(key=key, fileName="x.png", dataUrl="data:image/png;base64," + base64.b64encode(px()).decode(), group="revisao", label="teste"))
visto = lambda t=None, q="": raw("GET", f"/api/media/{key}{q}", t)
check("foto em conferência: visitante e cliente não abrem, nem a versão menor", c == 200 and [visto()[0], visto(tok)[0], visto(None, "?w=600")[0], visto(None, "?w=900")[0]] == [404] * 4, (c, x, visto()[0], visto(tok)[0]))
v = visto(adm); check("a equipe abre, sem guardar no caminho", v[0] == 200 and "no-store" in (v[2].get("Cache-Control") or ""), (v[0], dict(v[2])))
check("a foto em conferência não aparece na lista pública", key not in json.dumps(api("GET", "/api/media")[1]))
print("== produto apagado no servidor some da loja aberta")
try: from playwright.sync_api import sync_playwright
except ImportError: sync_playwright = None; print("     sem navegador de teste aqui: pulado")
if sync_playwright:
    novo = "apagar-" + uuid.uuid4().hex[:6]
    c, x = A("POST", "/api/products", dict(id=novo, name="Produto Que Sai", category=prods[0]["category"], unit="1 kg", saleMode="kg", cost=5, markupPct=80, price=9, stock=50, active=True)); check("produto criado", c in (200, 201), (c, x))
    with sync_playwright() as pw:
        br = pw.chromium.launch(); pg = br.new_page(viewport=dict(width=390, height=800)); pronto = "() => window.FruviApi && FruviApi.connected && state.products.length"
        pg.goto(BASES[0] + "/", wait_until="domcontentloaded"); pg.wait_for_function(pronto)
        try: pg.wait_for_function("i => state.products.some(p => p.id === i)", arg=novo, timeout=8000)
        except Exception: pass
        check("aparece na loja", pg.evaluate("i => state.products.some(p => p.id === i && p.active)", novo))
        c, x = A("DELETE", f"/api/products/{novo}?reason=teste"); print("     apagar:", c, str(x)[:120])
        fixo = pg.evaluate("() => state.products.length"); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function(pronto); pg.wait_for_timeout(500)
        servidor = {p["id"] for p in api("GET", "/api/products")[1]}
        loja = set(pg.evaluate("() => state.products.filter(p => p.active).map(p => p.id)"))
        check("a loja mostra só o que existe no servidor", loja <= servidor and novo not in loja, (sorted(loja - servidor)[:8], fixo)); br.close()
print(f"\n{total - len(fails)}/{total} em vitrines, calendário, peso e dados públicos"); sys.exit(bool(fails))
