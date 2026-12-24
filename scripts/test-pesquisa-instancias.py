"""Pesquisa de mercado com duas instâncias no mesmo PostgreSQL: o mesmo arquivo, a mesma decisão e o mesmo CSV chegam pelas duas ao mesmo tempo.
Uso: python -X utf8 scripts/test-pesquisa-instancias.py http://localhost:5192 http://localhost:5193   (só local, banco descartável)"""
import json, sys, threading, time, urllib.error, urllib.request
from pesquisa_exemplo import build

BASES = [u.rstrip("/") for u in sys.argv[1:3]]
assert len(BASES) == 2 and all(u.startswith("http://localhost:") for u in BASES), "somente servidor local"
total, fails = 0, []


def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "FALHA ") + name, "" if ok else str(detail)[:400])
    if not ok:
        fails.append(name)


def api(base, method, path, body=None, token=None, raw=None):
    data = raw if raw is not None else json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(base + path, method=method, data=data, headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + token} if token else {})})
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status, json.loads(r.read())
    except urllib.error.HTTPError as e:
        out = e.read()
        return e.code, json.loads(out) if out[:1] == b"{" else {}


def together(calls):
    out, gate = [None] * len(calls), threading.Barrier(len(calls))
    def run(i, call):
        gate.wait(); out[i] = call()
    ts = [threading.Thread(target=run, args=(i, c)) for i, c in enumerate(calls)]
    [t.start() for t in ts]; [t.join() for t in ts]
    return out


A, B = BASES
token = api(A, "POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]  # conta de teste do banco local
products = api(A, "GET", "/api/products", token=token)[1]
chosen = [p for p in products if p["active"] and p["unit"].lower().replace(" ", "") == "1kg"][:15]
prices = {p["id"]: p["price"] for p in products}
code, made = api(A, "POST", "/api/research/", {"model": "custom", "criteria": {"productIds": [p["id"] for p in chosen]}}, token)
rid = made["data"]["ids"][0]
detail = lambda base: api(base, "GET", "/api/research/" + rid, token=token)[1]
request = api(B, "POST", f"/api/research/{rid}/export", {"format": "json"}, token)[1]
check("criada em uma, exportada na outra", request.get("requestId") == rid and len(request["items"]) == 15, request)
base_price = {i["itemId"]: float(i["price"]) for i in detail(A)["items"]}
payload = json.dumps(build(request, "rs_duas", base_price), ensure_ascii=False).encode()
answers = together([lambda b=b: api(b, "POST", f"/api/research/{rid}/result", token=token, raw=payload) for b in BASES * 4])
check("oito envios juntos: um entra", sorted(a[1].get("code") for a in answers) == ["duplicate"] * 7 + ["received"], answers)
for _ in range(120):
    d = detail(B)
    if d["request"]["status"] not in ("received", "processing"):
        break
    time.sleep(0.25)
s = d["summary"]
check("conferida uma vez só", len(d["findings"]) == 32 and len(d["imports"]) == 1 and (s["found"], s["notFound"], s["blocked"], s["ambiguous"]) == (10, 2, 1, 2), (len(d["findings"]), s))
ids = [f["id"] for f in d["findings"] if f["status"] == "pending" and not f["flags"]]
answers = together([lambda b=b: api(b, "POST", f"/api/research/{rid}/decide", {"ids": ids, "action": "accept"}, token) for b in BASES * 3])
refs = [m for m in api(A, "GET", "/api/pricing/market", token=token)[1] if rid in m["source"]]
check("aceite dobrado não repete referência", len(refs) == len(ids) and all(a[0] < 500 for a in answers), (len(refs), len(ids), [a[0] for a in answers]))
one = next(f for f in detail(A)["findings"] if f["status"] in ("pending", "invalid"))
answers = together([lambda b=b, n=n: api(b, "PATCH", f"/api/research/{rid}/findings/{one['id']}", {"version": one["version"], "variety": "teste " + str(n), "reason": "duas pessoas"}, token) for n, b in enumerate(BASES)])
check("duas correções juntas: uma vale, a outra é avisada", sorted(a[0] for a in answers) == [200, 409], answers)
line = f"Loja Dupla;Jundiaí;{chosen[0]['id']};{chosen[0]['name']};;conventional;kg;1;loose;nao;9.90;;;{one['collectedOn']};;visita;;high"
csv = {"csv": "estabelecimento;regiao;produto_id;produto;variedade;classificacao;unidade;quantidade;embalagem;atacado;preco;preco_promo;condicao;data;validade;fonte;evidencia;confianca\n" + line}
answers = together([lambda b=b: api(b, "POST", "/api/pricing/market/import", csv, token) for b in BASES * 3])
check("mesmo CSV pelas duas: uma linha", sum(a[1].get("imported", 0) for a in answers) == 1, answers)
api(A, "PATCH", "/api/research/settings", {"paused": True}, token)
check("pausa vale nas duas", api(B, "POST", "/api/research/", {"model": "full"}, token)[1].get("code") == "paused")
api(B, "PATCH", "/api/research/settings", {"paused": False}, token)
check("nenhum preço de venda mudou", {p["id"]: p["price"] for p in api(B, "GET", "/api/products", token=token)[1]} == prices)
print(f"\n{total - len(fails)}/{total} na pesquisa com duas instâncias")
sys.exit(1 if fails else 0)
