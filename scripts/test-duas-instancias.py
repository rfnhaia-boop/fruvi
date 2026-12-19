"""Duas instâncias locais no mesmo PostgreSQL: concorrência e queda no meio do envio.
Uso: python scripts/test-duas-instancias.py http://localhost:5192 http://localhost:5193   (a primeira é derrubada no teste)."""
import json, subprocess, sys, threading, time, urllib.request, urllib.error

A, B = sys.argv[1], sys.argv[2]
if not all(u.startswith("http://localhost:") for u in (A, B)):
    sys.exit("Só em servidor local.")
fails = []


def api(base, method, path, token=None, body=None):
    req = urllib.request.Request(base + path, method=method, data=json.dumps(body).encode() if body is not None else None)
    req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            raw = r.read()
            return r.status, json.loads(raw) if raw[:1] in (b"{", b"[") else None
    except urllib.error.HTTPError as e:
        raw = e.read()
        return e.code, json.loads(raw) if raw[:1] == b"{" else None
    except Exception:
        return 0, None  # conexão caiu


def check(name, ok, detail=""):
    print(("PASSOU " if ok else "FALHOU ") + name + (f" ({detail})" if detail else ""))
    if not ok:
        fails.append(name)


def together(*calls):
    out = [None] * len(calls)
    def run(i, c): out[i] = api(*c)
    ts = [threading.Thread(target=run, args=(i, c)) for i, c in enumerate(calls)]
    [t.start() for t in ts]; [t.join() for t in ts]
    return out


stamp = str(int(time.time()))
owner = api(A, "POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
api(A, "PUT", "/api/config", owner, {"maxOpenCashOrders": 20})
days = api(A, "GET", "/api/delivery/availability")[1]["days"]
date = days[1].get("date") or days[1].get("iso")
for sid, cap in (("t-uma", 1), ("t-muitas", 100), ("t-outra", 100)):
    api(A, "POST", "/api/delivery/slots", owner, {"id": sid + stamp, "label": "14h-15h", "name": "Teste", "startHour": 14, "capacity": cap, "cutoffMinutes": 0, "active": True})
pid = next(p["id"] for p in api(A, "GET", "/api/products", owner)[1] if p["active"])
api(A, "PATCH", f"/api/products/{pid}/stock", owner, {"quantity": 1000})
stock = lambda: next(p for p in api(B, "GET", "/api/products", owner)[1] if p["id"] == pid)["stockMilli"]


def customer(n):
    return api(A, "POST", "/api/auth/register", body={"name": "Teste", "email": f"dois-{stamp}-{n}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]


def order(slot, key=None, qty=1):
    return {"items": [{"productId": pid, "quantity": qty, "label": "1 un"}], "deliveryDate": date, "deliverySlot": slot + stamp, "address": "Rua de Teste, 1", "requestKey": key}


c1, c2, c3 = customer(1), customer(2), customer(3)

key = "mesma-tentativa-" + stamp
r = together((A, "POST", "/api/orders", c1, order("t-outra", key)), (B, "POST", "/api/orders", c1, order("t-outra", key)))
ids = {x[1]["id"] for x in r if x[1] and "id" in x[1]}
check("mesmo envio nas duas instâncias gera um pedido", len(ids) == 1 and all(x[0] in (200, 201) for x in r), f"{[x[0] for x in r]}")

r = together((A, "POST", "/api/orders", c2, order("t-uma")), (B, "POST", "/api/orders", c3, order("t-uma")))
check("última vaga disputada: só um entra", sorted(x[0] for x in r) == [201, 422], f"{[x[0] for x in r]}")

before = stock()
api(B, "POST", "/api/orders", c1, order("t-muitas"))
unit = before - stock()
api(A, "PATCH", f"/api/products/{pid}/stock", owner, {"quantity": unit / 1000})
r = together((A, "POST", "/api/orders", c2, order("t-muitas")), (B, "POST", "/api/orders", c3, order("t-muitas")))
check("último estoque disputado: só um entra", sorted(x[0] for x in r) == [201, 400] and stock() == 0, f"{[x[0] for x in r]} resto={stock()}")

# revogar numa instância vale na outra
email = f"dois-{stamp}-equipe@exemplo.test"
reg = api(A, "POST", "/api/auth/register", body={"name": "Equipe", "email": email, "password": "Teste12345", "phone": "11999990000"})[1]
uid = reg["user"]["id"]
api(A, "POST", "/api/team/request", body={"name": "Equipe", "email": email, "password": "Teste12345"})
api(A, "POST", f"/api/team/requests/{uid}", owner, {"approve": True})
staff = api(B, "POST", "/api/auth/login", body={"email": email, "password": "Teste12345"})[1]["token"]
had = api(B, "GET", "/api/orders/x/history", staff)[0]
api(A, "PUT", f"/api/staff/members/{uid}", owner, {"active": False, "reason": "teste"})
now = api(B, "GET", "/api/orders/x/history", staff)[0]
check("revogação numa instância vale na outra na hora", had not in (401, 403) and now in (401, 403), f"antes={had} depois={now}")

# queda no meio do envio
api(A, "PATCH", f"/api/products/{pid}/stock", owner, {"quantity": 1000})
start = stock()
clients = [customer(10 + i) for i in range(4)]
jobs = [(clients[i % 4], f"queda-{stamp}-{i:02d}-xxxxx") for i in range(16)]
results = [None] * len(jobs)
def send(i): results[i] = api(A, "POST", "/api/orders", jobs[i][0], order("t-muitas", jobs[i][1]))
threads = [threading.Thread(target=send, args=(i,)) for i in range(len(jobs))]
port = A.rsplit(":", 1)[1]
# derruba assim que o primeiro pedido aparecer gravado, com os outros ainda na fila
kill = subprocess.Popen(["powershell", "-NoProfile", "-Command", f"$p=(Get-NetTCPConnection -LocalPort {port} -State Listen).OwningProcess | Select-Object -First 1; 'pronto'; $null=[Console]::In.ReadLine(); Stop-Process -Id $p -Force"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
kill.stdout.readline()
[t.start() for t in threads]
while all(x is None for x in results):
    time.sleep(0.002)
kill.stdin.write("\n"); kill.stdin.flush(); kill.wait()
[t.join() for t in threads]
answered = sum(1 for x in results if x and x[0] == 201)
dropped = sum(1 for x in results if not x or x[0] == 0)


def of_test():
    mine = []
    for c in clients:
        mine += api(B, "GET", "/api/orders", c)[1]
    return mine


time.sleep(2)
saved = of_test()
print(f"  antes da queda: {answered} confirmados, {dropped} sem resposta, {len(saved)} gravados")
check("a queda pegou pedidos no meio", dropped > 0, f"{dropped} sem resposta")
check("nenhum pedido pela metade", all(o["lineItems"] for o in saved))
check("estoque bate com os pedidos gravados", start - stock() == unit * len(saved), f"baixou={start - stock()} esperado={unit * len(saved)}")
# o app reenvia com o mesmo código para a instância que ficou
again = [api(B, "POST", "/api/orders", c, order("t-muitas", k))[0] for c, k in jobs]
final = of_test()
check("reenvio completa sem duplicar", len(final) == len(jobs) and all(x in (200, 201) for x in again), f"{len(final)} de {len(jobs)}")
check("estoque certo depois do reenvio", start - stock() == unit * len(jobs))

print(f"\n{'TUDO PASSOU' if not fails else str(len(fails)) + ' FALHARAM'}")
sys.exit(1 if fails else 0)
