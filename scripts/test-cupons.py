"""Fase 04G: cupons pela API, com pedidos ao mesmo tempo. Uso: python scripts/test-cupons.py http://localhost:5191 [http://localhost:5192]   (a segunda é outra instância no mesmo banco)"""
import json, sys, time, uuid, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
BASES = [u for u in sys.argv[1:] if u.startswith("http")]
if not all(b.startswith(("http://localhost", "http://127.0.0.1")) for b in BASES): sys.exit("Só em servidor local.")
fails, total, seq = [], 0, 0
def api(m, p, t=None, b=None, base=None):
    global seq; seq += 1
    req = urllib.request.Request((base or BASES[0]) + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.9.{seq // 250 % 250}.{seq % 250 + 1}"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=60) as r: raw, c = r.read(), r.status
    except urllib.error.HTTPError as e: raw, c = e.read(), e.code
    return c, json.loads(raw) if raw[:1] in (b"{", b"[") else raw[:200].decode("utf8", "ignore")
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:400]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None: api(m, p, adm, b)
def cliente(_=0): return api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"cp-{uuid.uuid4().hex[:10]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
A("PUT", "/api/config", {"maxOpenCashOrders": 20})
for s in api("GET", "/api/delivery/availability")[1]["days"][0]["slots"]: A("POST", "/api/delivery/slots", {"id": s["id"], "label": s["label"], "capacity": 900})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in reversed(api("GET", "/api/delivery/availability")[1]["days"]) for s in d["slots"] if s["open"])
boot = A("GET", "/api/state/bootstrap")[1]
for c in boot["campaigns"]:
    if c["active"]: A("PATCH", f"/api/campaigns/{c['id']}/toggle")
prods = [p for p in boot["products"] if p["active"] and p["unit"] == "1 kg" and p["saleMode"] == "kg" and p["price"] > 6]
p1 = prods[0]; p2 = next(p for p in prods if p["category"] != p1["category"])
for p in (p1, p2): A("PATCH", f"/api/products/{p['id']}/stock", {"quantity": 5000})
VAZIO = dict(maxUses=None, maxPerCustomer=None, maxPerPeriod=None, period="", maxDiscount=None, startsAt="", endsAt="", categories=[], productIds=[], excludedIds=[], excludePromo=False, excludeBulk=False, returnRule="")
def cupom(code, tipo="fixed", valor=2, regras=None, **k):
    b = dict(code=code, type=tipo, value=valor, minOrder=0, description="teste", conditions="", expires="", reason="campanha", confirmNoMinimum=True, **k)
    if regras is not None: b["rules"] = {**VAZIO, **regras}
    return A("POST", "/api/coupons", b)
def pedido(tok, code, itens=None, base=None, key=None):
    itens = itens or [(p1, "1 kg", 3)]
    return api("POST", "/api/orders", tok, dict(items=[dict(productId=p["id"], label=l, quantity=q) for p, l, q in itens], paymentMethod="none", customerName="Cliente Teste", couponCode=code, address="Rua de Teste, 1", requestKey=key, **vaga), base)
uso = lambda code: next(u for u in A("GET", "/api/coupons/usage")[1] if u["code"] == code)
tag = uuid.uuid4().hex[:5].upper()

print("== muitos ao mesmo tempo")
c, x = cupom("LIM" + tag, regras=dict(maxUses=5)); check("cria cupom com 5 usos", c == 200 and x["maxUses"] == 5, x)
with ThreadPoolExecutor(12) as ex:
    toks = list(ex.map(cliente, range(24)))
    rs = list(ex.map(lambda i: pedido(toks[i], "LIM" + tag, base=BASES[i % len(BASES)]), range(24)))
com = [r for r in rs if r[0] in (200, 201) and r[1].get("couponDiscount")]
check(f"24 pessoas juntas em {len(BASES)} servidor(es): só 5 levam o desconto", len(com) == 5, [(r[0], r[1].get("couponDiscount") if isinstance(r[1], dict) else r[1]) for r in rs])
u = uso("LIM" + tag); check("contagem: 5 reservados, 0 restam", u["reserved"] == 5 and u["remaining"] == 0, u)
c, x = api("POST", "/api/coupons/evaluate", toks[0], dict(items=[dict(productId=p1["id"], quantity=3, unitPrice=p1["price"], variant="1 kg")], couponCode="LIM" + tag))
check("a sacola avisa que acabou", x.get("couponMessage") == "Este cupom já foi todo usado." and not x.get("couponDiscount"), x)
check("cupom esgotado some da carteira", not any(k["code"] == "LIM" + tag for k in api("GET", "/api/state/bootstrap", toks[0])[1]["coupons"]))
o = com[0][1]; c, x = A("PATCH", f"/api/orders/{o['id']}/stage", {"stage": -3, "reason": "teste"})
if c >= 400: c, x = A("POST", f"/api/orders/{o['id']}/cancel", {"reason": "teste"})
u = uso("LIM" + tag); check("pedido recusado devolve uma vaga", u["remaining"] == 1 and u["released"] == 1, (c, x, u))
um = cliente(); cupom("UMA" + tag, regras=dict(maxPerCustomer=1))
with ThreadPoolExecutor(8) as ex: rs = list(ex.map(lambda i: pedido(um, "UMA" + tag, base=BASES[i % len(BASES)]), range(8)))
check("a mesma pessoa em 8 abas usa uma vez só", sum(bool(r[1].get("couponDiscount")) for r in rs if isinstance(r[1], dict)) == 1, [r[0] for r in rs])
k = uuid.uuid4().hex; dois = cliente(); cupom("REP" + tag, regras=dict(maxUses=10))
with ThreadPoolExecutor(6) as ex: rs = list(ex.map(lambda i: pedido(dois, "REP" + tag, base=BASES[i % len(BASES)], key=k), range(6)))
check("o mesmo envio repetido conta um uso", uso("REP" + tag)["reserved"] == 1, (uso("REP" + tag), [r[0] for r in rs]))

print("== regras")
t = cliente(); preco = p1["price"]
def desconto(code, itens): c, x = pedido(cliente(), code, itens); return round(x.get("couponDiscount", 0), 2) if c in (200, 201) else (c, x)
cupom("CAT" + tag, "pct", 10, dict(categories=[p1["category"]])); perto = lambda a, b: isinstance(a, float | int) and abs(a - b) < .0051
check("só a categoria escolhida recebe", perto(desconto("CAT" + tag, [(p1, "1 kg", 2), (p2, "1 kg", 3)]), round(preco * 2 * .1 + 1e-9, 2)))
check("sacola sem a categoria não recebe", desconto("CAT" + tag, [(p2, "1 kg", 3)]) == 0)
cupom("FORA" + tag, "pct", 10, dict(excludedIds=[p1["id"]])); check("produto excluído fica de fora", perto(desconto("FORA" + tag, [(p1, "1 kg", 2), (p2, "1 kg", 1)]), round(p2["price"] * .1 + 1e-9, 2)))
cupom("TETO" + tag, "pct", 10, dict(maxDiscount=1.5)); check("desconto máximo em reais", desconto("TETO" + tag, [(p1, "1 kg", 9)]) == 1.5)
cupom("PESO" + tag, "pct", 10, dict(excludeBulk=True)); check("não soma com desconto por peso", desconto("PESO" + tag, [(p1, "5 kg", 1)]) == 0 and desconto("PESO" + tag, [(p1, "1 kg", 5)]) > 0)
A("POST", "/api/campaigns", dict(id="cup-camp", eyebrow="x", title="Campanha", subtitle="x", cta="x", active=True, discountPct=5, productIds=[p1["id"]]))
cupom("PROMO" + tag, "pct", 10, dict(excludePromo=True)); check("não soma com promoção", desconto("PROMO" + tag, [(p1, "1 kg", 3)]) == 0 and desconto("PROMO" + tag, [(p2, "1 kg", 3)]) > 0)
A("PATCH", "/api/campaigns/cup-camp/toggle")
agora = datetime.now(timezone.utc) - timedelta(hours=3); f = lambda d: d.strftime("%Y-%m-%dT%H:%M")
cupom("CEDO" + tag, regras=dict(startsAt=f(agora + timedelta(hours=2)))); check("antes da hora não vale", desconto("CEDO" + tag, None) == 0)
cupom("TARDE" + tag, regras=dict(startsAt=f(agora - timedelta(hours=5)), endsAt=f(agora - timedelta(hours=2)))); check("depois da hora não vale", desconto("TARDE" + tag, None) == 0)
cupom("DENTRO" + tag, regras=dict(startsAt=f(agora - timedelta(hours=5)), endsAt=f(agora + timedelta(hours=2)))); check("dentro do horário vale", desconto("DENTRO" + tag, None) == 2)
for n, r in {"limite zero": dict(maxUses=0), "fim antes do início": dict(startsAt="2026-12-24T10:00", endsAt="2026-12-24T09:00"), "produto que não existe": dict(productIds=["nao-existe"]), "incluído e excluído": dict(productIds=[p1["id"]], excludedIds=[p1["id"]]), "período sem tipo": dict(maxPerPeriod=3), "data inventada": dict(startsAt="amanhã")}.items():
    c, x = cupom("RUIM" + tag, regras=r); check("recusa " + n, c == 400, (c, x))
check("cupom recusado não foi gravado", not any(k["code"] == "RUIM" + tag for k in A("GET", "/api/coupons")[1]))

print("== edição e sigilo")
c, x = cupom("LIM" + tag, valor=3); check("tela antiga, sem as regras, não apaga o limite", x.get("maxUses") == 5 and x["value"] == 3, x)
c, x = cupom("NOVO" + tag, valor=3, origCode="LIM" + tag); check("trocar o código leva limite e contagem", c == 200 and x["maxUses"] == 5 and uso("NOVO" + tag)["remaining"] == 1, (c, x))
c, x = cupom("NOVO" + tag, valor=3, origCode="UMA" + tag); check("não troca para um código que já existe", c == 409, (c, x))
lista = api("GET", "/api/coupons", t)[1] + api("GET", "/api/state/bootstrap", t)[1]["coupons"] + api("GET", "/api/coupons")[1]
check("cliente não recebe limites nem contagem", lista and not any(k in c for c in lista for k in ("maxUses", "maxPerCustomer", "maxPerPeriod", "period", "returnRule", "createdAtUtc", "userId", "startsAtUtc")), lista[:1])
check("resumo de uso é só da equipe", api("GET", "/api/coupons/usage")[0] == 401 and api("GET", "/api/coupons/usage", t)[0] in (401, 403))
print(f"\n{total - len(fails)}/{total} em cupons"); sys.exit(1 if fails else 0)
