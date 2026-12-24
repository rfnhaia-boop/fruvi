"""Fase 04F: caminhos de dinheiro e exceções do checkout, conferidos de fora do sistema.
Uso: python scripts/test-auditoria-fluxo.py http://localhost:5191   (só servidor local de teste, pagamento simulado)"""
import json, sys, time, uuid, urllib.request, urllib.error

BASE = sys.argv[1]
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")
fails, total = [], 0

def api(method, path, token=None, body=None):
    for _ in range(4):
        req = urllib.request.Request(BASE + path, method=method, data=json.dumps(body).encode() if body is not None else None, headers={"Content-Type": "application/json"})
        if token: req.add_header("Authorization", "Bearer " + token)
        try:
            with urllib.request.urlopen(req, timeout=60) as r: raw, code = r.read(), r.status
        except urllib.error.HTTPError as e:
            raw, code = e.read(), e.code
            if code == 429: time.sleep(20); continue
        return code, json.loads(raw) if raw[:1] in (b"{", b"[") else None
    return 429, None

def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "ERRO ") + name + ("" if ok else f"  → {str(detail)[:260]}"))
    if not ok: fails.append(name)

adm = api("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
def cliente():
    return api("POST", "/api/auth/register", body={"name": "Cliente Teste", "email": f"aud-{uuid.uuid4().hex[:10]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
c1 = cliente()
pol = api("GET", "/api/purchasing/policy", adm)[1]
api("PATCH", "/api/purchasing/policy", adm, {"version": pol["version"], "pixFeePct": 1, "cardFeePct": 5, "cashFeePct": 0, "taxPct": 0, "packagingPerOrder": 0, "logisticsPerOrder": 0, "otherCostPerUnit": 0})
boot = api("GET", "/api/state/bootstrap", adm)[1]
kg = [p for p in boot["products"] if p.get("active") and p["unit"] == "1 kg" and p.get("cost", 0) > 0]
A, B, C = kg[0], kg[1], kg[2]
def vaga():
    for d in reversed(api("GET", "/api/delivery/availability")[1]["days"]):
        for s in d["slots"]:
            if s["open"]: return {"deliveryDate": d["date"], "deliverySlot": s["id"]}
def pedido(tok, itens, metodo="pix", **mais):
    return api("POST", "/api/orders", tok, {"items": [{"productId": i, "quantity": q, "label": l} for i, q, l in itens], "paymentMethod": metodo, "customerName": "Cliente Teste", **vaga(), **mais})
def pagar(tok, o, status="approved", valor=None):
    api("POST", f"/api/orders/{o['id']}/pay", tok, {"method": "pix"})
    return api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": status, **({"amount": valor} if valor else {})})
caixa = lambda: api("GET", "/api/finance/overview?range=today", adm)[1]["cash"]
perto = lambda a, b: abs(a - b) < 0.005

# ---------- caixa: dinheiro que volta tem de aparecer como devolvido
a0 = caixa(); _, o = pedido(c1, [(A["id"], 2, "1 kg")]); pagar(c1, o); a1 = caixa()
check("caixa: pagamento entra uma vez", perto(a1["received"] - a0["received"], o["total"]), (a0, a1))
api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "refunded"}); a2 = caixa()
check("caixa: estorno do provedor sai do caixa", perto(a2["returned"] - a1["returned"], o["total"]), (o["total"], a1, a2))
api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "refunded"})
check("caixa: aviso de estorno repetido não conta duas vezes", caixa()["returned"] == a2["returned"])
_, o = pedido(c1, [(A["id"], 1, "1 kg")]); pagar(c1, o); b1 = caixa()
code, _ = api("POST", f"/api/orders/{o['id']}/cancel", adm, {"reason": "cliente desistiu"})
if code >= 400: code, _ = api("PATCH", f"/api/orders/{o['id']}/reject", adm, {"reason": "cliente desistiu"})
b2 = caixa()
check("caixa: cancelado depois de pago fica a devolver", perto(b2["toReturn"] - b1["toReturn"], o["total"]), (code, b1, b2))
issue = next((i for i in api("GET", "/api/finance/issues?status=open", adm)[1] if i["orderId"] == o["id"]), None)
if issue: api("POST", f"/api/finance/issues/{issue['id']}/resolve", adm, {"resolution": "devolvido por Pix de teste"})
b3 = caixa()
check("caixa: devolução do cancelado sai do caixa", perto(b3["returned"] - b2["returned"], o["total"]) and perto(b3["toReturn"], b1["toReturn"]), (o["total"], b2, b3))
api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "refunded"})
check("caixa: o mesmo dinheiro não sai de novo quando o provedor avisa", caixa()["returned"] == b3["returned"], (b3, caixa()))
_, o = pedido(c1, [(A["id"], 3, "1 kg")]); pagar(c1, o); d1 = caixa()
_, r = api("POST", "/api/finance/returns", adm, {"orderId": o["id"], "amount": 1.5, "note": "veio amassada", "requestKey": uuid.uuid4().hex})
api("PATCH", f"/api/finance/returns/{r['id']}", adm, {"state": "done", "note": "pix feito"}); d2 = caixa()
check("caixa: devolução parcial sai pelo valor dela", perto(d2["returned"] - d1["returned"], 1.5), (d1, d2))

# ---------- porções: preço e custo por porção
def muda(p, **k):
    b = dict(id=p["id"], name=p["name"], category=p["category"], unit=p["unit"], saleMode=p.get("saleMode", "kg"), cost=p["cost"], markupPct=p["markupPct"], price=p["price"], stock=p["stock"], imgKey=p.get("imgKey"), active=True, reason="correcao"); b.update(k)
    return api("POST", "/api/products", adm, b)
code, x = muda(B, unit="2 kg", cost=10, markupPct=60, price=16)
_, o = pedido(c1, [(B["id"], 1, "4 kg")], "none")
check("4 kg de um produto de 2 kg custa quase duas unidades, não quatro", o and 28 <= o["lineItems"][0]["unitPrice"] <= 32, (code, o and o.get("lineItems") or o))
code, x = muda(C, unit="500g", cost=5, markupPct=80, price=9)
_, o = pedido(c1, [(C["id"], 1, "2× 500g")], "none")
det = api("GET", f"/api/finance/orders/{o['id']}", adm)[1] if o and "id" in o else None
check("2× 500g consome duas unidades de custo", det and perto(det["items"][0]["cost"], 10), det and det["items"][0])
muda(B); muda(C)

# ---------- exceções do checkout
c2 = cliente()
api("POST", "/api/coupons", adm, dict(code="VENCIDO1", type="pct", value=10, minOrder=0, description="teste", conditions="", expires="2020-01-01", reason="campanha"))
_, o = pedido(c2, [(A["id"], 2, "1 kg")], "none", couponCode="VENCIDO1")
check("cupom com data vencida não vale", o.get("couponDiscount") == 0, o)
code, o = pedido(c2, [(A["id"], 1, "1 kg")], "none", expectedTotal=0.5)
check("preço que subiu na sacola pede confirmação", code == 409 and o["code"] == "total_changed", (code, o))
antes = {k: A[k] for k in ("price",)}
api("PATCH", f"/api/products/{A['id']}/stock", adm, {"quantity": 1})
code, o = pedido(c2, [(A["id"], 5, "1 kg")], "none"); check("estoque insuficiente recusa e diz quanto resta", code == 400 and "Restam" in o["error"], (code, o))
api("PATCH", f"/api/products/{A['id']}/stock", adm, {"quantity": None})
code, o = pedido(c2, [("nao-existe", 1, "1 kg")], "none"); check("produto indisponível é apontado", code == 400 and o["unavailable"], (code, o))
code, o = pedido(c2, [(A["id"], 1, "1 kg")], "none", lat=-22.9, lng=-43.2); check("endereço fora da área é recusado", code == 422 and o["code"] == "delivery_zone", (code, o))
chave = uuid.uuid4().hex; _, p1 = pedido(c2, [(A["id"], 1, "1 kg")], "none", requestKey=chave); _, p2 = pedido(c2, [(A["id"], 1, "1 kg")], "none", requestKey=chave)
check("resposta perdida: repetir o envio não duplica", p1["id"] == p2["id"], (p1, p2))
_, o = pedido(c2, [(A["id"], 1, "1 kg")]); _, r = pagar(c2, o, "rejected"); st = api("GET", f"/api/orders/{o['id']}/payment", c2)[1]
check("Pix recusado não aparece como pago", st["status"] != "paid", st)
_, o = pedido(c2, [(A["id"], 1, "1 kg")]); pagar(c2, o, "approved", 0.01); st = api("GET", f"/api/orders/{o['id']}/payment", c2)[1]
check("valor menor não confirma o pagamento", st["status"] == "pending", st)
# ---------- o que ainda não foi lançado não sai para a loja
code, novo = api("POST", "/api/catalog/drafts", adm, {"name": "Fruta Secreta " + uuid.uuid4().hex[:5], "unit": "1 kg", "saleMode": "kg", "category": A["category"]})
api("POST", "/api/campaigns", adm, dict(id="aud-futura", eyebrow="x", title="Campanha futura", subtitle="x", cta="x", active=False, discountPct=30, productIds=[A["id"]]))
visto = api("GET", "/api/state/bootstrap")[1]; txt = json.dumps(visto) + json.dumps(api("GET", "/api/products")[1]) + json.dumps(api("GET", "/api/campaigns")[1]); interno = json.dumps(api("GET", "/api/state/bootstrap", adm)[1])
check("produto em rascunho e campanha futura só aparecem para a equipe", code < 300 and "Fruta Secreta" not in txt and "aud-futura" not in txt and "Fruta Secreta" in interno and "aud-futura" in interno, (code, novo, "Fruta Secreta" in txt, "aud-futura" in txt))
check("produto pausado continua chegando (aparece em pedido antigo)", any(not p["active"] for p in visto["products"]))
print(f"\n{total - len(fails)}/{total} no fluxo auditado"); sys.exit(1 if fails else 0)
