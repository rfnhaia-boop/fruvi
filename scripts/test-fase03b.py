"""Fase 03B por HTTP, em duas instâncias com o mesmo banco DESCARTÁVEL e só dados fictícios.
Uso: python -X utf8 scripts/test-fase03b.py http://localhost:5192 http://localhost:5193"""
import json, sys, time, urllib.error, urllib.request

A = sys.argv[1].rstrip("/")
B = (sys.argv[2] if len(sys.argv) > 2 else sys.argv[1]).rstrip("/")
if not all(u.startswith(("http://localhost", "http://127.0.0.1")) for u in (A, B)):
    sys.exit("Este teste só roda contra servidor local.")


def api(method, path, token=None, body=None, base=A, tries=4):
    req = urllib.request.Request(base + path, method=method, data=json.dumps(body).encode() if body is not None else None)
    req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(req, timeout=30) as res:
            raw = res.read()
            return res.status, json.loads(raw) if raw[:1] in (b"{", b"[") else None
    except urllib.error.HTTPError as e:
        raw = e.read()
        # limite de entradas por minuto (15): espera a janela virar e tenta de novo
        if e.code == 429 and tries > 0:
            time.sleep(int(e.headers.get("Retry-After") or 20))
            return api(method, path, token, body, base, tries - 1)
        return e.code, json.loads(raw) if raw[:1] in (b"{", b"[") else None


total, fails = 0, []


def check(name, ok, detail=""):
    global total
    total += 1
    if not ok:
        fails.append(f"{name} {detail}")


stamp = int(time.time())
owner = api("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]


def member(role):
    email = f"f03b-{role}-{stamp}@exemplo.test"
    uid = api("POST", "/api/auth/register", body={"name": role, "email": email, "password": "Teste12345", "phone": "11999990000"})[1]["user"]["id"]
    api("POST", "/api/team/request", body={"name": role, "email": email, "password": "Teste12345"})
    api("POST", f"/api/team/requests/{uid}", owner, {"approve": True})
    api("PUT", f"/api/staff/members/{uid}", owner, {"role": role, "active": True, "reason": "teste"})
    return uid, email, login(email)


def login(email, password="Teste12345"):
    return api("POST", "/api/auth/login", body={"email": email, "password": password})[1]["token"]


com_id, com_mail, commercial = member("commercial")
op_id, op_mail, operation = member("operation")

PID = "abacaxi-perola"
product = lambda base=B: next(p for p in api("GET", "/api/products", owner, base=base)[1] if p["id"] == PID)
start = product()
fields = ("price", "stockMilli", "trackStock", "active")
snapshot = lambda: {k: product()[k] for k in fields}

# 1. preço e disponibilidade: tudo ou nada, conferindo depois de recarregar na outra instância
before = snapshot()
code, _ = api("PATCH", f"/api/products/{PID}", commercial, {"price": start["price"] + 1, "quantity": 7, "reason": "custo"})
check("comercial com preço + estoque é recusado", code == 403, f"-> {code}")
check("nada foi salvo pela metade", snapshot() == before)
code, _ = api("PATCH", f"/api/products/{PID}", operation, {"price": start["price"] + 1, "quantity": 7, "reason": "custo"})
check("operação com preço + estoque é recusada", code == 403 and snapshot() == before, f"-> {code}")
code, _ = api("PATCH", f"/api/products/{PID}", operation, {"quantity": 7})
check("operação muda só o estoque", code == 200 and snapshot()["stockMilli"] == 7000, f"-> {code}")
code, res = api("PATCH", f"/api/products/{PID}", commercial, {"price": start["price"] + 1})
check("preço à mão pede motivo", code == 400 and res["code"] == "reason_required", f"-> {code}")
code, _ = api("PATCH", f"/api/products/{PID}", commercial, {"price": start["price"] + 1, "reason": "custo"})
check("comercial muda só o preço", code == 200 and snapshot()["price"] == start["price"] + 1, f"-> {code}")
code, _ = api("PATCH", f"/api/products/{PID}", owner, {"price": start["price"], "quantity": 9, "active": True, "reason": "correcao"})
now = snapshot()
check("dono muda os dois juntos", code == 200 and (now["price"], now["stockMilli"]) == (start["price"], 9000), f"-> {code} {now}")

# a mesma brecha pela gravação do cadastro inteiro
full = {k: product()[k] for k in ("id", "name", "category", "unit", "saleMode", "cost", "markupPct", "price", "stock", "imgKey", "active")}
before = snapshot()
for change in ({"stock": full["stock"] + 5}, {"active": False}, {"quantity": 3}):
    code, _ = api("POST", "/api/products", commercial, {**full, **change})
    check(f"cadastro: comercial não muda {list(change)[0]}", code == 403 and snapshot() == before, f"-> {code}")
code, _ = api("POST", "/api/products", commercial, {**full, "note": "nota de teste"})
check("cadastro: comercial muda o texto", code == 200, f"-> {code}")

# cupom: motivo escolhido e auditado
coupon = {"code": f"T{stamp}"[:20], "type": "fixed", "value": 1, "minOrder": 10, "description": "teste", "conditions": "", "expires": ""}
code, res = api("POST", "/api/coupons", commercial, coupon)
check("cupom pede motivo", code == 400 and res["code"] == "reason_required", f"-> {code}")
check("motivo inventado não vale", api("POST", "/api/coupons?reason=qualquer", commercial, coupon)[0] == 400)
check("cupom com motivo", api("POST", "/api/coupons?reason=campanha", commercial, coupon)[0] == 200)
check("pausar cupom pede motivo", api("PATCH", f"/api/coupons/{coupon['code']}/toggle", commercial)[0] == 400)
check("apagar cupom com motivo", api("DELETE", f"/api/coupons/{coupon['code']}?reason=encerramento", commercial)[0] == 204)
rows = api("GET", "/api/audit?entity=Coupon&take=20", owner)[1]
check("auditoria do cupom com motivo", any(r["reason"] == "Encerramento" for r in rows))

# 4. motivo livre é peneirado antes de gravar
leak = "pediu pelo joao.silva@exemplo.test e (11) 98888-7777, CPF 123.456.789-09"
api("PUT", f"/api/staff/members/{com_id}", owner, {"role": "commercial", "active": True, "permissions": ["products.view", "products.edit", "prices.edit", "coupons.edit"], "reason": leak})
text = json.dumps(api("GET", "/api/audit?entity=StaffMember&take=20", owner)[1])
check("auditoria sem dado pessoal", not any(w in text for w in ("joao.silva", "98888", "456.789")) and "[CPF]" in text)

# 3. quanto demora cada tipo de revogação, medido na instância B
HISTORY = "/api/orders/x/history"
observed = {}


def until_refused(token, limit=20):
    t0 = time.time()
    while time.time() - t0 < limit:
        if api("GET", HISTORY, token, base=B)[0] in (401, 403):
            return round(time.time() - t0, 1)
        time.sleep(0.25)
    return None


def measure(name, token, action, limit=20, expected=True):
    check(f"{name}: valia antes", api("GET", HISTORY, token, base=B)[0] not in (401, 403))
    action()
    observed[name] = until_refused(token, limit)
    check(f"{name}: efeito na outra instância", (observed[name] is not None) == expected, f"-> {observed[name]}")


ids = lambda role, perms, **extra: api("PUT", f"/api/staff/members/{op_id}", owner, {"role": role, "permissions": perms, "reason": "teste", **extra})
measure("revogar permissão", operation, lambda: ids("operation", ["products.view"]))
ids("operation", ["orders.view", "orders.operate"], active=True)
operation = login(op_mail)
measure("logout no aparelho (só apaga o token local)", operation, lambda: None, limit=3, expected=False)
measure("sair de todos os aparelhos", operation, lambda: api("POST", "/api/auth/logout-all", operation))
operation = login(op_mail)
measure("troca de senha", operation, lambda: api("POST", "/api/auth/change-password", operation, {"currentPassword": "Teste12345", "newPassword": "Outra12345"}))
operation = login(op_mail, "Outra12345")
measure("desativação", operation, lambda: api("PUT", f"/api/staff/members/{op_id}", owner, {"active": False, "reason": "saiu"}))

api("PUT", f"/api/staff/members/{com_id}", owner, {"active": False, "reason": "fim do teste"})
api("PATCH", f"/api/products/{PID}", owner, {"price": start["price"], "active": start["active"], "reason": "correcao"})

print("Prazo observado na outra instância (segundos; None = continuou valendo):", json.dumps(observed, ensure_ascii=False))
print(f"{total - len(fails)}/{total} verificações passaram")
for f in fails:
    print("FALHOU", f)
sys.exit(1 if fails else 0)
