"""Inteligência comercial (Fase 04I) contra uma conta refeita aqui, em Python, a partir das linhas cruas do banco.
O banco é o laboratório inventado por backend/tests/Fruvi.Tests/Phase04ILab.cs: nada aqui é preço ou venda real.
Uso: python -X utf8 scripts/test-inteligencia.py URL[,URL2] ARQUIVO.db | "docker exec -i ... psql -U postgres -d t_lab" """
import csv, io, itertools, json, math, sqlite3, statistics, subprocess, sys, time, urllib.error, urllib.request, uuid
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from datetime import date, datetime, timedelta, timezone
from decimal import Decimal as D, ROUND_CEILING, ROUND_FLOOR, ROUND_HALF_UP, getcontext
getcontext().prec = 40
BASES = sys.argv[1].split(","); BASE = BASES[0]; DB = sys.argv[2]
if any(not b.startswith(("http://localhost:", "http://127.0.0.1:")) or ":5080" in b for b in BASES) or "lab" not in DB: sys.exit("Só com servidor local e banco de laboratório.")
fails, total, T0 = [], 0, time.time()
class Linha(dict):  # o servidor não manda campo vazio: aqui ele vira None
    def __missing__(self, k): return None
def api(m, p, b=None, t=None, base=None):
    req = urllib.request.Request((base or BASE) + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=90) as r: out, c = r.read(), r.status
    except urllib.error.HTTPError as e: out, c = e.read(), e.code
    return c, json.loads(out, parse_float=D, object_hook=Linha) if out[:1] in (b"{", b"[") else out
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:600]}"), flush=True)
    if not ok: fails.append(n)
def sql(table, cols, where="1=1"):
    q = f'select {",".join(chr(34)+c+chr(34) for c in cols)} from "{table}" where {where}'
    if DB.endswith(".db"):
        with sqlite3.connect(f"file:{DB}?mode=ro", uri=True) as k: rows = k.execute(q).fetchall()
    else:
        r = subprocess.run([*DB.split(), "-q", "-c", f"copy ({q}) to stdout with (format csv, null '\\N')"], capture_output=True, text=True, encoding="utf8"); assert r.returncode == 0, r.stderr
        rows = [[None if v == "\\N" else v for v in l] for l in csv.reader(io.StringIO(r.stdout))]
    return [dict(zip(cols, l)) for l in rows]
d = lambda v: None if v is None else D(str(v)); c2 = lambda v: v.quantize(D("0.01"), ROUND_HALF_UP); up = lambda v: (v * 100).to_integral_value(ROUND_CEILING) / 100
yes = lambda v: v in (1, "t", True)
adm = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
I = "/api/pricing/intelligence"
def A(m, p, b=None, base=None): return api(m, p, b, adm, base)
def ok(r): assert r[0] < 400, r; return r[1]
def quando(s):
    s = s.replace(" ", "T")[:19]; return datetime.fromisoformat(s)
hoje = (datetime.now(timezone.utc) - timedelta(hours=3)).date(); dia = lambda s: (quando(s) - timedelta(hours=3)).date()

print("== leitura crua do banco")
prod = {p["Id"]: p for p in sql("Products", ["Id", "Name", "Unit", "SaleMode", "Price", "Cost", "Active", "Supplier", "Category"])}; ativos = [i for i, p in prod.items() if yes(p["Active"])]
peds = {o["Id"]: o for o in sql("Orders", ["Id", "Stage", "Total", "DeliveryFee", "PaymentMethod", "PaymentStatus", "PaidAtUtc", "CreatedAtUtc"], "\"Id\" like 'lab-%'")}
ent = sql("OrderCostEntries", ["OrderId", "OrderLineItemId", "ProductId", "SaleMode", "CommercialUnit", "Quantity", "CostQuantity", "ExpectedUnitCost", "NetRevenue", "ListPrice", "DiscountAmount"])
refs = sql("MarketReferences", ["Id", "ProductId", "Establishment", "Classification", "Packaging", "Wholesale", "NormalPrice", "CollectedOn", "Confidence", "Active", "Unit", "Quantity"])
hist = sorted(sql("ProductCostHistory", ["Id", "ProductId", "SupplierId", "Cost", "ListPrice", "Date", "Kind"]), key=lambda h: int(h["Id"]))
pol = {"fee": D(4), "tax": D(6), "pack": D("1.20"), "log": D(5), "other": D("0.05"), "min": D(15), "floor": D(15)}
antes = {i: p["Price"] for i, p in prod.items()}
print(f"   {len(peds)} pedidos, {len(ent)} itens, {len(refs)} preços de mercado, {len(hist)} custos")
validos = {i for i, o in peds.items() if str(o["Stage"]) not in ("-3", "Recusado")}
porped = defaultdict(list)
for e in ent:
    if e["OrderId"] in validos: porped[e["OrderId"]].append(e)

def linhas(de, ate):
    """Resultado de cada item: o do pedido inteiro dividido pelo faturamento, com a sobra de centavos no maior item."""
    out = []
    for oid, es in porped.items():
        o = peds[oid]; day = dia(o["PaidAtUtc"])
        if not de <= day <= ate: continue
        es = sorted(es, key=lambda e: int(e["OrderLineItemId"])); T = d(o["Total"]); rev = sum(d(e["NetRevenue"]) for e in es)
        custos = c2(T * (1 if o["PaymentMethod"] == "pix" else 4) / 100) + c2(T * 6 / 100) + pol["pack"] + pol["log"] + c2(pol["other"] * sum(d(e["CostQuantity"]) for e in es)); divide = T - custos
        vals = [None if e["ExpectedUnitCost"] is None else c2(divide * d(e["NetRevenue"]) / rev - d(e["ExpectedUnitCost"]) * d(e["CostQuantity"])) for e in es]
        if None not in vals:
            inteiro = c2(T - custos - c2(sum(d(e["ExpectedUnitCost"]) * d(e["CostQuantity"]) for e in es))); resto = inteiro - sum(vals)
            if resto: k = max(range(len(es)), key=lambda n: d(es[n]["NetRevenue"])); vals[k] += resto
        out += [(oid, day, e, v) for e, v in zip(es, vals)]
    return out

print("== curva ABC refeita por fora: 3 períodos × 5 critérios")
def abc(valores, a=80, b=95):
    pos = sorted(((v, i) for i, v in valores.items() if v is not None and v > 0), key=lambda x: (-x[0], x[1].encode())); t = sum(v for v, _ in pos); ac = D(0); out = {}
    for v, i in pos: out[i] = "A" if ac * 100 / t < a else "B" if ac * 100 / t < b else "C"; ac += v
    return out
guard = {}
for r, n in (("7d", 7), ("30d", 30), ("90d", 90)):
    L = linhas(hoje - timedelta(n - 1), hoje); g = defaultdict(list)
    for x in L: g[x[2]["ProductId"]].append(x)
    guard[r] = (L, g)
    val = {"revenue": {i: sum(d(x[2]["NetRevenue"]) for x in l) for i, l in g.items()}, "orders": {i: D(len({x[0] for x in l})) for i, l in g.items()},
           "contribution": {i: None if any(x[3] is None for x in l) else sum(x[3] for x in l) for i, l in g.items()},
           "capital": {i: None if any(x[2]["ExpectedUnitCost"] is None for x in l) else c2(sum(d(x[2]["ExpectedUnitCost"]) * d(x[2]["CostQuantity"]) for x in l)) for i, l in g.items()}}
    for crit, v in val.items():
        got = ok(A("GET", f"{I}/abc?range={r}&criterion={crit}"))["curves"][0]["rows"]; meu = abc(v)
        dif = [(x["productId"], x["class"], meu.get(x["productId"]), x.get("value"), v.get(x["productId"])) for x in got if (x["class"] if x["class"] in "ABC" else None) != meu.get(x["productId"]) or x["productId"] in v and v[x["productId"]] is not None and d(x["value"]) != v[x["productId"]]]
        check(f"{r} {crit}: {len(meu)} produtos com valor e classe iguais", not dif and len(meu) > 20, dif[:3])
    kg = {i: sum(d(x[2]["CostQuantity"]) for x in l) for i, l in g.items() if prod[i]["SaleMode"] == "kg"}
    q = ok(A("GET", f"{I}/abc?range={r}&criterion=quantity"))["curves"]; mine = next(c for c in q if c["group"] == "kg"); meu = abc(kg)
    check(f"{r} quantidade: quilo só com quilo ({len(q)} medidas separadas)", {x["productId"]: x["class"] for x in mine["rows"]} == meu and all(d(x["value"]) == kg[x["productId"]] for x in mine["rows"]))
R90 = ok(A("GET", f"{I}/abc?range=90d&criterion=contribution")); fora = Counter(x["class"] for x in R90["curves"][0]["rows"])
check("sem custo, negativo, novo e sem venda ficam separados da curva", fora["unknown"] > 0 and fora["no_sales"] > 0 and fora["new"] > 0, fora)
um = guard["30d"][0][0][2]["ProductId"]; o1 = ok(A("GET", f"{I}/abc/orders?productId={um}&range=30d"))
check("os pedidos por trás do número batem e não trazem cliente", o1["total"] == len({x[0] for x in guard["30d"][1][um]}) and set(o1["orders"][0]) <= {"orderId", "day", "quantity", "measure", "revenue", "contribution"}, o1["orders"][0])
fin = {x["productId"]: x for x in ok(A("GET", "/api/finance/products"))}
c90 = {x["productId"]: x for x in ok(A("GET", f"{I}/abc?range=90d&criterion=contribution"))["curves"][0]["rows"]}
dif = [(i, c90[i].get("value"), fin[i]["contribution"]) for i in fin if i in c90 and c90[i].get("value") is not None and fin[i].get("contribution") is not None and d(c90[i]["value"]) != d(fin[i]["contribution"])]
check(f"a contribuição é a mesma que o Financeiro mostra ({len(fin)} produtos)", len(fin) > 50 and not dif, dif[:3])

print("== sacola")
L90 = guard["90d"][0]; cest = defaultdict(set)
for x in L90: cest[x[0]].add(x[2]["ProductId"])
n = len(cest); sozinho = Counter(i for s in cest.values() for i in s); par = Counter(p for s in cest.values() for p in itertools.combinations(sorted(s), 2))
b = ok(A("GET", f"{I}/basket?range=90d")); bad = []
for p in b["pairs"]:
    k = par[tuple(sorted((p["a"], p["b"])))]; ca, cb = sozinho[p["a"]], sozinho[p["b"]]
    esp = D(ca) * cb / n; qui = sum((o - e) ** 2 / e for o, e in ((D(k), esp), (ca - k, ca - esp), (cb - k, cb - esp), (n - ca - cb + k, n - ca - cb + esp)))
    if (p["orders"], d(p["lift"]), d(p["confidencePct"]), d(p["supportPct"])) != (k, c2(D(k) * n / (ca * cb)), c2(D(k) * 100 / ca), c2(D(k) * 100 / n)) or qui < D("6.63") or p["lift"] < D("1.1") or (p["evidence"] == "strong") != (k >= 20 and p["lift"] >= D("1.2") and qui >= D("15.137")) or ca > cb: bad.append(p)
check(f"suporte, confiança e lift de {len(b['pairs'])} pares conferem", not bad and b["orders"] == n, bad[:2])
check("o par plantado (batata com cebola) é o mais forte", b["pairs"] and b["pairs"][0]["a"].split("-")[0] in ("batata", "cebola") and b["pairs"][0]["b"].split("-")[0] in ("batata", "cebola"), b["pairs"][:1])
check("poucos pares sem querer: menos de 3% dos possíveis", len(b["pairs"]) < len(par) * 0.03, (len(b["pairs"]), len(par)))
check("avisa que não prova causa", "Não prova" in b["note"])

print("== mercado")
M = ok(A("GET", f"{I}/market")); bad = []; cont = Counter()
for r in M["rows"]:
    p = prod[r["id"]]; org = "organic" in p["Name"].lower().replace("â", "a"); band = "bandeja" in (p["Unit"] + p["Name"]).lower(); por = {}
    for m in refs:
        if m["ProductId"] != r["id"] or not yes(m["Active"]) or yes(m["Wholesale"]) or d(m["NormalPrice"]) <= 0: continue
        q = date.fromisoformat(m["CollectedOn"][:10])
        if (m["Classification"] == "organic") != org or (m["Packaging"] == "tray") != band or (hoje - q).days > 15: continue
        if m["Establishment"] not in por or (q, int(m["Id"])) > por[m["Establishment"]][:2]: por[m["Establishment"]] = (q, int(m["Id"]), d(m["NormalPrice"]))
    v = [x[2] for x in por.values()]; k = r["market"]; cont[r["reading"]["key"]] += 1
    # produto vendido em pacote de tantos quilos muda a unidade: aí só confere quem é "1 kg" ou "1 un"
    if p["Unit"] not in ("1 kg", "1 un"): continue
    if k["count"] != len(v): bad.append((r["id"], k["count"], len(v))); continue
    if not v: continue
    med = c2(D(statistics.median(v))); dif = c2((d(p["Price"]) / med - 1) * 100)
    chave = "insufficient" if len(v) < 2 else "very_below" if dif < -12 else "competitive" if dif < -3 else "aligned" if dif <= 5 else "above" if dif <= 15 else "very_above"
    if (d(k["median"]), d(k["min"]), d(k["max"]), r["reading"]["key"]) != (med, min(v), max(v), chave) or abs(d(r["reading"]["differencePct"]) - dif) > D("0.01"): bad.append((r["id"], k["median"], med, r["reading"]["key"], chave, r["reading"]["differencePct"], dif))
check(f"mediana, menor, maior e posição de {len(M['rows'])} produtos", not bad, bad[:3])
check("todas as situações aparecem, inclusive sem dados e vencida", {"very_below", "competitive", "aligned", "above", "very_above", "insufficient", "expired"} <= set(cont), cont)
check("atacado e orgânico recebem nota D e não entram", all(not i["used"] and i["grade"] == "D" for r in M["rows"] for i in r["market"]["items"] if i["establishment"].startswith("Atacado") or "orgânico" in i["productName"] and "rgânic" not in r["name"]))
check("a confiança do dado e a da recomendação são campos separados", all("dataConfidence" in r["reading"] and "commercialConfidence" in r for r in M["rows"]))
check("nunca manda subir com menos de 2 lojas nem baixar além do mínimo", all(r.get("recommended") is None or r.get("minimum") is None or r["recommended"] >= r["minimum"] for r in M["rows"]))

print("== compra: quanto podemos pagar")
sempre = [o for i, o in peds.items() if i in validos and quando(o["CreatedAtUtc"]) >= datetime.now(timezone.utc).replace(tzinfo=None) - timedelta(30)]
media = sum(d(o["Total"]) - d(o["DeliveryFee"]) for o in sempre) / len(sempre); frete = sum(d(o["DeliveryFee"]) for o in sempre) / len(sempre); pk, lg = pol["pack"] * 100 / media, max(D(0), pol["log"] - frete) * 100 / media
def sobra(v, c): return v - c - c2(v * pol["fee"] / 100) - c2(v * pol["tax"] / 100) - c2(v * pk / 100) - c2(v * lg / 100) - pol["other"]
def minimo(c):
    piso = up(c * (1 + pol["floor"] / 100)); v = max(D("0.01"), c)
    if sobra(piso, c) * 100 / piso >= pol["min"] and all(sobra(piso + k / D(100), c) * 100 / (piso + k / D(100)) >= pol["min"] for k in range(1, 8)): return piso
    v = piso
    while not all(sobra(v + k / D(100), c) * 100 / (v + k / D(100)) >= pol["min"] for k in range(0, 8)): v += D("0.01")
    return v
B = ok(A("GET", f"{I}/buying")); bad = []; H = defaultdict(list)
for h in hist:
    if h["Kind"] != "purchase": H[h["ProductId"]].append((date.fromisoformat(h["Date"][:10]), d(h["Cost"])))
for r in B["rows"]:
    k = r["reading"]; v = d(r["price"])
    if r.get("cost") is None:
        if k["key"] != "unknown": bad.append((r["id"], k["key"]))
        continue
    teto = min(((v / (1 + pol["floor"] / 100)) * 100).to_integral_value(ROUND_FLOOR) / 100, ((sobra(v, D(0)) - v * pol["min"] / 100) * 100).to_integral_value(ROUND_FLOOR) / 100)
    while minimo(teto) > v: teto -= D("0.01")
    hs = H[r["id"]]; med = sum(c * ((hs[n + 1][0] if n + 1 < len(hs) else hoje + timedelta(1)) - q).days for n, (q, c) in enumerate(hs)) / max(1, (hoje + timedelta(1) - hs[0][0]).days)
    if d(k["maxCost"]) != teto: bad.append((r["id"], "teto", k["maxCost"], teto))
    if len(hs) > 1 and abs(d(k["average"]) - med) > D("0.0001"): bad.append((r["id"], "média", k["average"], med))
    if d(k["lowest"]) != min(c for _, c in hs): bad.append((r["id"], "menor"))
    for w in (7, 15, 30, 90):
        velho = [c for q, c in hs if q <= hoje - timedelta(w)]; esp = c2((d(r["cost"]) / velho[-1] - 1) * 100) if velho else None
        if d(k["changePct"][str(w)]) != esp: bad.append((r["id"], w, k["changePct"][str(w)], esp))
check(f"teto de custo, média, menor e variação de {len(B['rows'])} produtos", not bad, bad[:3])
acima = [r for r in B["rows"] if r["reading"].get("maxCost") is not None and r.get("cost") is not None and r["cost"] > r["reading"]["maxCost"]]
check(f"custo acima do teto sempre pede negociação ({len(acima)})", acima and all(r["reading"]["key"] == "negotiate" and r["reading"]["negotiate"] == r["cost"] - r["reading"]["maxCost"] for r in acima))
check("comprar por quanto pudermos pagar deixa a venda exatamente permitida", all(minimo(d(r["reading"]["maxCost"])) <= d(r["price"]) for r in B["rows"] if r["reading"].get("maxCost")))
check("o fornecedor que subiu de propósito aparece em primeiro", B["suppliers"][0]["name"] == "Fornecedor Teste 2" and d(B["suppliers"][0]["averagePct"]) > 20, B["suppliers"][:1])
check("cotação de quem não informou a entrega não é usada", all(r["reading"].get("bestOtherSupplier") != "Fornecedor Teste 5" for r in B["rows"]))
check("nenhuma explicação de compra cita preço de supermercado", all("Mercado Teste" not in json.dumps(r["reading"], default=str) for r in B["rows"]))

print("== simulador do catálogo inteiro")
vend = defaultdict(D)
for o in sempre:
    for e in porped[o["Id"]]: vend[e["ProductId"]] += d(e["CostQuantity"])
S = ok(A("POST", f"{I}/strategies/simulate", {"scenarios": [{"name": "hoje", "mode": "current"}, {"name": "A", "mode": "surcharge", "surchargePct": 35, "protect": False}, {"name": "A com mínimo", "mode": "surcharge", "surchargePct": 35},
    {"name": "tabela +10", "mode": "current", "listChangePct": 10, "protect": False}, {"name": "desconto", "mode": "current", "discountPct": 20}, {"name": "C", "mode": "market", "marketOffsetPct": -3, "rounding": "x.99"}]}))["results"]
z = S[0]; check("cenário igual ao de hoje dá impacto zero e nenhum preço muda", z["impact"] == 0 and z["same"] == z["total"] and z["before"] == z["after"], (z["impact"], z["same"]))
def confere(res, novo, novocusto=lambda i: d(prod[i]["Cost"])):
    bad, a, b, fa, fb = [], D(0), D(0), D(0), D(0)
    for r in res["rows"]:
        i = r["id"]; v, c, c1 = d(prod[i]["Price"]), d(prod[i]["Cost"]), novocusto(i); w = novo(i)
        if w is None: continue
        if d(r["after"]) != w: bad.append((i, r["after"], w))
        if not c or not vend[i]: continue
        a += c2(c2(sobra(v, c)) * vend[i]); b += c2(c2(sobra(w, c1)) * vend[i]); fa += v * vend[i]; fb += w * vend[i]
    if (d(res["before"]["contribution"]), d(res["after"]["contribution"])) != (a, b): bad.append(("total", res["before"]["contribution"], a, res["after"]["contribution"], b))
    if fb and abs(d(res["after"]["averageMarginPct"]) - b * 100 / fb) > D("0.01"): bad.append(("margem", res["after"]["averageMarginPct"], b * 100 / fb))
    return bad
tab = {}
for h in hist: tab[h["ProductId"]] = d(h["ListPrice"])
bad = confere(S[1], lambda i: up(tab[i] * D("1.35")) if i in tab else d(prod[i]["Price"])); check("35% em todos: preço, contribuição e margem ponderada", not bad, bad[:3])
bad = confere(S[2], lambda i: max(up(tab[i] * D("1.35")), minimo(d(prod[i]["Cost"]))) if i in tab else d(prod[i]["Price"])); check("35% com proteção nunca fura o mínimo", not bad and S[2]["after"]["belowMinimum"] == 0, bad[:3] or S[2]["after"])
custo10 = lambda i: (tab[i] * D("1.1") * D("0.9")).quantize(D("0.0001"), ROUND_HALF_UP) if i in tab else d(prod[i]["Cost"])
bad = confere(S[3], lambda i: d(prod[i]["Price"]), custo10); check("tabela 10% mais cara: preço igual e contribuição cai", not bad and S[3]["impact"] < 0, bad[:3])
check("desconto de 20% para no preço mínimo", S[4]["after"]["belowMinimum"] <= S[4]["before"]["belowMinimum"] and all(r["after"] >= min(r["minimum"], r["before"]) for r in S[4]["rows"] if r["minimum"]), S[4]["after"])
check("seguir o mercado: sem mercado o preço fica o de hoje", all(r["after"] == r["before"] for r in S[5]["rows"] if r["note"].startswith("Sem mercado")) and any(r["note"].startswith("Sem mercado") for r in S[5]["rows"]))
check("a resposta diz que não é previsão e mostra a cobertura", "não é previsão" in json.dumps(ok(A("POST", f"{I}/strategies/simulate", {"scenarios": [{"name": "x"}]}))["assumptions"], ensure_ascii=False) and 0 < z["coveragePct"] <= 100)
for nome, esc in (("categoria", {"kind": "category", "value": prod[ativos[0]]["Category"]}), ("fornecedor", {"kind": "supplier", "value": "Fornecedor Teste 1"}), ("produtos", {"kind": "products", "ids": ativos[:3]}), ("margem baixa", {"kind": "margin_below", "marginBelowPct": 15}), ("caros", {"kind": "above_market"})):
    r = A("POST", f"{I}/strategies/simulate", {"scope": esc, "scenarios": [{"name": "x"}]}); check(f"filtro por {nome}", r[0] == 200 and 0 < r[1]["products"] < len(ativos), r[1] if r[0] != 200 else r[1]["products"])

print("== reação ao preço")
ph = Counter(h["ProductId"] for h in sql("PriceHistory", ["ProductId"])); alvo = [i for i, k in ph.most_common(12) if sozinho[i] > 150][:5]; vals = []
for i in alvo:
    r = ok(A("GET", f"{I}/price-response/{i}?days=90")); pts = [p for p in r["points"] if not p["special"] and p["quantityPerDay"] > 0]
    w = [float(p["days"]) for p in pts]; x = [math.log(p["price"]) for p in pts]; y = [math.log(p["quantityPerDay"]) for p in pts]; sw = sum(w) or 1; mx, my = sum(a * b for a, b in zip(w, x)) / sw, sum(a * b for a, b in zip(w, y)) / sw
    if r["observed"]["status"] == "observed":
        meu = sum(a * (b - mx) * (c - my) for a, b, c in zip(w, x, y)) / sum(a * (b - mx) ** 2 for a, b in zip(w, x)); vals.append((float(r["observed"]["elasticity"]), meu))
check(f"a medida do passado confere em {len(vals)} produtos", vals and all(abs(a - b) < 0.006 for a, b in vals), vals)
check("em média chega perto da reação plantada (−1,5)", vals and -2.6 < statistics.mean(a for a, _ in vals) < -0.6, vals)
par0 = next(i for i in ativos if ph[i] == 0 and sozinho[i] > 50); r = ok(A("GET", f"{I}/price-response/{par0}"))
check("preço que nunca mudou: diz que não dá para medir", r["observed"]["status"] == "insufficient" and r["observed"]["elasticity"] is None and r["observed"]["missing"], r["observed"])
s = next(x for x in r["steps"] if x["pct"] == -10); v = c2(d(r["price"]) * D("0.9")); c = d(r["cost"]); a0, a1 = c2(sobra(d(r["price"]), c)), c2(sobra(v, c))
check("desconto de 10%: quanto vender para empatar", d(s["changePct"]) == (c2((a0 / a1 - 1) * 100) if a0 > 0 and a1 > 0 else None), (s, a0, a1))

print("== radar e decisões")
R = ok(A("GET", f"{I}/radar")); itens = [x["item"] for x in R["open"]]
check(f"{len(itens)} oportunidades, em ordem de importância", len(itens) > 20 and [i["score"] for i in itens] == sorted((i["score"] for i in itens), reverse=True), len(itens))
check("cada uma tem diagnóstico, evidência, ação, confiança, prioridade e validade", all(i["diagnosis"] and i["evidence"] and i["actionLabel"] and i["confidence"] and i["priority"] and i["validUntil"] for i in itens))
baixo = {i for i in ativos if d(prod[i]["Cost"]) and d(prod[i]["Price"]) < minimo(d(prod[i]["Cost"]))}
check("abaixo do mínimo: exatamente os da conta de fora", {i["productId"] for i in itens if i["kind"] == "below_minimum"} == baixo, ({i["productId"] for i in itens if i["kind"] == "below_minimum"} ^ baixo))
check("quem está abaixo do mercado só aparece com 2 lojas ou mais", all(next(r for r in M["rows"] if r["id"] == i["productId"])["market"]["count"] >= 2 for i in itens if i["kind"] == "very_below"))
print("     tipos:", dict(Counter(i["kind"] for i in itens)))
x, y = itens[0], itens[1]
check("recusar sem motivo não passa", A("POST", f"{I}/radar/decide", {"key": x["key"], "fingerprint": x["fingerprint"], "action": "refuse"})[0] == 400)
check("dado velho não decide", A("POST", f"{I}/radar/decide", {"key": x["key"], "fingerprint": "outro", "action": "done"})[0] == 409)
with ThreadPoolExecutor(8) as ex: rs = list(ex.map(lambda n: A("POST", f"{I}/radar/decide", {"key": x["key"], "fingerprint": x["fingerprint"], "action": "ignore", "reason": f"teste {n}"}, BASES[n % len(BASES)])[0], range(8)))
check("8 decisões ao mesmo tempo: nenhuma quebra", set(rs) == {200}, rs)
ok(A("POST", f"{I}/radar/decide", {"key": y["key"], "fingerprint": y["fingerprint"], "action": "postpone", "days": 5}))
R2 = ok(A("GET", f"{I}/radar?all=true", base=BASES[-1])); ks = {i["item"]["key"] for i in R2["open"]}
check("a decisão some da lista em qualquer servidor e fica no histórico com autor e motivo", x["key"] not in ks and y["key"] not in ks and any(h["key"] == x["key"] and h["by"] and h["reason"].startswith("teste") for h in R2["decided"]), R2["decided"][:1])
ok(A("POST", f"{I}/radar/decide", {"key": x["key"], "fingerprint": x["fingerprint"], "action": "reopen"})); ok(A("POST", f"{I}/radar/decide", {"key": y["key"], "fingerprint": y["fingerprint"], "action": "reopen"}))
check("reabrir traz de volta", {x["key"], y["key"]} <= {i["item"]["key"] for i in ok(A("GET", f"{I}/radar"))["open"]})

print("== as 20 perguntas")
Q = ok(A("GET", f"{I}/answers")); check("são 20, sem repetir", len(Q) == 20 == len({q["id"] for q in Q}), len(Q))
check("todas dizem fonte, data, período, critério, cobertura, confiança, o que falta e permissão", all(q["source"] and q["asOfUtc"] and q["period"] and q["criteria"] and q["coverage"] and q["confidence"] and q["missing"] is not None and len(q["permissions"]) >= 2 for q in Q), [q["id"] for q in Q if not q["criteria"]])
vazias = [q["id"] for q in Q if not q["items"]]; check("com dados completos quase todas têm resposta", len(vazias) <= 2, vazias)
semhora = lambda q: json.dumps([{k: v for k, v in x.items() if k != "asOfUtc"} for x in q], default=str)
check("a mesma pergunta duas vezes dá a mesma resposta, nos dois servidores", semhora(Q) == semhora(ok(A("GET", f"{I}/answers", base=BASES[-1]))))
u = ok(A("GET", f"{I}/answers?id=quanto_descontar&productId={ativos[0]}")); check("dá para perguntar de um produto só", len(u) == 1 and len(u[0]["items"]) <= 1)
b5 = next(q for q in Q if q["id"] == "cinco_decisoes")["items"]; check("as cinco decisões são as cinco primeiras do radar", [z["key"] for z in b5] == [i["key"] for i in itens[:5]])

print("== permissões, entradas ruins e segurança")
pessoas = {}
for papel in ("commercial", "finance", "operation", "support"):
    mail = f"{papel}-{uuid.uuid4().hex[:8]}@exemplo.test"; reg = ok(api("POST", "/api/auth/register", {"name": papel, "email": mail, "password": "Teste12345", "phone": "11999990000"}))
    ok(api("POST", "/api/team/request", {"name": papel, "email": mail, "password": "Teste12345"})); uid = reg["user"]["id"]
    ok(A("POST", f"/api/team/requests/{uid}", {"approve": True})); r = A("PUT", f"/api/staff/members/{uid}", {"role": papel, "active": True, "reason": "teste"})
    pessoas[papel] = (r[0], ok(api("POST", "/api/auth/login", {"email": mail, "password": "Teste12345"}))["token"])
cli = ok(api("POST", "/api/auth/register", {"name": "Cliente Teste", "email": f"c-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Senha-Teste-123", "phone": "11999990000"}))["token"]
rotas = ["market", "buying", "abc", "basket", "strategies", "radar", "answers", "strategies/presets", "settings", f"price-response/{ativos[0]}", f"abc/orders?productId={ativos[0]}"]
check("cliente e visitante não entram em nenhuma rota", all(api("GET", f"{I}/{r}", None, t)[0] in (401, 403) for r in rotas for t in (cli, None)))
check("operação e suporte não entram em nenhuma rota", all(api("GET", f"{I}/{r}", None, pessoas[p][1])[0] == 403 for r in rotas for p in ("operation", "support")), pessoas)
cod = {p: {r.split("?")[0].split("/")[0] + ("/p" if "presets" in r else "/o" if "orders" in r else ""): api("GET", f"{I}/{r}", None, pessoas[p][1])[0] for r in rotas} for p in ("commercial", "finance")}
check("comercial vê mercado e compra, mas não o faturamento", cod["commercial"]["market"] == cod["commercial"]["buying"] == 200 and cod["commercial"]["abc"] == cod["commercial"]["basket"] == cod["commercial"]["radar"] == 403, cod)
qc = api("GET", f"{I}/answers", None, pessoas["commercial"][1])[1]; neg = [q for q in qc if q["status"] == "denied"]
check("nas perguntas, o que a pessoa não pode ver volta vazio e marcado", neg and all(not q["items"] for q in neg) and any(q["status"] != "denied" for q in qc), len(neg))
check("financeiro vê, mas não decide no radar nem muda as faixas", cod["finance"]["radar"] == 200 and api("POST", f"{I}/radar/decide", {"key": x["key"], "fingerprint": x["fingerprint"], "action": "done"}, pessoas["finance"][1])[0] == 403 and api("PATCH", f"{I}/settings", {"version": 1}, pessoas["finance"][1])[0] == 403)
ruins = [("GET", "abc?range=ontem2", None), ("GET", "abc?criterion=x", None), ("GET", "abc?range=custom&from=2026-02-01&to=2026-01-01", None), ("GET", "answers?id=nada", None), ("GET", "answers?discount=95", None), ("GET", "price-response/nada", None),
    ("POST", "strategies/simulate", {}), ("POST", "strategies/simulate", {"scenarios": [{"name": "x", "mode": "z"}]}), ("POST", "strategies/simulate", {"scenarios": [{"name": "x", "discountPct": 200}]}), ("POST", "strategies/simulate", {"scope": {"kind": "products"}, "scenarios": [{"name": "x"}]}),
    ("POST", "strategies/simulate", {"scenarios": [{"name": "x", "surchargeByProduct": {"a": -5}}]}), ("PATCH", "settings", {"version": 99999}), ("POST", "radar/decide", {"action": "approve"})]
r = [(m, p, A(m, f"{I}/{p}", b)[0]) for m, p, b in ruins]; check("entrada ruim é recusada com clareza, nunca erro 500", all(400 <= x[2] < 500 for x in r), [x for x in r if not 400 <= x[2] < 500])
st = ok(A("GET", f"{I}/settings")); check("faixas fora de ordem são recusadas", A("PATCH", f"{I}/settings", {"version": st["version"], "marketBands": "5,-3,1,2"})[0] == 400 and A("PATCH", f"{I}/settings", {"version": st["version"], "abcCuts": "95,80"})[0] == 400)
with ThreadPoolExecutor(6) as ex: rs = list(ex.map(lambda n: A("PATCH", f"{I}/settings", {"version": st["version"], "marketBands": "-12,-3,5,15", "abcCuts": "80,95"}, BASES[n % len(BASES)])[0], range(6)))
check("6 pessoas mudando as faixas ao mesmo tempo: só uma ganha", sorted(rs) == [200] + [409] * 5, rs)
depois = {p["Id"]: p["Price"] for p in sql("Products", ["Id", "Price"])}
check("depois de tudo, nenhum preço da loja mudou", all(d(antes[i]) == d(depois[i]) for i in antes))
pub = json.dumps(api("GET", "/api/state/bootstrap", None, cli)[1], default=str)
check("o cliente não recebe nada da inteligência", not any(k in pub for k in ("maxCost", "contribution", "Mercado Teste", "Fornecedor Teste", "radar")))
print(f"\n{total - len(fails)}/{total} na inteligência comercial, {time.time() - T0:.0f} s"); [print("  falhou:", f) for f in fails]; sys.exit(bool(fails))
