"""Matriz de acesso contra uma API local em Development. Uso: python scripts/test-permissoes.py http://localhost:5191 [outra instância no mesmo banco]
Com duas instâncias as chamadas são divididas e o limite por minuto não atrasa o teste.
Cria contas de teste (@exemplo.test). Nunca rodar contra produção."""
import itertools, json, sys, time, urllib.request, urllib.error

BASES = sys.argv[1:] or ["http://localhost:5181"]
if not all(u.startswith(("http://localhost", "http://127.0.0.1")) for u in BASES):
    sys.exit("Só em servidor local.")
fails, total = [], 0
turn = itertools.cycle(BASES)


def api(method, path, token=None, body=None):
    req = urllib.request.Request(next(turn) + path, method=method, data=json.dumps(body).encode() if body is not None else None)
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
    if not ok:
        fails.append(f"{name} {detail}")


owner = api("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
ROLES = ["administrator", "commercial", "operation", "finance", "support"]
stamp = int(time.time())
people = {}
for role in ROLES:
    email = f"{role}-{stamp}@exemplo.test"
    reg = api("POST", "/api/auth/register", body={"name": role, "email": email, "password": "Teste12345", "phone": "11999990000"})[1]
    token, uid = reg["token"], reg["user"]["id"]
    api("POST", "/api/team/request", body={"name": role, "email": email, "password": "Teste12345"})
    check("aprovar " + role, api("POST", f"/api/team/requests/{uid}", owner, {"approve": True})[0] == 200)
    check("definir papel " + role, api("PUT", f"/api/staff/members/{uid}", owner, {"role": role, "active": True, "reason": "teste"})[0] == 204)
    token = api("POST", "/api/auth/login", body={"email": email, "password": "Teste12345"})[1]["token"]
    people[role] = (uid, token)

# (método, rota, corpo, papéis que PODEM). Os ids não existem: quem pode recebe 2xx/4xx de regra, quem não pode recebe 403.
A, C, O, F, S = "administrator", "commercial", "operation", "finance", "support"
MATRIX = [
    ("GET", "/api/security/status", None, {A}),
    ("GET", "/api/algorithms/weights", None, {A}),
    ("GET", "/api/auth/users", None, {A, O, S}),
    ("PUT", "/api/auth/providers/google", {}, {A}),
    ("GET", "/api/bridge/status", None, {A}),
    ("POST", "/api/bridge/proposals/x/approve", {}, {A, C}),
    ("PATCH", "/api/campaigns/x/toggle", None, {A, C}),
    ("DELETE", "/api/campaigns/x", None, {A, C}),
    ("DELETE", "/api/products/x", None, {A, C}),
    ("PATCH", "/api/products/x/toggle", None, {A, O}),
    ("PATCH", "/api/products/x/stock", {"quantity": 1}, {A, O}),
    ("PATCH", "/api/products/x/pricing", {"price": 1}, {A, C}),
    ("PATCH", "/api/products/x", {"price": 1}, {A, C}),
    ("PATCH", "/api/products/x", {"quantity": 1}, {A, O}),
    ("PATCH", "/api/products/x", {"price": 1, "quantity": 1}, {A}),
    ("POST", "/api/finance/adjustments/cash-received?orderId=x", None, {A, F}),
    ("PUT", "/api/config", {}, {A}),
    ("PATCH", "/api/coupons/x/toggle", None, {A, C}),
    ("DELETE", "/api/delivery/zones/x", None, {A, O}),
    ("DELETE", "/api/delivery/slots/x", None, {A, O}),
    ("GET", "/api/events/summary", None, {A}),
    ("GET", "/api/finance/issues", None, {A, F}),
    ("POST", "/api/finance/issues", {}, {A, F}),
    ("POST", "/api/finance/issues/999999/resolve", {"resolution": "teste de acesso"}, {A, F}),
    ("GET", "/api/finance/adjustments?orderId=x", None, {A, F}),
    ("POST", "/api/finance/adjustments", {}, {A, F}),
    ("POST", "/api/finance/adjustments/999999/settle", {"note": "teste"}, {A, F}),
    ("POST", "/api/media/upload-base64", {}, {A, C}),
    ("PATCH", "/api/orders/x/stage", {"stage": 1}, {A, O}),
    ("POST", "/api/orders/x/accept", None, {A, O}),
    ("POST", "/api/orders/x/reject", {"reason": "teste"}, {A, O}),
    ("POST", "/api/orders/x/cancel", {"reason": "teste"}, {A, O}),
    ("DELETE", "/api/orders/x?reason=teste", None, {A, O}),
    ("GET", "/api/orders/x/history", None, {A, O, F, S}),
    ("POST", "/api/orders/x/pick-all", None, {A, O}),
    ("PATCH", "/api/conversations/x/resolve", None, {A, O, S}),
    ("POST", "/api/orders/x/payment/mark-paid", {}, {A, F}),
    ("GET", "/api/orders/x/payment-log", None, {A, F}),
    ("GET", "/api/payments/status", None, {A, F}),
    ("GET", "/api/team/customers", None, {A, O, S}),
    ("GET", "/api/staff/members", None, set()),
    ("GET", "/api/audit", None, {A, F}),
    ("GET", "/api/purchasing/suppliers", None, {A, C, F}),
    ("POST", "/api/purchasing/suppliers", {}, {A, C}),
    ("PATCH", "/api/purchasing/suppliers/999999", {"version": 1}, {A, C}),
    ("GET", "/api/purchasing/lists", None, {A, C, F}),
    ("POST", "/api/purchasing/lists", {"supplierId": 999999}, {A, C}),
    ("GET", "/api/purchasing/lists/999999/file", None, {A, C, F}),
    ("POST", "/api/purchasing/lists/999999/approve", {"version": 1}, {A, C}),
    ("GET", "/api/purchasing/products/x/history", None, {A, C, F}),
    ("GET", "/api/purchasing/insights", None, {A, C, F}),
    ("PATCH", "/api/purchasing/policy", {}, {A, C}),
    ("GET", "/api/finance/overview", None, {A, F}),
    ("GET", "/api/finance/orders", None, {A, F}),
    ("GET", "/api/finance/orders/x", None, {A, F}),
    ("GET", "/api/finance/products", None, {A, F}),
    ("GET", "/api/finance/breakeven", None, {A, F}),
    ("GET", "/api/finance/answers", None, {A, F}),
    ("GET", "/api/finance/impact?priceList=999999", None, {A, F}),
    ("GET", "/api/finance/payments", None, {A, F}),
    ("GET", "/api/finance/returns", None, {A, F}),
    ("GET", "/api/finance/expenses", None, {A, F}),
    ("GET", "/api/finance/expenses/999999/history", None, {A, F}),
    ("POST", "/api/finance/orders/x/cost", {}, {A, F}),
    ("PATCH", "/api/finance/orders/x/costs", {}, {A, F}),
    ("POST", "/api/finance/payments/999999/confirm", {}, {A, F}),
    ("POST", "/api/finance/returns", {}, {A, F}),
    ("PATCH", "/api/finance/returns/999999", {}, {A, F}),
    ("POST", "/api/finance/expenses", {}, {A, F}),
    ("PATCH", "/api/finance/expenses/999999", {}, {A, F}),
    ("POST", "/api/purchasing/plans/999999/cancel", None, {A, C}),
    ("GET", "/api/pricing/products", None, {A, C, F}),
    ("GET", "/api/pricing/products/x", None, {A, C, F}),
    ("POST", "/api/pricing/simulate", {"productId": "x", "price": 1}, {A, C, F}),
    ("POST", "/api/pricing/promotions/simulate", {"items": []}, {A, C, F}),
    ("GET", "/api/pricing/answers", None, {A, C, F}),
    ("GET", "/api/pricing/recommendations", None, {A, C, F}),
    ("POST", "/api/pricing/recommendations/refresh", None, {A, C}),
    ("POST", "/api/pricing/recommendations/999999", {"action": "reject"}, {A, C}),
    ("POST", "/api/pricing/recommendations/batch", {"ids": [999999], "action": "reject"}, {A, C}),
    ("GET", "/api/pricing/settings", None, {A, C, F}),
    ("PATCH", "/api/pricing/settings", {}, {A, C}),
    ("POST", "/api/pricing/rules", {}, {A, C}),
    ("DELETE", "/api/pricing/rules/999999", None, {A, C}),
    ("GET", "/api/pricing/market", None, {A, C, F}),
    ("POST", "/api/pricing/market", {}, {A, C}),
    ("POST", "/api/pricing/market/import", {"csv": ""}, {A, C}),
    ("DELETE", "/api/pricing/market/999999", None, {A, C}),
    ("GET", "/api/pricing/intelligence/market", None, {A, C, F}),
    ("GET", "/api/pricing/intelligence/buying", None, {A, C, F}),
    ("GET", "/api/pricing/intelligence/abc", None, {A, F}),
    ("GET", "/api/pricing/intelligence/abc/orders?productId=x", None, {A, F}),
    ("GET", "/api/pricing/intelligence/strategies", None, {A, F}),
    ("GET", "/api/pricing/intelligence/basket", None, {A, F}),
    ("GET", "/api/pricing/intelligence/price-response/x", None, {A, C, F}),
    ("GET", "/api/pricing/intelligence/strategies/presets", None, {A, F}),
    ("POST", "/api/pricing/intelligence/strategies/simulate", {}, {A, F}),
    ("GET", "/api/pricing/intelligence/radar", None, {A, F}),
    ("POST", "/api/pricing/intelligence/radar/decide", {}, {A}),
    ("GET", "/api/pricing/intelligence/answers/index", None, {A, C, F}),
    ("GET", "/api/pricing/intelligence/answers", None, {A, C, F}),
    ("GET", "/api/pricing/intelligence/settings", None, {A, C, F}),
    ("PATCH", "/api/pricing/intelligence/settings", {"abcCuts": "x"}, {A, C}),
    ("GET", "/api/research/", None, {A, C, F}),
    ("GET", "/api/research/setup", None, {A, C, F}),
    ("GET", "/api/research/coverage", None, {A, C, F}),
    ("GET", "/api/research/x", None, {A, C, F}),
    ("GET", "/api/research/x/imports/1/file", None, {A, C, F}),
    ("GET", "/api/research/trace/999999", None, {A, C, F}),
    ("POST", "/api/research/", {"model": "nada"}, {A, C}),
    ("POST", "/api/research/x/export", {}, {A, C}),
    ("POST", "/api/research/x/result", {}, {A, C}),
    ("POST", "/api/research/x/decide", {"ids": [1], "action": "reject"}, {A, C}),
    ("PATCH", "/api/research/x/findings/1", {"reason": "x"}, {A, C}),
    ("POST", "/api/research/x/again", {}, {A, C}),
    ("POST", "/api/research/x/cancel", {}, {A, C}),
    ("POST", "/api/research/x/close", {}, {A, C}),
    ("POST", "/api/research/templates", {}, {A, C}),
    ("DELETE", "/api/research/templates/999999", None, {A, C}),
    ("PUT", "/api/research/strategic", {"productIds": ["nao-existe"]}, {A, C}),
    ("PATCH", "/api/research/settings", {"wantedSources": 99}, {A, C}),
    ("GET", "/api/catalog/products", None, {A, C, O, F}),
    ("GET", "/api/catalog/products/x", None, {A, C, O, F}),
    ("PATCH", "/api/catalog/products/x", {}, {A, C}),
    ("POST", "/api/catalog/products/x/state", {"state": "archived"}, {A, C, O, F}),
    ("POST", "/api/catalog/products/x/image/restore", {"changeId": 1}, {A, C}),
    ("POST", "/api/catalog/drafts", {}, {A, C}),
    ("GET", "/api/catalog/unmatched", None, {A, C}),
    ("GET", "/api/catalog/images", None, {A, C, O, F}),
    ("POST", "/api/catalog/images", {}, {A, C}),
    ("POST", "/api/catalog/images/x/assign", {}, {A, C}),
    ("POST", "/api/catalog/images/x/review", {"status": "x"}, {A, C}),
    ("GET", "/api/catalog/categories", None, {A, C, O, F}),
    ("POST", "/api/catalog/categories", {}, {A, C}),
    ("GET", "/api/catalog/searches", None, {A, C, O, F}),
    ("GET", "/api/catalog/queries", None, {A, C, O, F}),
    ("GET", "/api/catalog/inventory.csv", None, {A, C, O, F}),
]
for method, path, body, allowed in MATRIX:
    for role, (_, token) in people.items():
        code = api(method, path, token, body)[0]
        check(f"{role} {method} {path}", (code != 403 and code != 401 and code < 500) if role in allowed else code == 403, f"-> {code}")
    code = api(method, path, owner, body)[0]
    check(f"owner {method} {path}", code not in (401, 403) and code < 500, f"-> {code}")

# central de compras: fora da equipe não existe
customer = api("POST", "/api/auth/register", body={"name": "cliente", "email": f"cliente-{stamp}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
for path in ["/api/purchasing/suppliers", "/api/purchasing/lists", "/api/purchasing/lists/1/file", "/api/purchasing/insights",
             "/api/pricing/products", "/api/pricing/recommendations", "/api/pricing/market", "/api/pricing/settings", "/api/research/", "/api/research/setup", "/api/research/coverage"]:
    check("visitante " + path, api("GET", path)[0] == 401)
    check("cliente " + path, api("GET", path, customer)[0] == 403)
public = api("GET", "/api/state/bootstrap")[1]
check("visitante não recebe custo", not any(float(p.get("cost") or 0) > 0 or p.get("boxCost") or p.get("supplier") for p in public["products"]))

# o que cada um enxerga
for role, (_, token) in people.items():
    boot = api("GET", "/api/state/bootstrap", token)[1]
    cost = any(float(p.get("cost") or 0) > 0 for p in boot["products"])
    check(f"{role} vê custo", cost == (role in {A, C, F}), f"-> {cost}")
    others = any(o["userId"] != people[role][0] for o in boot["orders"])
    check(f"{role} vê pedidos de outros", others == (role in {A, O, F, S}) or not api("GET", "/api/orders", owner)[1], f"-> {others}")

# proteção do proprietário e da própria conta
me = api("GET", "/api/auth/me", owner)[1]
owner_id = (me.get("user") or me)["id"]
check("dono não se altera", api("PUT", f"/api/staff/members/{owner_id}", owner, {"role": "support", "reason": "teste"})[0] == 409)
check("admin não gere equipe", api("PUT", f"/api/staff/members/{people[O][0]}", people[A][1], {"role": "owner", "reason": "teste"})[0] == 403)
check("motivo obrigatório", api("PUT", f"/api/staff/members/{people[O][0]}", owner, {"role": "support"})[0] == 400)

# revogação imediata
uid, token = people[O]
check("operação vê pedidos antes", api("GET", "/api/orders/x/history", token)[0] != 403)
check("desativar", api("PUT", f"/api/staff/members/{uid}", owner, {"active": False, "reason": "saiu da empresa"})[0] == 204)
check("token antigo cai na hora", api("GET", "/api/orders/x/history", token)[0] in (401, 403))
again = api("POST", "/api/auth/login", body={"email": f"operation-{stamp}@exemplo.test", "password": "Teste12345"})[1]["token"]
check("novo login vira cliente", api("GET", "/api/orders/x/history", again)[0] == 403)

# permissão individual, independente do nome do papel
uid, token = people[S]
api("PUT", f"/api/staff/members/{uid}", owner, {"permissions": ["orders.view", "coupons.edit"], "reason": "cuida dos cupons"})
check("permissão individual concedida", api("PATCH", "/api/coupons/x/toggle", token)[0] != 403)
check("permissão individual retirada", api("GET", "/api/team/customers", token)[0] == 403)

# auditoria
rows = api("GET", "/api/audit?take=500", owner)[1]
check("auditoria de equipe", any(r["entity"] == "StaffMember" and r["reason"] == "saiu da empresa" for r in rows))
check("auditoria de negados", any(r["result"] == "negado" for r in rows))
text = json.dumps(rows).lower()
check("auditoria sem segredos", not any(w in text for w in ("passwordhash", "teste12345", "11999990000", "bearer ")))

# preço: antes/depois, e disponibilidade
product = next(p for p in api("GET", "/api/products", owner)[1] if p["active"])
pid, price = product["id"], float(product["price"])
check("mudar preço", api("PATCH", f"/api/products/{pid}/pricing", owner, {"price": price + 1, "reason": "custo"})[0] == 200)
rows = api("GET", f"/api/audit?entity=Product&entityId={pid}", owner)[1]
check("auditoria de preço antes/depois", bool(rows) and "Price=" in rows[0]["before"] and "Price=" in rows[0]["after"])

# total mudou: o cliente precisa confirmar
cli = api("POST", "/api/auth/register", body={"name": "Cliente", "email": f"cli-{stamp}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
day = api("GET", "/api/delivery/availability")[1]["days"][1]
body = {"items": [{"productId": pid, "quantity": 2, "label": "1 un"}], "deliveryDate": day.get("date") or day.get("iso"), "deliverySlot": day["slots"][0]["id"], "address": "Rua de Teste, 1", "expectedTotal": 0.01}
code, res = api("POST", "/api/orders", cli, body)
check("total divergente pede confirmação", code == 409 and res["code"] == "total_changed", f"-> {code} {res}")
body["expectedTotal"] = res["total"] if res else 0
code, order = api("POST", "/api/orders", cli, body)
check("confirmado cria o pedido", code == 201, f"-> {code} {order}")
if code == 201:
    oid = order["id"]
    check("aceitar", api("POST", f"/api/orders/{oid}/accept", owner)[0] == 200)
    check("cancelar aceito exige motivo", api("POST", f"/api/orders/{oid}/cancel", owner, {})[0] == 400)
    check("cancelar aceito", api("POST", f"/api/orders/{oid}/cancel", owner, {"reason": "cliente pediu"})[0] in (200, 204))
    hist = api("GET", f"/api/orders/{oid}/history", owner)[1]
    check("histórico com motivo", any("cliente pediu" in (h.get("reason") or "") for h in hist))
    api("DELETE", f"/api/orders/{oid}?reason=teste", owner)
api("PATCH", f"/api/products/{pid}/pricing", owner, {"price": price, "reason": "correcao"})

# limite de pedidos na entrega configurável
api("PUT", "/api/config", owner, {"maxOpenCashOrders": 1})
body.pop("expectedTotal")
first = api("POST", "/api/orders", cli, body)
second = api("POST", "/api/orders", cli, body)
check("limite configurável", first[0] == 201 and second[0] == 422 and second[1]["code"] == "cash_limit", f"-> {first[0]} {second[0]}")
if first[0] == 201:
    api("DELETE", f"/api/orders/{first[1]['id']}?reason=teste", owner)
api("PUT", "/api/config", owner, {"maxOpenCashOrders": 3})

# limpeza: desliga as contas de equipe criadas
for uid, _ in people.values():
    api("PUT", f"/api/staff/members/{uid}", owner, {"active": False, "reason": "fim do teste"})

print(f"{total - len(fails)}/{total} verificações passaram")
for f in fails[:40]:
    print("FALHOU", f)
sys.exit(1 if fails else 0)
