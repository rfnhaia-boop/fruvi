"""Da tabela do fornecedor ao preço publicado, com o catálogo inteiro (Fase 04H).
Tudo aqui é FICTÍCIO: fornecedor, tabela, taxas, lojas e preços de concorrente (domínio .example não existe). Nada é coletado na internet.
A conta é refeita aqui, em Python, e comparada com a do servidor.
Uso: python -X utf8 scripts/test-precificacao-completa.py http://localhost:5191   (servidor local, banco descartável e novo)"""
import json, re, statistics, sys, time, urllib.error, urllib.request, uuid
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from decimal import Decimal as D, ROUND_CEILING, ROUND_HALF_UP
from pesquisa_exemplo import STORES, finding
BASE = sys.argv[1].rstrip("/")
if not BASE.startswith(("http://localhost:", "http://127.0.0.1:")) or ":5080" in BASE: sys.exit("Informe um servidor local descartável.")
fails, total, T0 = [], 0, time.time()
def api(m, p, b=None, t=None, raw=None):
    req = urllib.request.Request(BASE + p, method=m, data=raw if raw is not None else json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=90) as r: out, c = r.read(), r.status
    except urllib.error.HTTPError as e: out, c = e.read(), e.code
    return c, json.loads(out) if out[:1] in (b"{", b"[") else out
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:420]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None, raw=None: api(m, p, b, adm, raw)
def ok(r):
    if r[0] >= 400: raise SystemExit(f"preparo falhou: {r}")
    return r[1]
c2 = lambda v: v.quantize(D("0.01"), ROUND_HALF_UP); d = lambda v: None if v is None else D(str(v))
central = lambda: ok(A("GET", "/api/pricing/products"))
hoje = datetime.now(timezone.utc) - timedelta(hours=3)
prods = {p["id"]: p for p in ok(A("GET", "/api/state/bootstrap"))["products"] if p["active"]}
forn = ok(A("POST", "/api/purchasing/suppliers", {"name": "Fornecedor Inventado " + uuid.uuid4().hex[:5], "defaultDiscountPct": 10}))["id"]
def tabela(precos, dia):
    l = ok(A("POST", "/api/purchasing/lists", {"supplierId": forn, "tableDate": dia.date().isoformat(), "scope": "partial", "text": "\n".join(f"{prods[i]['name']};{prods[i]['unit'].upper()};{str(v).replace('.', ',')}" for i, v in precos.items())}))
    det = ok(A("GET", f"/api/purchasing/lists/{l['id']}")); linhas = [x["line"]["id"] for x in det["rows"] if x.get("product")]
    ok(A("POST", f"/api/purchasing/lists/{l['id']}/approve", {"version": det["list"]["version"], "lineIds": linhas, "reason": "tabela de teste"})); return len(linhas)
politica = lambda **k: ok(A("PATCH", "/api/purchasing/policy", {"version": ok(A("GET", "/api/purchasing/policy"))["version"], **k}))

print("== a conta do exemplo do roteiro (tabela 100, desconto 10%, acréscimo 35%, taxa simulada 5%)")
politica(surchargeOnListPct=35, floorMarkupPct=25, pixFeePct=5, cardFeePct=5, cashFeePct=0, taxPct=0, packagingPerOrder=0, logisticsPerOrder=0, otherCostPerUnit=0, minContributionMarginPct=None)
um = next(i for i, p in prods.items() if p["unit"] == "1 kg" and p["saleMode"] == "kg")
tabela({um: D(100)}, hoje - timedelta(3)); r = next(x for x in central()["rows"] if x["id"] == um)
check("custo 90,00 e venda calculada 135,00", (d(r["cost"]), d(r["rulePrice"])) == (90, 135), (r["cost"], r["rulePrice"]))
ok(A("PATCH", f"/api/products/{um}", {"price": 135, "reason": "custo"})); r = next(x for x in central()["rows"] if x["id"] == um); s = r["current"]
check("markup 50% e margem bruta 33,33% são números diferentes", (d(s["markupPct"]), d(s["grossMarginPct"])) == (50, D("33.33")), s)
check("taxa 6,75, sobra 38,25, margem 28,33%", (d(s["fee"]), d(s["contribution"]), d(s["contributionMarginPct"])) == (D("6.75"), D("38.25"), D("28.33")), s)
check("sem taxa na entrega sobra 45,00", next(d(x["contribution"]) for x in r["payments"] if x["key"] == "none") == 45, r["payments"])
politica(cashFeePct=None); r = next(x for x in central()["rows"] if x["id"] == um)
check("taxa não informada aparece como desconhecida, não como zero", next(x for x in r["payments"] if x["key"] == "none").get("contribution") is None, r["payments"])

print("== tabela com o catálogo inteiro")
politica(pixFeePct=1, cardFeePct=5, cashFeePct=2, taxPct=6, otherCostPerUnit=0.1, minContributionMarginPct=20)
l1 = {i: max(D("0.60"), c2(d(p["cost"] or 5) / D("0.9"))) for i, p in prods.items()}; n1 = tabela(l1, hoje - timedelta(2))
# um terço subiu, um terço caiu; a cada seis produtos, um subiu forte e outro caiu forte
l2 = {i: c2(v * [D("1.12"), D("0.70"), 1, D("1.45"), D("0.93"), 1][k % 6]) for k, (i, v) in enumerate(l1.items())}; mercado_baixo = {i for k, i in enumerate(l1) if k % 6 == 1}; n2 = tabela(l2, hoje)
check(f"as duas tabelas ligaram todos os {len(prods)} produtos", n1 == n2 == len(prods), (n1, n2, len(prods)))
rows = {x["id"]: x for x in central()["rows"]}; ruins = []
def minimo(custo):
    piso = (custo / D("0.80") * 100).to_integral_value(ROUND_CEILING) / 100  # trava: 20% da venda
    sobra = lambda v: v - custo - c2(v * 5 / 100) - c2(v * 6 / 100) - D("0.10")
    v = (((custo + D("0.13")) / D("0.69")) * 100).to_integral_value(ROUND_CEILING) / 100
    while sobra(v - D("0.01")) / (v - D("0.01")) * 100 >= 20: v -= D("0.01")
    return max(piso, v)
for i, v in l2.items():
    x = rows[i]; custo = (v * D("0.9")).quantize(D("0.0001"), ROUND_HALF_UP); pr = d(x["price"])
    esperado = dict(custo=custo, tabela=v, anterior=l1[i], calculado=c2(v * D("1.35")), minimo=minimo(custo), bruta=c2((pr - custo) / pr * 100), markup=c2((pr - custo) / custo * 100),
        pix=c2(pr - custo - c2(pr * 1 / 100) - c2(pr * 6 / 100) - D("0.10")), cartao=c2(pr - custo - c2(pr * 5 / 100) - c2(pr * 6 / 100) - D("0.10")), entrega=c2(pr - custo - c2(pr * 2 / 100) - c2(pr * 6 / 100) - D("0.10")))
    pg = {y["key"]: d(y["contribution"]) for y in x["payments"]}
    veio = dict(custo=d(x["cost"]), tabela=d(x["listPrice"]), anterior=d(x.get("previousListPrice")), calculado=d(x["rulePrice"]), minimo=d(x["minimum"]["price"]), bruta=d(x["current"]["grossMarginPct"]), markup=d(x["current"]["markupPct"]), pix=pg["pix"], cartao=pg["card"], entrega=pg["none"])
    if veio != esperado: ruins.append((x["name"], {k: (str(veio[k]), str(esperado[k])) for k in veio if veio[k] != esperado[k]}))
check(f"{len(l2)} produtos com a mesma conta feita por fora (custo, calculado, mínimo, margens, sobra por pagamento)", not ruins, ruins[:3])
check("quem subiu aparece como custo subiu", all(("cost_up" in rows[i]["flags"]) == (l2[i] > l1[i]) for i in l2), "")

print("== pesquisa do catálogo inteiro, ida e volta por arquivo")
feito = ok(A("POST", "/api/research", {"model": "full", "title": "Catálogo completo (teste fictício)", "batchSize": 25}))["data"]
lotes = feito["ids"]; check(f"{feito['products']} produtos divididos em {len(lotes)} lotes", feito["products"] == len(prods) and len(lotes) == -(-len(prods) // 25), feito)
precos_antes = {i: x["price"] for i, x in prods.items() if i != um}
def lote(rid):
    ped = ok(A("POST", f"/api/research/{rid}/export", {"format": "json"})); ped = ped if isinstance(ped, dict) else json.loads(ped)
    dia = hoje.date().isoformat(); itens = []
    nomes = {p["name"]: p for p in prods.values()}
    for n, it in enumerate(ped["items"]):
        p = nomes[it["name"]]; m = re.match(r"(\d+)\s*kg", it["saleUnit"]); base = float(p["price"] if p["id"] != um else 135) / (int(m[1]) if m else 1) * (.85 if p["id"] in mercado_baixo else 1)
        f = [finding(it, st, round(base * k, 2), dia) for st, k in zip(STORES, (.96, 1.08, 1.17))]
        if n % 8 == 1: f[2].update(promoPrice=f"{base * .8:.2f}", conditionType="club", promoCondition="só para clube")
        if n % 8 == 2: f[1].update(classification="organic")
        if n % 8 == 3: f[2].update(normalPrice=f"{base * .2:.2f}")
        if n % 8 == 4: f[0].update(collectedOn=(hoje - timedelta(40)).date().isoformat())
        if n % 8 == 5: f[1].update(wholesale=True)
        if n % 25 == 24: itens.append({"itemId": it["itemId"], "status": "not_found", "reason": "nenhuma loja mostra preço", "findings": []}); continue
        itens.append({"itemId": it["itemId"], "status": "found", "findings": f})
    corpo = json.dumps({"schema": "fruvi.research.result/1", "requestId": rid, "resultId": "rs_" + uuid.uuid4().hex, "completedAt": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "origin": "exemplo fictício", "items": itens}).encode()
    ok(A("POST", f"/api/research/{rid}/result", raw=corpo)); dup = A("POST", f"/api/research/{rid}/result", raw=corpo)[1]
    for _ in range(120):
        det = ok(A("GET", "/api/research/" + rid))
        if det["request"]["status"] not in ("received", "processing"): break
        time.sleep(.25)
    return ped, det, dup
with ThreadPoolExecutor(4) as ex: saidas = list(ex.map(lote, lotes))
ida = json.dumps([x[0] for x in saidas], ensure_ascii=False).lower()
check("o arquivo de ida não leva custo, margem, fornecedor, estoque nem o preço da Fruvi", not [w for w in ("cost", "custo", "margin", "supplier", "inventado", "stock", '"price"', "minimum") if w in ida], ida[:300])
check("os lotes voltaram conferidos", all(x[1]["request"]["status"] == "review" for x in saidas), [x[1]["request"]["status"] for x in saidas]); check("mandar o mesmo arquivo de novo não repete", all(x[2]["code"] == "duplicate" for x in saidas))
limpos = {rid: [f["id"] for f in s[1]["findings"] if f["status"] == "pending" and not f["flags"]] for rid, s in zip(lotes, saidas)}; avisos = {rid: [f["id"] for f in s[1]["findings"] if f["status"] == "pending" and f["flags"]] for rid, s in zip(lotes, saidas)}
rid = lotes[0]; r = ok(A("POST", f"/api/research/{rid}/decide", {"ids": (limpos[rid] + avisos[rid])[-40:], "action": "accept"}))["data"]["results"]
check("aceitar em lote deixa de fora tudo que tem aviso", all(x["ok"] == (x["id"] in limpos[rid]) for x in r) and avisos[rid], [x for x in r if x["ok"] != (x["id"] in limpos[rid])][:4])
for rid in lotes: ok(A("POST", f"/api/research/{rid}/decide", {"ids": limpos[rid], "action": "accept"}))
rows = {x["id"]: x for x in central()["rows"]}; com = [x for x in rows.values() if x["market"]["count"]]
check(f"{len(com)} produtos com referência de mercado", len(com) >= len(prods) * .9, len(com))
fora = {f["id"]: {**f, "productId": next(i["productId"] for i in s["items"] if i["itemId"] == f["itemId"])} for _, s, _ in saidas for f in s["findings"]}; proibidos = {(f["productId"], f["establishment"], round(float(f["normalPrice"] or 0), 2)) for f in fora.values() if f.get("wholesale") or f.get("classification") == "organic" or f["collectedOn"] < (hoje - timedelta(20)).date().isoformat() or "low" in f["flags"]}
usados_todos = {(x["id"], y["establishment"], round(y["price"], 2)) for x in com for y in x["market"]["items"] if y["comparable"]}
check(f"orgânico, atacado, antigo e preço suspeito ({len(proibidos)} achados) não entram na mediana", len(proibidos) > 20 and not proibidos & usados_todos, list(proibidos & usados_todos)[:3])
clube = [(f["productId"], f["establishment"], round(float(f["promoPrice"]), 2)) for f in fora.values() if f.get("promoPrice")]; check(f"preço de clube ({len(clube)}) não vira preço normal", clube and not set(clube) & usados_todos)
erro_mediana = []
for x in com:
    usados = {}
    for y in x["market"]["items"]:
        if y["comparable"]: usados.setdefault(y["establishment"], D(str(y["pricePerUnit"])))
    m = sorted(usados.values()); med = c2((m[(len(m) - 1) // 2] + m[len(m) // 2]) / 2)
    if med != d(x["market"]["median"]): erro_mediana.append((x["name"], med, x["market"]["median"]))
check("mediana conferida por fora em todos", not erro_mediana, erro_mediana[:3])
check("aceitar pesquisa não mudou nenhum preço", {i: x["price"] for i, x in rows.items() if i in precos_antes} == precos_antes)

print("== recomendação e aprovação")
g = ok(A("POST", "/api/pricing/recommendations/refresh", {})); abertas = ok(A("GET", "/api/pricing/recommendations"))["open"]; ab = [x["item"] for x in abertas]
check(f"{g['created']} sugestões criadas, todas com motivo e nenhuma abaixo do mínimo", g["created"] == len(ab) > 3 and all(x["reason"] and x["proposedPrice"] >= x["minimumPrice"] for x in ab), g)
check("gerar de novo não repete", ok(A("POST", "/api/pricing/recommendations/refresh", {}))["created"] == 0)
check("gerar sugestão não mudou preço", {i: x["price"] for i, x in ((x["id"], x) for x in central()["rows"]) if i in precos_antes} == precos_antes)
a, b, *resto = ab; c, x = A("POST", f"/api/pricing/recommendations/{a['id']}", {"action": "approve", "price": round(a["minimumPrice"] - .5, 2)}); check("abaixo do mínimo é recusado", c == 409 and x["code"] == "below_minimum", x)
check("aprovar uma", A("POST", f"/api/pricing/recommendations/{a['id']}", {"action": "approve"})[0] == 200); check("recusar outra", A("POST", f"/api/pricing/recommendations/{b['id']}", {"action": "reject", "note": "teste"})[0] == 200)
out = ok(A("POST", "/api/pricing/recommendations/batch", {"ids": [x["id"] for x in resto], "action": "approve"}))["results"]; check(f"aprovar {len(resto)} em lote", all(x["ok"] for x in out), [x for x in out if not x["ok"]][:3])
v = central(); novo = {x["id"]: x["price"] for x in v["rows"]}; check("só os aprovados mudaram, para o valor aprovado", all(novo[x["productId"]] == x["proposedPrice"] for x in [a, *resto]) and all(novo[i] == p for i, p in precos_antes.items() if i not in {x["productId"] for x in [a, *resto]}))
check("a Central mostra a situação de cada decisão", v["approvals"][a["productId"]]["status"] == "applied" and v["approvals"][b["productId"]]["status"] == "rejected")
pub = json.dumps(ok(api("GET", "/api/state/bootstrap"))["products"]).lower(); check("a loja recebe o preço novo e nada de custo, margem, fornecedor ou concorrente", next(p for p in ok(api("GET", "/api/state/bootstrap"))["products"] if p["id"] == a["productId"])["price"] == a["proposedPrice"] and not any(f'"{w}"' in pub for w in ("cost", "markuppct", "supplier", "listprice", "market", "minimum")))
check("desfazer volta o preço", A("POST", f"/api/pricing/recommendations/{a['id']}", {"action": "revert"})[0] == 200 and next(x["price"] for x in central()["rows"] if x["id"] == a["productId"]) == a["currentPrice"])
ultimo = resto[-1]["productId"]; publicado = novo[ultimo]; tabela({ultimo: c2(l2[ultimo] * D("1.3"))}, hoje); x = next(x for x in central()["rows"] if x["id"] == ultimo)
trava = (d(x["cost"]) / D("0.80") * 100).to_integral_value(ROUND_CEILING) / 100
check("tabela nova muda o custo; o preço publicado só sobe se cair abaixo dos 20%", d(x["price"]) == max(d(publicado), trava) and d(x["cost"]) > (l2[ultimo] * D("0.9")) and x["advice"]["action"] in ("raise", "review_supplier", "keep"), (x["price"], x["cost"], x["advice"]["action"]))
t = time.time(); [central() for _ in range(5)]; media = (time.time() - t) / 5; from collections import Counter; print("     recomendações:", dict(Counter(x["advice"]["action"] for x in rows.values())), "· criadas:", dict(Counter(x["action"] for x in ab)))
print(f"     Central com {len(prods)} produtos: {media * 1000:.0f} ms; simulação inteira em {time.time() - T0:.0f} s")
print(f"\n{total - len(fails)}/{total}" + ("" if not fails else "\nfalhou: " + "; ".join(fails))); sys.exit(bool(fails))
