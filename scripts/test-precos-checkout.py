"""Fase 04F: simulador, consulta da sacola, pedido gravado e app da equipe têm de dar o mesmo preço; e a ordem das regras de preço.
Uso: python scripts/test-precos-checkout.py http://localhost:5191 [combinações]   (só servidor local de teste)"""
import json, random, sys, time, uuid, urllib.request, urllib.error
from datetime import date, timedelta
BASE = sys.argv[1]; N = int(sys.argv[2]) if len(sys.argv) > 2 else 60
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")
fails, total, ip = [], 0, 0
def api(m, p, t=None, b=None):
    global ip; ip += 1
    req = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.{ip // 60000}.{ip // 250 % 240}.{ip % 250 + 1}"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=60) as r: raw, c = r.read(), r.status
    except urllib.error.HTTPError as e: raw, c = e.read(), e.code
    return c, json.loads(raw) if raw[:1] in (b"{", b"[") else raw[:200].decode("utf8", "ignore")
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:500]}"))
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None: api(m, p, adm, b)
cliente = lambda: api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"px-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
def politica(**k):
    v = A("GET", "/api/purchasing/policy")[1]["version"]; return A("PATCH", "/api/purchasing/policy", {"version": v, **k})
politica(pixFeePct=1, cardFeePct=5, cashFeePct=0, taxPct=4, packagingPerOrder=1, logisticsPerOrder=6, otherCostPerUnit=0.1, minContributionMarginPct=10)
def trava(on):
    v = A("GET", "/api/pricing/settings")[1]; v = v.get("version") or v.get("policyVersion"); return A("PATCH", "/api/pricing/settings", {"version": v, "enforceContributionFloor": on})
dias = api("GET", "/api/delivery/availability")[1]["days"]
for s in dias[0]["slots"]: A("POST", "/api/delivery/slots", {"id": s["id"], "label": s["label"], "capacity": 500})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in reversed(dias) for s in d["slots"] if s["open"])
boot = A("GET", "/api/state/bootstrap")[1]; ativos = [p for p in boot["products"] if p.get("active") and p.get("cost", 0) > 0]
for c in boot["campaigns"]:
    if c["active"]: A("PATCH", f"/api/campaigns/{c['id']}/toggle")
r = random.Random(4)
camp = r.sample(ativos, 25)
A("POST", "/api/campaigns", dict(id="aud-camp", eyebrow="x", title="Campanha teste", subtitle="x", cta="x", active=True, discountPct=12, productIds=[p["id"] for p in camp]))
cup = {"AUDPCT": ("pct", 10, 0), "AUDFIX": ("fixed", 15, 0), "AUDMIN": ("pct", 8, 120), "AUDFRETE": ("shipping", 0, 0)}
for k, (t, v, m) in cup.items():
    c, x = A("POST", "/api/coupons", dict(code=k, type=t, value=v, minOrder=m, description="teste", conditions="", expires="", reason="campanha", confirmNoMinimum=True))
    if c >= 400: check("cria cupom " + k, False, x)
def rotulos(p):
    if p.get("saleMode", "kg") != "kg": return [p["unit"]]
    if p.get("minPortionG") and p["unit"] == "1 kg": return [f"{g}g" for g in (100, 200, 300, 500) if g >= p["minPortionG"]] + ["1 kg", "2 kg", "5 kg"]
    return {"1 kg": ["500g", "1 kg", "2 kg", "3 kg", "5 kg", "10 kg", "15 kg"], "2 kg": ["1 kg", "2 kg", "4 kg"]}.get(p["unit"], [p["unit"]])
perto = lambda a, b: a is not None and b is not None and abs(a - b) < .0051
for ligada in (False, True):
    c, x = trava(ligada); check(f"trava de margem {'ligada' if ligada else 'desligada'} é gravada", c == 200, x)
    difs = {"simulador × pedido (mercadoria)": [], "simulador × pedido (frete)": [], "consulta da sacola × pedido": [], "soma das linhas × total do pedido": []}; menores = 0; feitos = 0; recusados = []
    for i in range(N):
        if i % 3 == 0: cli = cliente()
        itens = [(p, r.choice(rotulos(p)), r.randint(1, 4)) for p in r.sample(ativos, r.randint(1, 5))]; cod = r.choice([None, None, *cup])
        c, s = A("POST", "/api/pricing/promotions/simulate", {"items": [dict(productId=p["id"], label=l, quantity=q) for p, l, q in itens], "couponCode": cod, "includeOrderCosts": True})
        corpo = [dict(productId=p["id"], label=l, quantity=q) for p, l, q in itens]
        c2, o = api("POST", "/api/orders", cli, dict(items=corpo, paymentMethod="none", customerName="Cliente Teste", couponCode=cod, **vaga))
        nome = " + ".join(f"{q}×{p['id']} {l}" for p, l, q in itens) + f" [{cod}]"
        if c != 200 or c2 not in (200, 201): recusados.append((nome, c, c2, s if c != 200 else o)); continue
        feitos += 1; linhas = sum(round(i["unitPrice"] * i["quantity"], 2) for i in o["lineItems"]); bens = round(o["total"] - o["deliveryFee"], 2)
        if not perto(s["after"]["goods"], bens): difs["simulador × pedido (mercadoria)"].append((nome, s["after"]["goods"], bens))
        if not perto(s["after"]["delivery"], o["deliveryFee"]): difs["simulador × pedido (frete)"].append((nome, s["after"]["delivery"], o["deliveryFee"]))
        if not perto(linhas - (o.get("discount") or 0) - (o.get("couponDiscount") or 0) + o["deliveryFee"], o["total"]): difs["soma das linhas × total do pedido"].append((nome, linhas, o.get("discount"), o.get("couponDiscount"), o["deliveryFee"], o["total"]))
        c3, e = api("POST", "/api/algorithms/price-cart", cli, dict(items=[dict(productId=i["productId"], quantity=i["quantity"], unitPrice=i["unitPrice"], variant=i["label"]) for i in o["lineItems"]], couponCode=cod))
        if c3 == 200 and not perto(e.get("finalTotal"), o["total"]): difs["consulta da sacola × pedido"].append((nome, e, o["total"]))
    print(f"\n== trava {'ligada' if ligada else 'desligada'}: {feitos} sacolas compradas, {len(recusados)} recusadas {recusados[:2]}")
    for k, v in difs.items(): check(f"{k}: {feitos - len(v)}/{feitos} iguais", not v and feitos > N * .8, v[:4])
trava(False)

print("\n== ordem das regras")
p = next(x for x in ativos if x["unit"] == "1 kg" and x["category"]); f = A("POST", "/api/purchasing/suppliers", {"name": f"Fornecedor {uuid.uuid4().hex[:6]}", "defaultDiscountPct": 10})[1]
_, l = A("POST", "/api/purchasing/lists", {"supplierId": f["id"], "tableDate": date.today().isoformat(), "scope": "partial", "text": f"{p['name']};kg;10,00"})
d = A("GET", f"/api/purchasing/lists/{l['id']}")[1]; c, x = A("POST", f"/api/purchasing/lists/{l['id']}/approve", {"version": d["list"]["version"], "lineIds": [y["line"]["id"] for y in d["rows"]], "reason": "teste"}); check("custo do fornecedor aprovado", c == 200 and x.get("applied") == 1, x)
linha = lambda: next(y for y in A("GET", "/api/pricing/products")[1]["rows"] if y["id"] == p["id"])
hoje = date.today(); ids = {}
def regra(scope, key, pct, de=None, ate=None):
    c, x = A("POST", "/api/pricing/rules", dict(scope=scope, scopeKey=str(key), strategy="custom", surchargePct=pct, validFrom=de and de.isoformat(), validTo=ate and ate.isoformat())); return x["id"]
A("POST", "/api/campaigns", dict(id="aud-regra", eyebrow="x", title="Regra", subtitle="x", cta="x", active=True, discountPct=0, productIds=[p["id"]]))
geral = linha()["rule"]; ordem = [("category", p["category"], 21), ("supplier", f["id"], 22), ("product", p["id"], 23), ("presentation", f"{p['id']}|{p['unit']}", 24), ("campaign", "aud-regra", 25)]
check("sem regra vale a política geral", geral["scope"] in ("general", "policy", "default"), geral)
for sc, k, pct in ordem:
    ids[sc] = regra(sc, k, pct); y = linha(); check(f"{sc} vence as anteriores e o preço sai da tabela + {pct}%", y["rule"]["scope"] == sc and perto(y["rulePrice"], 10 * (1 + pct / 100)), (y["rule"], y.get("rulePrice")))
regra("campaign", "aud-regra", 90, None, hoje - timedelta(1)); check("regra vencida é ignorada", linha()["rule"]["surchargePct"] == 25, linha()["rule"])
regra("campaign", "aud-regra", 91, hoje + timedelta(2)); check("regra futura ainda não vale", linha()["rule"]["surchargePct"] == 25, linha()["rule"])
for sc, k, pct in reversed(ordem):
    A("DELETE", f"/api/pricing/rules/{ids[sc]}"); ant = {"campaign": 24, "presentation": 23, "product": 22, "supplier": 21, "category": geral["surchargePct"]}[sc]
    check(f"sem {sc} volta para a anterior", linha()["rule"]["surchargePct"] == ant, linha()["rule"])
print(f"\n{total - len(fails)}/{total} em preços"); sys.exit(1 if fails else 0)
