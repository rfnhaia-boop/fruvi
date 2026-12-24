"""Financeiro pela API (Development, pagamento simulado): fluxo completo e o que o cliente NÃO pode ver.
Uso: python scripts/test-financeiro.py http://localhost:5191 [outra instância no mesmo banco]
Cria contas, um pedido e despesas de teste. Nunca rodar contra produção."""
import itertools, json, sys, time, datetime, urllib.request, urllib.error

BASES = sys.argv[1:] or ["http://localhost:5181"]
if not all(u.startswith(("http://localhost", "http://127.0.0.1")) for u in BASES):
    sys.exit("Só em servidor local.")
fails, total = [], 0
turn = itertools.cycle(BASES)


def api(method, path, token=None, body=None):
    # o "banco" simulado mora na memória de uma instância: o que fala com ele vai sempre para a primeira
    base = BASES[0] if path.endswith(("/pay", "/dev/simulate", "/payments/sync")) else next(turn)
    req = urllib.request.Request(base + path, method=method, data=json.dumps(body).encode() if body is not None else None)
    req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    for _ in range(4):
        try:
            with urllib.request.urlopen(req, timeout=90) as r:
                raw = r.read()
                return r.status, json.loads(raw) if raw[:1] in (b"{", b"[") else None
        except urllib.error.HTTPError as e:
            if e.code == 429:
                time.sleep(61)
                continue
            raw = e.read()
            return e.code, json.loads(raw) if raw[:1] == b"{" else None
    return 429, None


def check(name, ok, detail=""):
    global total
    total += 1
    print(("[PASS] " if ok else "[FAIL] ") + name + ("" if ok else f" {detail}"))
    if not ok:
        fails.append(name)


def keys(node):
    if isinstance(node, dict):
        for k, v in node.items():
            yield k.lower()
            yield from keys(v)
    elif isinstance(node, list):
        for v in node:
            yield from keys(v)


SECRET = ("cost", "custo", "supplier", "fornecedor", "margin", "contribution", "fee_amount", "feeamount", "netamount", "markup")
leaks = lambda data: sorted({k for k in keys(data) if not k.startswith("customer") and any(s in k for s in SECRET)})

owner = api("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
stamp = int(time.time())
email = f"cliente-fin-{stamp}@exemplo.test"
reg = api("POST", "/api/auth/register", body={"name": "Cliente Ficticio", "email": email, "password": "Teste12345", "phone": "11999990000"})[1]
customer = reg["token"]

code, policy = api("GET", "/api/purchasing/policy", owner)
check("ler política", code == 200)
code, _ = api("PATCH", "/api/purchasing/policy", owner, {"version": policy["version"], "pixFeePct": 1, "cardFeePct": 5, "taxPct": 0,
              "packagingPerOrder": 0.5, "logisticsPerOrder": 2, "otherCostPerUnit": 0, "operatingDaysPerMonth": 26})
check("salvar política", code == 200, code)

zones = api("GET", "/api/state/bootstrap", customer)[1]
products = [p for p in zones["products"] if p.get("active", True) and p.get("stock", 0) > 0]
product = max(products, key=lambda p: p["price"])
avail = api("GET", "/api/delivery/availability")[1]


def first_slot(data):
    # de trás para a frente: não disputa vaga com o teste ponta a ponta
    for day in reversed(data.get("days", [])):
        for slot in day.get("slots", []):
            if slot.get("open"):
                return day, slot
    return None, None


day, slot = first_slot(avail)
order_body = {"items": [{"productId": product["id"], "quantity": 2, "label": product.get("unit", "1 kg")}], "paymentMethod": "pix",
              "customerName": "Cliente Ficticio", "customerPhone": "11999990000", "addressLine": "Rua de Teste, 1", "neighborhood": "Centro", "deliveryMode": "scheduled"}
if slot:
    order_body.update({"deliveryDate": day.get("date"), "deliverySlot": slot.get("id")})
code, order = api("POST", "/api/orders", customer, order_body)
check("cliente cria pedido", code in (200, 201), f"{code} {order}")
if code not in (200, 201):
    sys.exit(1)
oid = order["id"]
check("pedido devolvido ao cliente não traz custo", not leaks(order), leaks(order))
check("pagamento pix criado", api("POST", f"/api/orders/{oid}/pay", customer, {"method": "pix"})[0] == 200)
check("pagamento simulado", api("POST", "/api/payments/dev/simulate", owner, {"orderId": oid, "status": "approved"})[0] == 200)

check("sincronizar", api("POST", "/api/finance/payments/sync", owner)[0] == 200)
payments = api("GET", "/api/finance/payments", owner)[1]
record = next((p for p in payments["items"] if p["orderId"] == oid), None)
check("cobrança conciliada", record is not None and record["status"] == "confirmed" and record["feeAmount"] is not None, record)
check("gateway identificado como simulado", payments["simulated"] is True)
check("previsão de liberação não vira liquidação", record and record["releaseStatus"] == "pending" and record.get("settledAtUtc") is None)

code, detail = api("GET", f"/api/finance/orders/{oid}", owner)
check("resultado do pedido", code == 200 and detail["result"]["paymentFee"]["status"] == "confirmed", code)
check("custo previsto gravado", detail["items"][0]["expectedUnitCost"] is not None)
line = detail["items"][0]["lineId"]
check("confirmar custo exige motivo", api("POST", f"/api/finance/orders/{oid}/cost", owner, {"lineId": line, "unitCost": 3})[0] == 400)
check("confirmar custo", api("POST", f"/api/finance/orders/{oid}/cost", owner, {"lineId": line, "unitCost": 3, "note": "nota do box"})[0] == 204)
check("custo confirmado aparece", api("GET", f"/api/finance/orders/{oid}", owner)[1]["items"][0]["confirmedUnitCost"] == 3)
check("valores reais do pedido", api("PATCH", f"/api/finance/orders/{oid}/costs", owner, {"packaging": 0.7, "note": "recibo"})[0] == 204)
check("campo desconhecido recusado", api("PATCH", f"/api/finance/orders/{oid}/costs", owner, {"lucro": 1, "note": "x y z"})[0] == 400)

body = {"orderId": oid, "amount": 1, "note": "veio amassada", "requestKey": f"k{stamp}"}
code, ret = api("POST", "/api/finance/returns", owner, body)
check("abrir devolução", code == 200, code)
again = api("POST", "/api/finance/returns", owner, body)
check("repetir não duplica", (again[1] or {}).get("id") == ret["id"], again)
check("não devolve mais que o recebido", api("POST", "/api/finance/returns", owner, {**body, "amount": 99999, "requestKey": "z"})[0] == 422)
check("concluir devolução", api("PATCH", f"/api/finance/returns/{ret['id']}", owner, {"state": "done", "note": "devolvido por pix", "goodsState": "lost", "lossValue": 1})[0] == 200)

month = datetime.date.today().strftime("%Y-%m")
expense = {"description": f"Servidor teste {stamp}", "category": "servidor", "amount": 40, "competence": month}
code, item = api("POST", "/api/finance/expenses", owner, expense)
check("lançar despesa", code == 200, code)
check("duplicada avisa", api("POST", "/api/finance/expenses", owner, expense)[0] == 409)
check("editar com histórico", api("PATCH", f"/api/finance/expenses/{item['id']}", owner, {"amount": 45, "reason": "reajuste", "version": item["version"]})[0] == 200)
check("versão antiga recusada", api("PATCH", f"/api/finance/expenses/{item['id']}", owner, {"amount": 50, "reason": "reajuste", "version": item["version"]})[0] == 409)

for rng in ("today", "yesterday", "7d", "30d", "month"):
    check("resumo " + rng, api("GET", f"/api/finance/overview?range={rng}", owner)[0] == 200)
today = datetime.date.today().isoformat()
check("resumo personalizado", api("GET", f"/api/finance/overview?range=custom&from={today}&to={today}", owner)[0] == 200)
check("período inválido", api("GET", "/api/finance/overview?range=custom&from=2027-02-01&to=2027-01-01", owner)[0] == 400)
check("base entrega", api("GET", "/api/finance/overview?range=30d&basis=delivery", owner)[0] == 200)
over = api("GET", "/api/finance/overview?range=today", owner)[1]
check("venda de hoje aparece", over["orders"] >= 1 and over["cash"]["received"] > 0, over.get("orders"))
check("ponto de equilíbrio", api("GET", "/api/finance/breakeven", owner)[0] == 200)
answers = api("GET", "/api/finance/answers", owner)[1]
check("16 perguntas respondidas", len(answers) == 16, len(answers))
check("produtos", any(p["productId"] == product["id"] and p["orders"] >= 1 for p in api("GET", "/api/finance/products", owner)[1]))

# o que o cliente e o visitante NÃO podem ver
for path in ("/api/finance/overview", f"/api/finance/orders/{oid}", "/api/finance/products", "/api/finance/payments", "/api/finance/expenses",
             "/api/finance/returns", "/api/finance/answers", "/api/finance/breakeven", "/api/purchasing/policy"):
    check("cliente barrado em " + path, api("GET", path, customer)[0] == 403)
    check("visitante barrado em " + path, api("GET", path)[0] == 401)
for name, data in (("lista de pedidos do cliente", api("GET", "/api/orders", customer)[1]),
                   ("pedido do cliente", api("GET", f"/api/orders/{oid}", customer)[1]),
                   ("estado inicial do cliente", api("GET", "/api/state/bootstrap", customer)[1]),
                   ("estado inicial do visitante", api("GET", "/api/state/bootstrap")[1])):
    found = [k for k in leaks(data) if k != "cost" or any(p.get("cost") is not None for p in (data.get("products", [{"cost": 1}]) if isinstance(data, dict) else [{"cost": 1}]))]
    check("sem dado interno em " + name, not found, found)

print(f"\n{total - len(fails)}/{total} verificações passaram")
sys.exit(1 if fails else 0)
