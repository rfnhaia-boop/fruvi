"""Regras de venda de 23/12/2026 de fora do sistema: 20% em tudo que se vende, pedido mínimo e cupom por valor.
Uso: python -X utf8 scripts/test-regras-casa.py http://localhost:5191   (só servidor local, banco descartável e novo)"""
import json, random, sys, uuid, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor
BASE = sys.argv[1].rstrip("/")
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")
fails, total, ip = [], 0, 0
def api(m, p, t=None, b=None):
    global ip; ip += 1
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": f"10.7.{ip // 200 % 250}.{ip % 200 + 1}"})
    if t: r.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw, c = x.read(), x.status
    except urllib.error.HTTPError as e: raw, c = e.read(), e.code
    return c, json.loads(raw) if raw[:1] in (b"{", b"[") else raw[:200].decode("utf8", "ignore")
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:500]}"))
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
def A(m, p, b=None):
    if b is not None and "/api/products/" in p: b = {**b, "reason": "outro"}  # toda mudança de preço pede o motivo
    return api(m, p, adm, b)
def cliente(): return api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": f"rc-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})[1]["token"]
dias = api("GET", "/api/delivery/availability")[1]["days"]
for s in dias[0]["slots"]: A("POST", "/api/delivery/slots", {"id": s["id"], "label": s["label"], "capacity": 500})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in reversed(dias) for s in d["slots"] if s["open"])
boot = lambda: A("GET", "/api/state/bootstrap")[1]
b = boot()
for c in b["campaigns"]:
    if c["active"]: A("PATCH", f"/api/campaigns/{c['id']}/toggle")
def compra(tok, itens, cupom=None, forma="none"): return api("POST", "/api/orders", tok, dict(items=[dict(productId=p["id"], label=p["unit"], quantity=q) for p, q in itens], paymentMethod=forma, customerName="Cliente Teste", couponCode=cupom, requestKey=uuid.uuid4().hex, **vaga))

print("== 20% em tudo que se vende")
baixos = [p["id"] for p in b["products"] if p["cost"] > 0 and p["price"] > 0 and (p["price"] - p["cost"]) / p["price"] < .2 - 1e-9]
check(f"nenhum dos {len(b['products'])} produtos começa abaixo de 20%", not baixos, baixos)
p = next(x for x in b["products"] if x["active"] and x["cost"] > 2 and x["unit"] == "1 kg"); custo = p["cost"]
ler = lambda: next(x for x in boot()["products"] if x["id"] == p["id"])
for nome, metodo, rota, corpo in (("ficha do produto", "PATCH", f"/api/products/{p['id']}", {"price": round(custo * 1.03, 2)}), ("tabela de preços", "PATCH", f"/api/products/{p['id']}/pricing", {"cost": custo, "markupPct": 3}), ("acréscimo geral", "POST", "/api/products/apply-markup", {"globalMarkupPct": 3})):
    c, x = A(metodo, rota, corpo); agora = ler()["price"]
    check(f"3% de ganho pela {nome} não passa ({'recusado: ' + str(x.get('error'))[:60] if c >= 400 else 'sobe para o mínimo'}; custo R$ {custo:.2f}, venda R$ {agora:.2f})", (agora - custo) / agora >= .2 - 1e-9 and (x.get('code') if isinstance(x, dict) else '') != 'reason_required', (c, x))
A("PATCH", f"/api/products/{p['id']}", {"price": round(custo * 1.5, 2)}); A("PATCH", f"/api/products/{p['id']}", {"cost": round(custo * 1.4, 2)}); n = ler()
check("custo novo gravado", abs(n["cost"] - round(custo * 1.4, 2)) < .011, n)
check("custo que sobe leva o preço junto", (n["price"] - n["cost"]) / n["price"] >= .2 - 1e-9, n)
A("PATCH", f"/api/products/{p['id']}", {"cost": custo}); A("PATCH", f"/api/products/{p['id']}", {"price": round(custo * 1.5, 2)})
A("PUT", "/api/config", {"globalMarkupPct": 50})

print("== pedido mínimo")
b = boot(); cfg = b["config"]; ativos = [x for x in b["products"] if x["active"] and x["cost"] > 0 and x["price"] < 40]
for x in ativos: A("PATCH", f"/api/products/{x['id']}/stock", {"quantity": 900})
# metade com o preço da regra dos 35% sobre a tabela (custo × 1,5) e metade já perto da trava (custo × 1,3)
for i, x in enumerate(ativos): x["price"] = round(x["cost"] * (1.5 if i % 2 else 1.3), 2); A("PATCH", f"/api/products/{x['id']}", {"price": x["price"]})
gravado = {x["id"]: x["price"] for x in boot()["products"]}; check("preços do cenário gravados", all(abs(gravado[x["id"]] - x["price"]) < .011 for x in ativos))
check("mínimo de R$ 80 e entrega grátis em R$ 150", (cfg["minOrderValue"], cfg["minOrderForFreeShipping"]) == (80, 150), cfg)
um = min(ativos, key=lambda x: abs(x["price"] - 8)); tok = cliente()
q = 1
while (q + 1) * um["price"] < 80: q += 1
c, x = compra(tok, [(um, q)]); check(f"sacola de R$ {q * um['price']:.2f} é recusada e diz quanto falta", c == 422 and x.get("code") == "min_order" and "Faltam" in x["error"], (c, x))
c, x = compra(tok, [(um, q + 1)]); check(f"sacola de R$ {(q + 1) * um['price']:.2f} é aceita e paga entrega", c in (200, 201) and x["deliveryFee"] == 15, (c, x))
with ThreadPoolExecutor(8) as ex: r = list(ex.map(lambda _: compra(tok, [(um, 1)])[0], range(16)))
check("dezesseis tentativas ao mesmo tempo abaixo do mínimo: nenhuma passa", set(r) == {422}, r)

print("== cupom por valor e 20% no pedido")
cup = {c["code"]: c for c in b["coupons"]}
check("5% em R$ 150, 10% em R$ 250 e 15% em R$ 400", [cup[k]["minOrder"] for k in ("CUPOM5", "CUPOM10", "CUPOM15")] == [150, 250, 400], cup.keys())
r = random.Random(7); piores, erros, feitos = [], [], 0; custos = {x["id"]: x["cost"] for x in b["products"]}
def sacola(alvo):
    itens, soma = {}, 0
    while soma < alvo:
        x = r.choice(ativos); itens[x["id"]] = itens.get(x["id"], 0) + 1; soma += x["price"]
    return [(next(y for y in ativos if y["id"] == k), v) for k, v in itens.items()]
A("POST", "/api/campaigns", dict(id="rc-camp", eyebrow="x", title="Tudo com 15%", subtitle="x", cta="x", active=True, discountPct=15, productIds=[x["id"] for x in r.sample(ativos, len(ativos) // 2)])); A("PUT", "/api/config", {"autoDiscountPct": 5})
for i in range(60):
    if i % 3 == 0: tok = cliente()
    k, alvo = r.choice([("CUPOM5", 155), ("CUPOM10", 260), ("CUPOM15", 410), (None, 90)]); itens = sacola(alvo * r.uniform(1, 1.3)); c, o = compra(tok, itens, k)
    if c == 422 and o.get("code") == "min_order": continue
    if c not in (200, 201): erros.append((k, c, o)); continue
    feitos += 1; custo_ = sum(custos[p_["id"]] * q_ for p_, q_ in itens); bens = o["total"] - o["deliveryFee"]; piores.append(((bens - custo_) / bens, k, round(bens, 2)))
check(f"{feitos} pedidos com promoção, desconto automático e cupom juntos: o que menos deixou foi {min(piores)[0] * 100:.1f}%", feitos >= 55 and min(piores)[0] >= .2 - .0005, (sorted(piores)[:3], erros[:2]))
c, o = compra(cliente(), sacola(160)[:0] or [(um, int(155 / um["price"]) + 1)], "CUPOM15"); check("cupom de 15% não entra em pedido de R$ 155", c >= 400 or not o.get("couponDiscount"), (c, o))
A("PUT", "/api/config", {"autoDiscountPct": 0}); A("DELETE", "/api/campaigns/rc-camp")
print(f"\n{total - len(fails)}/{total}"); sys.exit(1 if fails else 0)
