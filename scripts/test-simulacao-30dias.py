"""Fase 04F: 30 dias de empresa inventada, sempre igual (semente fixa), num banco descartável:
100 produtos, 3 fornecedores, 12 tabelas, 300 clientes, 1.000 pedidos, 10 campanhas, 20 cupons, cancelamentos, devoluções, estoque e despesas.
O livro-caixa de referência é feito aqui, sem usar nenhuma conta do sistema, e no fim é comparado com o Financeiro.
Uso: python -X utf8 scripts/test-simulacao-30dias.py URL "psql ..." [pedidos=1000]   (o comando psql serve só para voltar as datas de cada dia)"""
import datetime as dt, json, random, subprocess, sys, threading, time, urllib.error, urllib.request, collections
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal as D, ROUND_HALF_UP, ROUND_HALF_EVEN
BASE, PSQL = sys.argv[1].rstrip("/"), sys.argv[2].split(); N = int(sys.argv[3]) if len(sys.argv) > 3 else 1000
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
R = random.Random(20261222); fails, total = [], 0; T0 = time.time(); hoje = dt.date.today()
c2 = lambda v: D(str(v)).quantize(D("0.01"), ROUND_HALF_UP)
def api(m, p, t=None, b=None, ip="10.5.0.1"):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b, default=float).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": ip, **({"Authorization": "Bearer " + t} if t else {})})
    try:
        with urllib.request.urlopen(r, timeout=90) as x: raw = x.read(); return x.status, json.loads(raw, parse_float=D) if raw else {}
    except urllib.error.HTTPError as e:
        raw = e.read(); return e.code, (json.loads(raw) if raw[:1] == b"{" else raw[:200].decode("utf8", "ignore"))
def ok(x, *certos): assert x[0] in (certos or (200, 201, 204)), x; return x[1]
def check(n, certo, d=""):
    global total; total += 1; print(("ok   " if certo else "ERRO ") + n + ("" if certo else f"  → {str(d)[:600]}"), flush=True)
    if not certo: fails.append(n)
def sql(q): r = subprocess.run([*PSQL, "-Atc", q], capture_output=True, text=True, encoding="utf8"); assert r.returncode == 0, r.stderr; return r.stdout.strip()
ip = lambda: f"10.{threading.get_ident() % 200 + 20}.{random.randrange(250)}.{random.randrange(1, 250)}"
adm = ok(api("POST", "/api/auth/login", b={"email": "rafael@fruvi.com.br", "password": "fruvi123"}))["token"]; A = lambda m, p, b=None: api(m, p, adm, b, ip())
# ---------- base da empresa
for h in ok(A("GET", "/api/delivery/availability"))["days"][0]["slots"]: ok(A("POST", "/api/delivery/slots", {"id": h["id"], "label": h["label"], "capacity": 500}))
vagas = [{"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in ok(A("GET", "/api/delivery/availability"))["days"] for s in d["slots"] if s["open"]]
pol = ok(A("GET", "/api/purchasing/policy")); TAX, EMB, LOG, OUT = D("4"), D("0.85"), D("3.20"), D("0.05")
ok(A("PATCH", "/api/purchasing/policy", {"version": pol["version"], "pixFeePct": 0.99, "cardFeePct": 4.98, "cashFeePct": 0, "taxPct": TAX, "packagingPerOrder": EMB, "logisticsPerOrder": LOG, "otherCostPerUnit": OUT, "operatingDaysPerMonth": 26}))
for i in range(100 - len(ok(A("GET", "/api/products")))): ok(A("POST", "/api/products", {"id": f"sim-{i}", "name": f"Produto Simulado {'ABCDEFGHIJ'[i]}", "category": "frutas", "unit": "1 kg" if i % 2 else "1 un", "saleMode": "kg" if i % 2 else "un", "cost": 4 + i, "markupPct": 60, "price": round((4 + i) * 1.6, 2), "stock": 24, "imgKey": f"sim-{i}", "active": True, "reason": "correcao"}))
prods = {p["id"]: p for p in ok(A("GET", "/api/products"))}; check("100 produtos cadastrados", len(prods) == 100, len(prods))
simples = [i for i, p in prods.items() if p["active"] and p["unit"] in ("1 kg", "1 un") and p["saleMode"] in ("kg", "un")]
custo = {i: D(p["cost"]) for i, p in prods.items()}; preco = {i: D(p["price"]) for i, p in prods.items()}  # o meu livro de custos e preços
forn = [ok(A("POST", "/api/purchasing/suppliers", {"name": f"Fornecedor Inventado {x}", "defaultDiscountPct": d}))["id"] for x, d in (("Um", 10), ("Dois", 5), ("Três", 0))]; desc = dict(zip(forn, (D("0.90"), D("0.95"), D("1"))))
estoque = {i: D(600) for i in simples[:12]}
for i, q in estoque.items(): ok(A("PATCH", f"/api/products/{i}/stock", {"quantity": q}))
camp = {}
for k in range(10): ids = R.sample(simples, 4); ok(A("POST", "/api/campaigns", {"id": f"sim-camp-{k}", "eyebrow": "teste", "title": f"Campanha {k}", "subtitle": "x", "cta": "ver", "active": False, "discountPct": 5 + k, "productIds": ids})); camp[f"sim-camp-{k}"] = ids
cup = {}
for k in range(20):
    pct = k % 2 == 0; v = D(5 + k // 2 if pct else 4 + k // 3); ok(A("POST", "/api/coupons", {"code": f"SIMULA{k}", "type": "pct" if pct else "fixed", "value": v, "minOrder": 40, "description": "teste", "conditions": "", "expires": (hoje + dt.timedelta(20)).isoformat(), "reason": "campanha"})); cup[f"SIMULA{k}"] = (pct, v)
def cadastra(k): return ok(api("POST", "/api/auth/register", b={"name": f"Cliente {k}", "email": f"sim-{k}-{int(T0)}@exemplo.test", "password": "Teste12345", "phone": f"119{k:08d}"}, ip=f"10.7.{k // 200}.{k % 200 + 1}"))["token"]
with ThreadPoolExecutor(8) as ex: clientes = list(ex.map(cadastra, range(300)))
print(f"base pronta em {time.time() - T0:.0f} s", flush=True)
# ---------- os 30 dias
livro, desp, dev, tabelas, trava = [], [], [], 0, threading.Lock(); vend = collections.Counter(); falhou = collections.Counter(); usados = threading.local()
colunas = collections.defaultdict(list)
for l in sql("select c.table_name||'|'||c.column_name from information_schema.columns c where c.table_schema='public' and c.data_type like 'timestamp%' and (c.table_name='Orders' or exists(select 1 from information_schema.columns o where o.table_name=c.table_name and o.column_name='OrderId'))").splitlines(): t, c = l.split("|"); colunas[t].append(c)
ocupado = collections.defaultdict(threading.Lock)
def pedido(args):
    dia, k, r = args; cli = r.randrange(300); tok = clientes[cli]; x = r.random(); met = "pix" if x < .6 else "card" if x < .85 else "none"
    itens = []
    for i in r.sample(simples, r.randint(2, 6)): itens.append((i, r.randint(1, 4)))
    with ocupado[cli]:
        corpo = {"items": [{"productId": i, "quantity": q, "label": prods[i]["unit"]} for i, q in itens], "paymentMethod": met, "customerName": f"Cliente {cli}", "requestKey": f"sim{int(T0)}{dia}x{k}", **r.choice(vagas)}
        if r.random() < .15: corpo["couponCode"] = r.choice(list(cup))
        h = ip(); code, o = api("POST", "/api/orders", tok, corpo, h)
        if code == 422 and o.get("code") == "cash_limit": corpo["paymentMethod"] = met = "pix"; code, o = api("POST", "/api/orders", tok, corpo, h)
        if code == 422 and "couponCode" in corpo: corpo.pop("couponCode"); code, o = api("POST", "/api/orders", tok, corpo, h)
        if code not in (200, 201):
            with trava: falhou[f"{code} {str(o)[:120]}"] += 1
            return
        oid = o["id"]; e = dict(id=oid, dia=dia, met=met, total=D(o["total"]), frete=D(o["deliveryFee"]), desc=D(o.get("discount") or 0), cupom=D(o.get("couponDiscount") or 0), code=corpo.get("couponCode"), itens=[(i, q, custo[i], preco[i]) for i, q in itens], linhas=o.get("lineItems") or [], pago=False, valeu=False, cancelado=False, devolvido=D(0), taxa=D(0), recebido=D(0))
        fim = r.random()
        if met != "none":
            if fim < .03: api("POST", f"/api/orders/{oid}/pay", tok, {"method": met}, h); e["nunca"] = True  # o cliente desistiu de pagar
            else: ok(api("POST", f"/api/orders/{oid}/pay", tok, {"method": met}, h)); ok(A("POST", "/api/payments/dev/simulate", {"orderId": oid, "status": "approved"})); e["pago"] = e["valeu"] = True; e["recebido"] = e["total"]; e["taxa"] = (e["total"] * D("0.0099" if met == "pix" else "0.0498")).quantize(D("0.01"), ROUND_HALF_EVEN)
        if not e.get("nunca"):
            if fim > .95: ok(A("POST", f"/api/orders/{oid}/cancel" if met != "none" else f"/api/orders/{oid}/reject", {"reason": "teste de cancelamento"})) if met != "none" else ok(A("POST", f"/api/orders/{oid}/reject", {"reason": "teste de recusa"})); e["cancelado"] = True; e["valeu"] = False
            else:
                ok(A("POST", f"/api/orders/{oid}/accept")); ls = next(y for y in [ok(A("GET", f"/api/finance/orders/{oid}"))])["items"]; ok(A("POST", f"/api/orders/{oid}/separation", {"pickedItemIds": [l["lineId"] for l in ls], "complete": True})); ok(A("POST", f"/api/orders/{oid}/dispatch", {"confirmEarly": True})); ok(A("POST", f"/api/orders/{oid}/deliver")); e["valeu"] = True
                if met == "none" and r.random() < .8: ok(A("POST", f"/api/finance/adjustments/cash-received?orderId={oid}")); e["recebido"] = e["total"]
            if e["cancelado"] and met != "none" and r.random() < .5: ok(A("POST", "/api/payments/dev/simulate", {"orderId": oid, "status": "refunded"})); e["estornado"] = True
        if e["valeu"] and e["recebido"] and r.random() < .05:
            v = c2(e["total"] * D(str(r.choice([.1, .25, 1])))); d = ok(A("POST", "/api/finance/returns", {"orderId": oid, "amount": v, "note": "veio amassada", "requestKey": f"dev{oid}"})); ok(A("PATCH", f"/api/finance/returns/{d['id']}", {"state": "done", "note": "devolvido"})); e["devolvido"] = v
    with trava: livro.append(e)
por_dia = [N // 30 + (1 if d < N % 30 else 0) for d in range(30)]; ligada = None
for d in range(30):
    atras = 29 - d
    if d % 5 in (0, 2) and tabelas < 12:  # chega uma tabela: 25 produtos com preço novo
        f = forn[tabelas % 3]; ids = simples[tabelas % 3::3][:25]; novos = {i: c2(custo[i] / desc[f] * D(str(round(R.uniform(.88, 1.14), 3)))) for i in ids}
        l = ok(A("POST", "/api/purchasing/lists", {"supplierId": f, "tableDate": (hoje - dt.timedelta(atras)).isoformat(), "scope": "partial", "text": "\n".join(f"{prods[i]['name']};{prods[i]['unit'].upper()};{str(v).replace('.', ',')}" for i, v in novos.items())}))
        det = ok(A("GET", f"/api/purchasing/lists/{l['id']}")); por = {x["product"]["id"]: x for x in det["rows"] if x.get("product")}; linhas = [por[i]["line"]["id"] for i in ids if i in por]
        ok(A("POST", f"/api/purchasing/lists/{l['id']}/approve", {"version": det["list"]["version"], "lineIds": linhas, "reason": "tabela da semana"})); tabelas += 1
        for i in ids:
            if i in por: custo[i] = (novos[i] * desc[f]).quantize(D("0.0001"), ROUND_HALF_UP)
        assert len(linhas) == len(ids), "linha sem ligação automática"
        for i in R.sample(ids, 5): preco[i] = c2(custo[i] * D("1.7")); ok(A("PATCH", f"/api/products/{i}", {"price": preco[i], "cost": custo[i], "markupPct": 70, "reason": "custo"}))
    if d % 3 == 0:
        if ligada: ok(A("PATCH", f"/api/campaigns/{ligada}/toggle"))
        ligada = f"sim-camp-{d // 3}"; ok(A("PATCH", f"/api/campaigns/{ligada}/toggle"))
    with ThreadPoolExecutor(8) as ex: list(ex.map(pedido, [(d, k, random.Random(d * 1000 + k)) for k in range(por_dia[d])]))
    if d % 6 == 1: q = {"description": f"Conta fixa {d}", "category": "servidor", "amount": 120 + d * 3, "competence": (hoje - dt.timedelta(atras)).strftime("%Y-%m"), "paidDate": (hoje - dt.timedelta(atras)).isoformat()}; ok(A("POST", "/api/finance/expenses", q)); desp.append(((hoje - dt.timedelta(atras)), D(q["amount"])))
    if d < 29: pass
print(f"30 dias em {time.time() - T0:.0f} s; pedidos {len(livro)}; tentativas negadas {dict(falhou)}", flush=True)
for _ in range(40):
    ok(A("POST", "/api/finance/payments/sync"))
    if int(sql("""select count(*) from "Orders" o where o."PaidAtUtc" is not null and not exists(select 1 from "PaymentFinancialRecords" r where r."OrderId"=o."Id" and r."FeeAmount" is not null)""")) == 0: break
# volta as datas: cada pedido vai para o seu dia, com tudo que é dele
sql("create table sim_dia(id text primary key, atras int)"); sql("insert into sim_dia values " + ",".join(f"('{e['id']}',{29 - e['dia']})" for e in livro))
for t, cs in colunas.items(): sql(f'''update "{t}" x set {",".join(f'"{c}"=x."{c}" - s.atras * interval \'1 day\'' for c in cs)} from sim_dia s where x."{'Id' if t == 'Orders' else 'OrderId'}"=s.id''')
# ---------- comparação
v = [e for e in livro if e["valeu"]]; de, ate = hoje - dt.timedelta(29), hoje; ov = ok(A("GET", f"/api/finance/overview?range=custom&from={de}&to={ate}")); st = ov["statement"]; val = lambda k: D(str(st[k]["value"])) if st[k]["value"] is not None else None
fat = sum(e["total"] for e in v); dv = sum(e["devolvido"] for e in v); cmv = [c2(sum(c * q for _, q, c, _ in e["itens"])) for e in v]; trib = [c2((e["total"] - e["devolvido"]) * TAX / 100) for e in v]; outros = [c2(OUT * sum(q for _, q, _, _ in e["itens"])) for e in v]; taxas = sum(e["taxa"] for e in v)
def rateio(valor, comp):  # despesa do mês dividida pelos dias do mês que caem no período
    ini = comp.replace(day=1); fim = (ini + dt.timedelta(32)).replace(day=1) - dt.timedelta(1); dias = (min(fim, ate) - max(ini, de)).days + 1; return valor * dias / fim.day
perdas = sum(e["taxa"] for e in livro if e["cancelado"]); fixas = c2(sum(rateio(x, q) for q, x in desp)); contr = fat - dv - sum(trib) - sum(cmv) - taxas - (EMB + LOG) * len(v) - sum(outros)
# cada parcela de cada pedido fecha em centavos dos dois lados: tolerância zero, menos no rateio diário das despesas do mês
dif = {}
def igual(nome, meu, dele, tol=D("0.00")):
    meu = c2(meu); dele = D(str(dele)) if dele is not None else None; dif[nome] = None if dele is None else dele - meu; check(f"{nome}: referência R$ {meu} | painel R$ {dele}", dele is not None and abs(dele - meu) <= tol, f"diferença {dif[nome]}, tolerância {tol}")
print(f"\nvendas que valem {len(v)} de {len(livro)}; canceladas {sum(e['cancelado'] for e in livro)}; sem pagar {sum(bool(e.get('nunca')) for e in livro)}; devoluções {sum(e['devolvido'] > 0 for e in v)}; tabelas {tabelas}; pix/cartão/entrega {[sum(e['met'] == m for e in v) for m in ('pix', 'card', 'none')]}")
check("quase todos os pedidos entraram", len(livro) >= N * .97, (len(livro), dict(falhou)))
check("número de vendas", ov["orders"] == len(v), (ov["orders"], len(v)))
check("o gráfico do painel soma o faturamento", sum(D(str(c["total"])) for c in ov["curve"]) == fat, sum(D(str(c["total"])) for c in ov["curve"]))
igual("faturamento", fat, ov["revenue"]); igual("ticket médio", fat / len(v), ov["averageTicket"]); igual("devoluções", dv, val("returns")); igual("custo da mercadoria (CMV)", sum(cmv), val("cogs")); igual("taxas de Pix e cartão", taxas, val("paymentFees")); igual("tributos", sum(trib), val("taxes"))
igual("embalagem", EMB * len(v), val("packaging")); igual("logística", LOG * len(v), val("logistics")); igual("outros custos", sum(outros), val("otherVariable")); igual("resultado bruto", fat - dv - sum(trib) - sum(cmv), val("grossResult")); igual("contribuição", contr, val("contribution")); igual("despesas fixas do período", fixas, val("fixedExpenses"), D("0.01")); igual("perdas em cancelados (tarifa que não volta)", perdas, val("cancelledLosses")); igual("resultado operacional", contr - perdas - fixas, val("operatingResult"), D("0.01"))
receb = sum(e["recebido"] for e in livro); volta = dv + sum(e["recebido"] for e in livro if e.get("estornado")); igual("caixa: recebido", receb, ov["cash"]["received"]); igual("caixa: devolvido", volta, ov["cash"]["returned"]); igual("caixa: despesas pagas", sum(x for _, x in desp), ov["cash"]["expensesPaid"])
igual("caixa: falta devolver", sum(e["recebido"] for e in livro if e["cancelado"] and not e.get("estornado")), ov["cash"]["toReturn"]); pend = [e for e in v if e["met"] == "none" and not e["recebido"]]; igual("dinheiro da entrega por confirmar", sum(e["total"] for e in pend), ov["cash"]["cashToConfirm"]["amount"]); check("quantos por confirmar", ov["cash"]["cashToConfirm"]["orders"] == len(pend))
identidade = [e["id"] for e in livro if e["total"] != sum(c2(D(str(l["unitPrice"])) * l["quantity"]) for l in e["linhas"]) - e["desc"] - e["cupom"] + e["frete"]] if livro[0]["linhas"] else ["sem linhas"]
check("cada total = itens − descontos + entrega", not identidade, (len(identidade), livro[0]["linhas"][:1], [(e["total"], e["desc"], e["cupom"], e["frete"], e["linhas"]) for e in livro if e["id"] in identidade][:1]))
errado = [(i, p, l["unitPrice"]) for e in livro for (i, q, _, p), l in zip(sorted(e["itens"]), sorted(e["linhas"], key=lambda l: l["productId"])) if D(str(l["unitPrice"])) > p]; check("ninguém pagou mais caro que a tabela", not errado, errado[:3])
# por dia
mal = []
for d in range(0, 30, 3):
    q = (hoje - dt.timedelta(29 - d)).isoformat(); r = ok(A("GET", f"/api/finance/overview?range=custom&from={q}&to={q}")); m = [e for e in v if e["dia"] == d]
    if r["orders"] != len(m) or D(str(r["revenue"])) != sum(e["total"] for e in m): mal.append((q, r["orders"], len(m), r["revenue"], sum(e["total"] for e in m)))
check("10 dias avulsos batem um a um", not mal, mal)
qtd, rent = collections.Counter(), collections.Counter()
for e in v:
    for i, q, _, _ in e["itens"]: qtd[i] += q
pr = {p["productId"]: p for p in ok(A("GET", "/api/finance/products"))}; pedidos_por = collections.Counter(i for e in v for i, *_ in e["itens"]); check("pedidos por produto", all(pr[i]["orders"] == n for i, n in pedidos_por.items()), [(i, n, pr[i]["orders"]) for i, n in pedidos_por.items() if pr[i]["orders"] != n][:4])
for e in v:  # contribuição de cada item: o que é do pedido inteiro dividido pelo faturamento do item
    rec = {l["productId"]: D(str(l["unitPrice"])) * l["quantity"] for l in e["linhas"]}; bruto = sum(rec.values()); comum = e["total"] - e["devolvido"] - (e["total"] - e["devolvido"]) * TAX / 100 - e["taxa"] - EMB - LOG - OUT * sum(q for _, q, _, _ in e["itens"])
    for i, q, c, _ in e["itens"]: rent[i] += comum * rec[i] / bruto - c * q
print("     mais vendidos:", [(prods[i]["name"], q) for i, q in qtd.most_common(5)]); meus = [i for i, _ in rent.most_common(10)]; dele = [p["productId"] for p in ov["topProducts"]]; print("     mais rentáveis:", [(prods[i]["name"], str(c2(rent[i]))) for i in meus[:5]])
check("os 10 mais rentáveis são os mesmos", len(set(meus) & set(dele)) >= 9, (meus, dele)); pior = max((abs(D(str(pr[i]["contribution"])) - rent[i]), i) for i in rent); check("contribuição por produto bate com a referência", pior[0] <= D("1.50"), (pior, rent[pior[1]], pr[pior[1]]["contribution"])); check("a soma dos produtos é o resultado", abs(sum(D(str(p["contribution"])) for p in pr.values()) - val("contribution")) <= D("0.02"), (sum(D(str(p["contribution"])) for p in pr.values()), val("contribution")))
agora = {p["id"]: p for p in ok(A("GET", "/api/products"))}; saiu = collections.Counter()
for e in livro:
    if e["valeu"]:
        for i, q, _, _ in e["itens"]: saiu[i] += q
# o vigia dos pagamentos pode ter cancelado os não pagos no meio do teste (as datas voltaram): o estoque deles volta
vivos = {x[0] if isinstance(x, (list, tuple)) else x for x in sql("""select "Id" from "Orders" where "ReservationStatus" = 'pending_payment'""").split()}
presos = collections.Counter(i for e in livro if e.get("nunca") and e["id"] in vivos for i, q, _, _ in e["itens"] for _ in range(q)); ruim = [(i, agora[i]["stockMilli"] / 1000, estoque[i] - saiu[i] - presos[i]) for i in estoque if D(agora[i]["stockMilli"]) / 1000 != estoque[i] - saiu[i] - presos[i]]
check("estoque final = começo − vendido − reservado", not ruim, ruim[:5]); check("custo final de cada produto", not [i for i in simples if D(str(agora[i]["cost"])) != custo[i]], [(i, agora[i]["cost"], custo[i]) for i in simples if D(str(agora[i]["cost"])) != custo[i]][:4])
check("cupom em porcentagem dá o desconto certo", not [1 for e in livro if e["code"] and cup[e["code"]][0] and e["cupom"] > c2(sum(D(str(l["unitPrice"])) * l["quantity"] for l in e["linhas"]) * cup[e["code"]][1] / 100) + D("0.01")])
print(f"\n{total - len(fails)}/{total} na simulação de 30 dias, {time.time() - T0:.0f} s"); print("divergências:", {k: str(x) for k, x in dif.items() if x}); sys.exit(1 if fails else 0)
