"""Fase 04H pela API: venda sob demanda, disponibilidade, demanda do dia, listas, faltas, trocas e Pix atrasado.
Uso: python scripts/test-sob-demanda.py http://localhost:5191 [http://localhost:5192]   (a segunda é outra instância no mesmo banco)"""
import json, sys, uuid, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
BASES = [u for u in sys.argv[1:] if u.startswith("http")]
if not BASES or not all(b.startswith(("http://localhost", "http://127.0.0.1")) for b in BASES) or any(":5080" in b for b in BASES): sys.exit("Informe um servidor local descartável.")
fails, total, seq = [], 0, 0
def api(m, p, t=None, b=None, base=None):
    global seq; seq += 1
    req = urllib.request.Request((base or BASES[0]) + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.{10 + seq // 60000}.{seq // 250 % 250}.{seq % 250 + 1}"})
    if t: req.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(req, timeout=60) as r: raw, c = r.read(), r.status
    except urllib.error.HTTPError as e: raw, c = e.read(), e.code
    return c, json.loads(raw) if raw[:1] in (b"{", b"[") else raw.decode("utf-8-sig", "ignore")
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:420]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None, base=None: api(m, p, adm, b, base)
def ok(r):
    if r[0] >= 400: raise SystemExit(f"preparo falhou: {r}")
    return r[1]
def cliente(_=0): return ok(api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"sd-{uuid.uuid4().hex[:10]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"}))["token"]
tag = uuid.uuid4().hex[:5].upper(); em = lambda i: BASES[i % len(BASES)]
ok(A("PUT", "/api/config", {"maxOpenCashOrders": 20}))
dias = api("GET", "/api/delivery/availability")[1]["days"]
for s in dias[0]["slots"]: A("POST", "/api/delivery/slots", {"id": s["id"], "label": s["label"], "capacity": 900})
abertos = [{"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in api("GET", "/api/delivery/availability")[1]["days"] for s in d["slots"] if s["open"]]
vaga = abertos[-1]; dia = vaga["deliveryDate"]; outro = next(v for v in abertos if v["deliveryDate"] != dia)
prods = ok(A("GET", "/api/state/bootstrap"))["products"]
kg = [p for p in prods if p["active"] and p["unit"] == "1 kg" and p["saleMode"] == "kg" and p["price"] > 6 and p["cost"] > 0][:6]
un = [p for p in prods if p["active"] and p["saleMode"] == "un" and p["price"] > 3 and p["cost"] > 0][:4]
A1, B1, C1, D1, E1, F1 = kg; U1, U2, U3, U4 = un
ids = lambda *ps: [p["id"] for p in ps]
def corpo(itens, v=None, metodo="none", **k): return dict(items=[dict(productId=p["id"], label=l, quantity=q) for p, l, q in itens], paymentMethod=metodo, customerName="Cliente Teste", address="Rua de Teste, 1", **{**(v or vaga), **k})
def pedido(t, itens, v=None, metodo="none", base=None, **k): return api("POST", "/api/orders", t, corpo(itens, v, metodo, **k), base)
def pago(t, itens, v=None):
    o = ok(pedido(t, itens, v, "pix")); ok(api("POST", f"/api/orders/{o['id']}/pay", t, {"method": "pix"})); banco(o, "approved"); return o
def banco(o, s): return ok(A("POST", "/api/payments/dev/simulate", {"orderId": o["id"], "status": s}))
def aviso(ps, estado, qtd=None, ate=None): return A("POST", "/api/supply/products/availability", {"ids": ids(*ps), "state": estado, "quantity": qtd, "untilUtc": ate, "reason": "teste"})
painel = lambda: {p["id"]: p for p in ok(A("GET", "/api/supply"))["products"]}
loja = lambda t=None: {p["id"]: p for p in ok(api("GET", "/api/state/bootstrap", t))["products"]}
def demanda(d=dia, base=None): return ok(A("GET", f"/api/demand?day={d}", None, base))
grupo = lambda p, m=None, d=dia: next((g for g in demanda(d)["groups"] if g["productId"] == p["id"] and (m is None or g["measure"] == m)), None)
milli = lambda p: next(x for x in ok(A("GET", "/api/state/bootstrap"))["products"] if x["id"] == p["id"])["stockMilli"]
t = cliente()

print("== estoque próprio, híbrido e sob demanda")
for p in kg[:4]: ok(A("PATCH", f"/api/products/{p['id']}/stock", {"quantity": 0}))
check("estoque próprio: contagem zerada não vende", pedido(t, [(A1, "1 kg", 1)])[0] >= 400)
check("modo híbrido ainda não liga", A("PUT", "/api/supply/mode", {"mode": "hybrid", "confirm": True})[0] >= 400)
pv = ok(A("GET", "/api/supply/mode/preview?mode=on_demand")); check("prévia mostra o que muda e não muda nada", {c["id"] for c in pv["changes"]} >= set(ids(A1, B1)) and painel()[A1["id"]]["inStore"] is False, pv["changes"][:3])
check("sem confirmar não muda", A("PUT", "/api/supply/mode", {"mode": "on_demand"})[0] >= 400 and ok(A("GET", "/api/supply"))["mode"] == "own")
ok(A("PUT", "/api/supply/mode", {"mode": "on_demand", "confirm": True}))
c, o = pedido(t, [(A1, "1 kg", 2)]); check("sob demanda: contagem zerada vende", c in (200, 201), o); check("e não dá baixa", milli(A1) == 0, milli(A1))
A("POST", f"/api/orders/{o['id']}/cancel", {"reason": "teste"}); check("cancelar não cria estoque", milli(A1) == 0, milli(A1))
check("produto sem contagem também vende", pedido(t, [(E1, "1 kg", 1)])[0] in (200, 201))
ok(A("PATCH", f"/api/products/{U4['id']}/stock", {"quantity": 5})); ok(A("POST", "/api/supply/products/mode", {"ids": ids(U4), "mode": "own", "reason": "guardado aqui"}))
c, o = pedido(t, [(U4, U4["unit"], 2), (A1, "1 kg", 1)]); check("mesmo pedido com os dois jeitos: só o próprio baixa", c in (200, 201) and milli(U4) == 3000 and milli(A1) == 0, (c, o, milli(U4)))
A("POST", f"/api/orders/{o['id']}/cancel", {"reason": "teste"}); check("e só o próprio volta", milli(U4) == 5000 and milli(A1) == 0, milli(U4))
with ThreadPoolExecutor(10) as ex:
    gente = list(ex.map(cliente, range(16)))
    rs = list(ex.map(lambda i: pedido(gente[i], [(B1, "1 kg", 5)], outro, base=em(i)), range(16)))
check(f"16 pessoas juntas em {len(BASES)} servidor(es) compram o mesmo produto sob demanda", all(r[0] in (200, 201) for r in rs), [r[0] for r in rs])
check("quantidade absurda ou zero é recusada, nunca trocada por outra", pedido(t, [(A1, "1 kg", 100000)])[0] == 400 and pedido(t, [(A1, "1 kg", 0)])[0] == 400)
k = uuid.uuid4().hex
with ThreadPoolExecutor(6) as ex: rs = list(ex.map(lambda i: pedido(gente[0], [(A1, "1 kg", 1)], outro, base=em(i), requestKey=k), range(6)))
check("o mesmo envio repetido cria um pedido só", len({r[1]["id"] for r in rs if r[0] in (200, 201)}) == 1, [r[0] for r in rs])

print("== disponibilidade")
ok(aviso([C1], "consult")); c, x = pedido(t, [(C1, "1 kg", 1)]); check("sob consulta não vira pedido nem cobrança", c == 400 and x["code"] == "consult", x)
check("a loja mostra sob consulta", loja().get(C1["id"], {}).get("consult") is True)
ok(aviso([C1], "unavailable")); c, x = pedido(t, [(C1, "1 kg", 1), (A1, "1 kg", 1)]); check("indisponível: diz qual item da sacola", c == 400 and x["unavailable"] == [C1["id"]], x)
x = loja().get(C1["id"]); check("indisponível sai da loja", x is None or x["active"] is False, x)
ok(aviso([C1], "available")); check("volta a vender", pedido(t, [(C1, "1 kg", 1)])[0] in (200, 201))
h = ok(A("GET", f"/api/supply/products/{C1['id']}/history")); check("histórico com motivo e autor", len(h) >= 3 and h[0]["by"], h[:2])
ok(aviso([D1, U1], "limited", 6))
with ThreadPoolExecutor(10) as ex: rs = list(ex.map(lambda i: pedido(gente[i], [(D1, "1 kg", 1)], outro, base=em(i)), range(14)))
check("limite de 6 kg com 14 pessoas juntas: vende 6", sum(r[0] in (200, 201) for r in rs) == 6, [r[0] for r in rs]); check("e resta zero", painel()[D1["id"]]["left"] == 0, painel()[D1["id"]])
um = next(r[1] for r in rs if r[0] in (200, 201)); A("POST", f"/api/orders/{um['id']}/cancel", {"reason": "teste"}); check("cancelar devolve só a vaga do limite", painel()[D1["id"]]["left"] == 1, painel()[D1["id"]]["left"])
ok(aviso([D1, U1], "available"))
passado = (datetime.now(timezone.utc) + timedelta(seconds=2)).isoformat(); c, x = aviso([U2], "unavailable", None, (datetime.now(timezone.utc) - timedelta(hours=1)).isoformat()); check("validade no passado é recusada", c >= 400, x)
check("sem motivo não muda", A("POST", "/api/supply/products/availability", {"ids": ids(U2), "state": "unavailable", "reason": ""})[0] >= 400)
with ThreadPoolExecutor(8) as ex:
    fs = [ex.submit(pedido, gente[i], [(U3, U3["unit"], 1)], outro, "none", em(i)) for i in range(12)]; muda = ex.submit(aviso, [U3], "unavailable"); rs = [f.result() for f in fs]; ok(muda.result())
check("mudar no meio da compra: cada pedido entra inteiro ou é recusado", all(r[0] in (200, 201, 400, 409, 422) for r in rs) and pedido(t, [(U3, U3["unit"], 1)])[0] == 400, [r[0] for r in rs]); ok(aviso([U3], "available"))

print("== fornecedor, tabela e demanda do dia")
forn = ok(A("POST", "/api/purchasing/suppliers", {"name": f"Fornecedor Inventado {tag}", "defaultDiscountPct": 10}))["id"]
def tabela(ps, quando, escopo):
    l = ok(A("POST", "/api/purchasing/lists", {"supplierId": forn, "tableDate": quando, "scope": escopo, "text": "\n".join(f"{p['name']};{p['unit'].upper()};{str(round(p['cost'] / .9, 2)).replace('.', ',')}" for p in ps)}))
    det = ok(A("GET", f"/api/purchasing/lists/{l['id']}")); linhas = [x["line"]["id"] for x in det["rows"] if x.get("product")]
    return ok(A("POST", f"/api/purchasing/lists/{l['id']}/approve", {"version": det["list"]["version"], "lineIds": linhas, "reason": "teste"}))
hoje = datetime.now(timezone.utc) - timedelta(hours=3)
tabela([*kg, *un], (hoje - timedelta(1)).date().isoformat(), "full"); tabela([*kg, U1, U2, U3], hoje.date().isoformat(), "full")
s = ok(A("GET", "/api/supply")); falta = [x for x in s["checks"] if x["productId"] == U4["id"]]
check("produto fora da tabela nova vira conferência e continua à venda", len(falta) == 1 and falta[0]["kind"] == "missing_table" and painel()[U4["id"]]["inStore"], s["checks"][:3])
ok(A("POST", f"/api/supply/checks/{falta[0]['id']}", {"decision": "keep"})); check("conferido sai da lista", not [x for x in ok(A("GET", "/api/supply"))["checks"] if x["productId"] == U4["id"]])
antes = {(g["productId"], g["measure"]): g["confirmed"] for g in demanda()["groups"]}
caixa = [cliente() for _ in range(3)]
pix = [pago(caixa[i], [(A1, "1 kg", 2), (U1, U1["unit"], 1)]) for i in range(3)]
aberto = ok(pedido(cliente(), [(A1, "1 kg", 7)], metodo="pix")); ok(pedido(cliente(), [(A1, "1 kg", 4)]))
g = grupo(A1, "kg"); base0 = antes.get((A1["id"], "kg"), 0)
check("Pix pago entra na conta", g["confirmed"] - base0 == 6, g); check("Pix aberto e pagar na entrega ficam em previsto", g["waitingPix"] == 7 and g["waitingCash"] >= 4, g)
check("custo e sobra só para quem pode", g["money"]["expected"] > 0 and g["money"]["margin"] is not None)
ok(A("POST", f"/api/orders/{aberto['id']}/cancel", {"reason": "teste"})); check("cancelado sai da demanda", grupo(A1, "kg")["waitingPix"] == 0)
with ThreadPoolExecutor(2 * len(BASES)) as ex: ls = list(ex.map(lambda i: A("POST", "/api/demand/lists", {"day": dia, "supplierId": forn}, em(i)), range(4)))
boas = [x for c, x in ls if c == 200]; check("4 cliques juntos: uma lista só", len(boas) == 1 and all(c in (200, 409) for c, _ in ls), [c for c, _ in ls])
l1 = boas[0]; check("lista 1 tem o total certo", any(x["name"] == A1["name"] and x["amount"].startswith("6") for x in l1["totals"]), l1["totals"])
texto = json.dumps(l1, ensure_ascii=False).lower(); vazou = [w for w in ("cost", "price", "margin", "rua de teste", "11999", "r$", "custo ", "preço", "exemplo.test") if w in texto]; check("lista não leva custo, preço, endereço nem telefone", not vazou, (vazou, texto))
check("nada novo: não cria outra", A("POST", "/api/demand/lists", {"day": dia, "supplierId": forn})[0] == 409)
extra = pago(cliente(), [(A1, "1 kg", 3)]); A("POST", f"/api/orders/{pix[0]['id']}/cancel", {"reason": "teste"})
c, l2 = A("POST", "/api/demand/lists", {"day": dia, "supplierId": forn}); check("lista 2 traz só a diferença", c == 200 and l2["number"] == 2 and any(x["amount"].startswith("3") for x in l2["totals"]) and l2["remove"], l2)
c, csv = A("GET", f"/api/demand/lists/{l2['id']}/csv"); check("planilha abre com cabeçalho", c == 200 and A1["name"] in csv and "\n" in csv, csv[:200])
check("anular só da mais nova", A("POST", f"/api/demand/lists/{l1['id']}/status", {"status": "void"})[0] == 409 and A("POST", f"/api/demand/lists/{l2['id']}/status", {"status": "void"})[0] == 204)
c, l3 = A("POST", "/api/demand/lists", {"day": dia, "supplierId": forn}); check("depois de anular, a diferença volta", c == 200 and len(l3["totals"]) == len(l2["totals"]), l3); ok(A("POST", f"/api/demand/lists/{l3['id']}/status", {"status": "sent"}))

print("== falta, menos quantidade e troca")
dono = cliente(); o = pago(dono, [(A1, "1 kg", 4), (F1, "1 kg", 2), (U2, U2["unit"], 2)]); por = {i["productId"]: i for i in ok(A("GET", f"/api/orders/{o['id']}"))["lineItems"]} if A("GET", f"/api/orders/{o['id']}")[0] == 200 else {i["productId"]: i for i in o["lineItems"]}
A("POST", f"/api/orders/{o['id']}/accept")
def falta_de(p, motivo="Acabou", tem=None):
    ok(A("POST", f"/api/team/orders/{o['id']}/shortages", {"lineId": por[p["id"]]["id"], "reason": motivo, "available": tem}))
    return next(f for f in ok(A("GET", "/api/team/fornecedor"))["faltas"] if f["item"] == por[p["id"]]["id"])
f = falta_de(A1, "Tem menos que o pedido", 3); check("falta aparece no app da equipe mesmo sem fornecedor no aplicativo", f["tem"] == 3 and f["situacao"] == "open", f)
ok(A("POST", f"/api/team/faltas/{f['id']}/diminuir", {"quantity": 3})); d = demanda(); mud = [x for x in d["changes"] if x["orderId"] == o["id"]]
check("mandar menos devolve a parte certa", mud and mud[0]["status"] == "applied" and abs(mud[0]["refund"] - A1["price"]) < .4, mud)
falta_de(F1); troca = {"lineId": por[F1["id"]]["id"], "productId": E1["id"], "label": "1 kg", "quantity": 2, "reason": "Em falta"}
ok(A("POST", f"/api/team/orders/{o['id']}/changes", troca)); mv = ok(api("GET", "/api/orders/changes", dono)); prop = next(x for x in mv if x["status"] == "proposed")
check("o cliente vê a proposta sem custo nem margem", not any(w in json.dumps(mv).lower() for w in ("cost", "margin", "absorbed", "custo")), mv)
check("outra pessoa não responde por ele", api("POST", f"/api/orders/changes/{prop['id']}/answer", cliente(), {"accept": True})[0] in (403, 404))
check("antes do sim, o pedido segue igual", grupo(E1, "kg") is None or not any(x["id"] == o["id"] for x in grupo(E1, "kg")["orders"]))
with ThreadPoolExecutor(4) as ex: rs = list(ex.map(lambda i: api("POST", f"/api/orders/changes/{prop['id']}/answer", dono, {"accept": True}, em(i)), range(4)))
aj = ok(A("GET", "/api/finance/adjustments?orderId=" + o["id"])); check("4 toques em aceitar: vale uma vez", rs[0][0] < 300 and len([x for x in demanda()["changes"] if x["id"] == prop["id"] and x["status"] == "applied"]) == 1 and len([x for x in aj["adjustments"] if x.get("requestKey", "") == f"troca-item-{prop["id"]:08d}"]) <= 1, (rs, aj))
d = demanda(); ch = next(x for x in d["changes"] if x["id"] == prop["id"]); check("margem antes e depois fica registrada", ch["marginBefore"] is not None and ch["marginAfter"] is not None, ch)
check("a diferença mais cara fica com a Fruvi, nunca com o cliente", (ch["absorbed"] > 0) != (ch["refund"] > 0) or E1["price"] == F1["price"], ch)
check("o pedido original continua guardado", next(i for i in ok(api("GET", "/api/state/bootstrap", dono))["orders"][0]["lineItems"] if i["id"] == por[F1["id"]]["id"])["productId"] == F1["id"])
f = falta_de(U2); ok(A("POST", f"/api/team/faltas/{f['id']}", {"acao": "tirar"})); fin = ok(A("GET", "/api/finance/adjustments?orderId=" + o["id"])) if A("GET", "/api/finance/adjustments?orderId=" + o["id"])[0] == 200 else None
check("tirar o item some da demanda do dia", not any(x["id"] == o["id"] and x["status"] != "Saiu do pedido" for x in (grupo(U2) or {"orders": []})["orders"]), grupo(U2))
def troca_aberta(dono2):
    p = pago(dono2, [(A1, "1 kg", 1), (F1, "1 kg", 1)]); A("POST", f"/api/orders/{p['id']}/accept"); its = p["lineItems"]; ln = next(i["id"] for i in its if i["productId"] == F1["id"])
    ok(A("POST", f"/api/team/orders/{p['id']}/shortages", {"lineId": ln, "reason": "Acabou"})); ok(A("POST", f"/api/team/orders/{p['id']}/changes", {"lineId": ln, "productId": E1["id"], "label": "1 kg", "quantity": 1, "reason": "Em falta"}))
    return p, [i["id"] for i in its], ln, next(x["id"] for x in ok(api("GET", "/api/orders/changes", dono2)) if x["orderId"] == p["id"])
o2, its, ln, tid = troca_aberta(dono); fecha = lambda p, i, base=None: A("POST", f"/api/orders/{p['id']}/separation", {"pickedItemIds": i, "complete": True}, base)
check("item encontrado: fechar a separação retira a pergunta da troca", fecha(o2, its)[0] == 200 and not any(x["id"] == tid for x in ok(api("GET", "/api/orders/changes", dono))) and api("POST", f"/api/orders/changes/{tid}/answer", dono, {"accept": True})[0] == 409)
meio = []
for n in range(6):
    p, its, ln, tid = troca_aberta(dono)
    with ThreadPoolExecutor(2) as ex: s, r = ex.submit(fecha, p, its, em(n)), ex.submit(api, "POST", f"/api/orders/changes/{tid}/answer", dono, {"accept": True}, em(n + 1)); s, r = s.result(), r.result()
    fim = next(x for x in ok(api("GET", "/api/state/bootstrap", dono))["orders"] if x["id"] == p["id"]); li = next(i for i in fim["lineItems"] if i["id"] == ln); trocou = li.get("changedProductId") == E1["id"]
    if trocou != (r[0] < 300) or (fim["stage"] == 1 and not li["picked"]): meio.append((s[0], r[0], fim["stage"], li))
check("cliente aceita e equipe fecha no mesmo instante: vale um dos dois, inteiro", not meio, meio[:2])

print("== Pix pago depois do prazo")
dono = cliente(); o = ok(pedido(dono, [(F1, "1 kg", 2)], metodo="pix")); ok(api("POST", f"/api/orders/{o['id']}/pay", dono, {"method": "pix"})); banco(o, "cancelled")
check("vencido sai da demanda", not any(x["id"] == o["id"] for x in demanda()["orders"])); banco(o, "approved")
lt = [x for x in ok(A("GET", "/api/orders/late-payments")) if x["orderId"] == o["id"]]; check("pago atrasado vira pendência, não some", len(lt) == 1 and lt[0]["amount"] == o["total"], lt)
check("e não entra sozinho na separação", not any(x["id"] == o["id"] for x in demanda()["orders"]))
ok(aviso([F1], "unavailable")); c, x = A("POST", f"/api/orders/{o['id']}/reopen", {"day": dia, "slot": vaga["deliverySlot"]}); check("não refaz com produto em falta, e diz por quê", c in (409, 422) and x.get("problems"), (c, x)); ok(aviso([F1], "available"))
with ThreadPoolExecutor(4) as ex: rs = list(ex.map(lambda i: A("POST", f"/api/orders/{o['id']}/reopen", {"day": dia, "slot": vaga["deliverySlot"]}, em(i)), range(4)))
check("4 cliques em refazer: um só vale", sum(r[0] < 300 for r in rs) == 1, rs); check("volta para a demanda e a pendência fecha", any(x["id"] == o["id"] for x in demanda()["orders"]) and not [x for x in ok(A("GET", "/api/orders/late-payments")) if x["orderId"] == o["id"]])

print("== cupom em reais sem pedido mínimo")
novo = dict(code="SEM" + tag, type="fixed", value=8, minOrder=0, description="teste", conditions="", expires="", reason="campanha")
c, x = A("POST", "/api/coupons", novo); check("pede confirmação e mostra o impacto", c == 409 and x["code"] == "no_minimum" and x["impact"]["examples"], x)
check("não gravou nada", not any(k["code"] == novo["code"] for k in ok(A("GET", "/api/state/bootstrap"))["coupons"])); check("confirmado, grava", A("POST", "/api/coupons", {**novo, "confirmNoMinimum": True})[0] == 200)
c, x = A("PATCH", f"/api/coupons/{novo['code']}/toggle?reason=campanha"); c2, x2 = A("PATCH", f"/api/coupons/{novo['code']}/toggle?reason=campanha"); check("quem já foi confirmado liga e desliga normal", c == 200 and c2 == 200, (x, x2))
check("com mínimo não pergunta", A("POST", "/api/coupons", {**novo, "code": "COM" + tag, "minOrder": 60})[0] == 200)

print("== cem pedidos no mesmo dia")
novo_dia = next((v for v in abertos if v["deliveryDate"] not in (dia, outro["deliveryDate"])), outro); d0 = {(g["productId"], g["measure"]): g["confirmed"] + g["forecast"] for g in demanda(novo_dia["deliveryDate"])["groups"]}
def cem(i): return pedido(gente[i % 16], [(A1, "1 kg", 1 + i % 3), (B1, "500g", 1), (U1, U1["unit"], 2)], novo_dia, base=em(i))
with ThreadPoolExecutor(12) as ex: rs = list(ex.map(cem, range(100)))
check("cem pedidos aceitos", all(r[0] in (200, 201) for r in rs), {r[0]: r[1] for r in rs if r[0] >= 300}); d = {(g["productId"], g["measure"]): g["confirmed"] + g["forecast"] for g in demanda(novo_dia["deliveryDate"])["groups"]}
dif = lambda p, m: d.get((p["id"], m), 0) - d0.get((p["id"], m), 0)
check("soma por peso, meio quilo e embalagem bate", dif(A1, "kg") == sum(1 + i % 3 for i in range(100)) and dif(B1, "kg") == 50 and sum(v - d0.get(k, 0) for k, v in d.items() if k[0] == U1["id"]) == 200, (dif(A1, "kg"), dif(B1, "kg"), [k for k in d if k[0] == U1["id"]]))

print("== o que a loja não pode mostrar")
pub = json.dumps(ok(api("GET", "/api/state/bootstrap"))["products"]).lower()
check("sem custo, margem, fornecedor, contagem nem motivo interno", not any(f'"{w}"' in pub for w in ("cost", "markuppct", "marginpct", "supplierid", "supplymode", "availabilitynote", "availabilityby", "availablemilli", "stockmilli", "trackstock")), pub[:300])
check("telas da equipe fechadas para cliente", {api("GET", p, t)[0] for p in ("/api/supply", "/api/demand?day=" + dia, "/api/demand/days", "/api/orders/late-payments", "/api/team/fornecedor")} <= {401, 403})
check("e para quem não entrou", {api("GET", p)[0] for p in ("/api/supply", "/api/demand?day=" + dia, "/api/orders/changes")} <= {401, 403})
# dinheiro devolvido antes de sair: cancelado com motivo, fora da fila e da demanda, sem porta para avançar
for etapa in ("novo", "aceito"):
    t = cliente(); o = pago(t, [(A1, "1 kg", 1)])
    if etapa == "aceito": ok(A("POST", f"/api/orders/{o['id']}/accept"))
    banco(o, "refunded"); v = next(x for x in ok(api("GET", "/api/state/bootstrap", t))["orders"] if x["id"] == o["id"])
    portas = [A("POST", f"/api/orders/{o['id']}/{p}", b)[0] for p, b in (("accept", None), ("separation", {"pickedItemIds": [], "complete": False}), ("dispatch", {"confirmEarly": True}))]
    check(f"devolvido ainda {etapa}: cancelado com motivo, sem avançar e fora da demanda", v["stage"] == -3 and v.get("rejectReason") == "Pagamento devolvido." and portas == [409] * 3 and o["id"] not in json.dumps(demanda()), (v["stage"], v.get("rejectReason"), portas))

# muito movimento: o pedido aberto mais antigo continua na fila da equipe
velho = next(o["id"] for o in reversed(ok(A("GET", "/api/state/bootstrap"))["orders"]) if o["stage"] == -2)
ts = [cliente() for _ in range(40)]
with ThreadPoolExecutor(8) as ex: list(ex.map(lambda i: ok(pedido(ts[i % 40], [(A1, "1 kg", 1)], base=em(i))), range(max(0, 330 - len(ok(A("GET", "/api/state/bootstrap"))["orders"])))))
fila = [o["id"] for o in ok(A("GET", "/api/state/bootstrap"))["orders"]]
check("mais de 300 pedidos: o aberto mais antigo não some da equipe", len(fila) > 300 and velho in fila, len(fila))

print(f"\n{total - len(fails)}/{total}" + ("" if not fails else "\nfalhou: " + "; ".join(fails))); sys.exit(bool(fails))
