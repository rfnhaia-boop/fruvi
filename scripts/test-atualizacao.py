"""Fase 04F: a versão publicada cria a loja e os pedidos; a versão nova sobe em cima do mesmo banco e nada pode mudar.
Uso: python -X utf8 scripts/test-atualizacao.py <pasta da API antiga> <raiz antiga> <pasta da API nova> <porta> sq|pg:<banco> <pasta de trabalho> [contêiner do banco]"""
import hashlib, json, os, sqlite3, subprocess, sys, time, uuid, urllib.request, urllib.error
from decimal import Decimal as D
velha, raiz_velha, nova, porta, banco, pasta = sys.argv[1:7]; cont = sys.argv[7] if len(sys.argv) > 7 else "fruvi-f04f-pg"; BASE = f"http://localhost:{porta}"; raiz_nova = os.path.abspath("backend/src/Fruvi.Api")
os.makedirs(pasta, exist_ok=True); falhas, total = [], 0
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:400]}"), flush=True); ok or falhas.append(n)
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + t} if t else {})})
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return {"erro": e.code, "corpo": e.read()[:200].decode("utf8", "ignore")}
def sobe(dll, raiz, nome):
    env = {**os.environ, "ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": BASE, "Push__PollSeconds": "600", "ASPNETCORE_STATICWEBASSETS": pasta + "/nao-existe.json", "Storage__MediaDir": pasta + "/midia"}
    if banco == "sq": env["Storage__DataDir"] = pasta + "/dados"; os.makedirs(pasta + "/dados", exist_ok=True)
    else: env["ConnectionStrings__Postgres"] = f"Host=127.0.0.1;Port=55439;Database={banco[3:]};Username=postgres;Password=descartavel"
    log = open(f"{pasta}/{nome}.txt", "w"); t = time.time(); p = subprocess.Popen(["dotnet", dll + "/Fruvi.Api.dll", "--contentRoot", raiz], cwd=raiz, env=env, stdout=log, stderr=log)
    for _ in range(240):
        assert p.poll() is None, open(f"{pasta}/{nome}.txt").read()[-1500:]
        try: urllib.request.urlopen(BASE + "/health", timeout=2); break
        except Exception: time.sleep(.25)
    return p, time.time() - t
def desce(p): p.terminate(); p.wait(20)
def sql(q):
    if banco == "sq":
        with sqlite3.connect(pasta + "/dados/fruvi.db") as c: return [tuple(map(str, l)) for l in c.execute(q)]
    r = subprocess.run(["docker", "exec", "-i", cont, "psql", "-U", "postgres", "-d", banco[3:], "-At", "-F", "|", "-v", "ON_ERROR_STOP=1"], input=q, capture_output=True, text=True, encoding="utf8"); assert r.returncode == 0, r.stderr; return [tuple(l.split("|")) for l in r.stdout.splitlines()]
def foto(adm):  # o que não pode mudar com a atualização
    ped = sorted(((o["id"], str(D(str(o["total"]))), o.get("paymentStatus"), o.get("stage"), sorted((l["productId"], l["quantity"], l["unitPrice"]) for l in o["lineItems"])) for o in api("GET", "/api/orders", adm)), key=str); pr = sorted((p["id"], p["name"], p["price"], p.get("cost"), p["stock"], p["active"]) for p in api("GET", "/api/products", adm))
    return {"pedidos": ped, "produtos": pr, "cupons": sorted((c["code"], c["value"]) for c in api("GET", "/api/coupons", adm)), "campanhas": sorted((c["id"], c["title"], c["active"]) for c in api("GET", "/api/campaigns", adm))}
entra = lambda: api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"}).get("token")
p, t = sobe(velha, raiz_velha, "antiga"); print(f"versão publicada no ar em {t:.1f} s")
try:
    adm = entra(); mail = f"velho-{uuid.uuid4().hex[:6]}@exemplo.test"; cli = api("POST", "/api/auth/register", None, {"name": "Cliente Antigo", "email": mail, "password": "Teste12345", "phone": "11999990000"})["token"]
    api("POST", "/api/profile/addresses", cli, {"label": "Casa", "street": "Rua Um, 10", "neighborhood": "Centro", "isDefault": True}); vagas = [{"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in api("GET", "/api/delivery/availability")["days"] for s in d["slots"] if s["open"]]; ps = [x for x in api("GET", "/api/products") if x["active"] and x["stock"] > 5]
    for i in range(12):
        o = api("POST", "/api/orders", cli, {"items": [{"productId": x["id"], "quantity": 1 + i % 3, "label": x["unit"]} for x in ps[i:i + 3]], "paymentMethod": "pix", "customerName": "Cliente Antigo", "address": "Rua Um, 10", "requestKey": uuid.uuid4().hex, **vagas[i % len(vagas)]}); assert "id" in o, o
        if i % 4: api("POST", f"/api/orders/{o['id']}/pay", cli, {"method": "pix"}); api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "approved"})
        if i % 4 > 1: api("POST", f"/api/orders/{o['id']}/accept", adm)
    api("POST", "/api/coupons", adm, {"code": "VELHO10", "type": "pct", "value": 10, "minOrder": 0, "description": "Cupom antigo", "expires": "2027-12-31"})
    # um produto com 5% de ganho, como podia ficar antes da trava de 20%
    magro = next(x for x in api("GET", "/api/products", adm) if x["active"] and (x.get("cost") or 0) > 2 and x["id"] not in {y["id"] for y in ps[:14]}); api("PATCH", f"/api/products/{magro['id']}/pricing", adm, {"price": round(magro["cost"] * 1.05, 2), "reason": "outro"}); antes = foto(adm); print({k: len(v) for k, v in antes.items()})
finally: desce(p)
if banco == "sq":
    import shutil; shutil.copy(pasta + "/dados/fruvi.db", pasta + "/antes.db")
p, t = sobe(nova, raiz_nova, "nova"); print(f"versão nova subiu em cima do banco antigo em {t:.1f} s")
try:
    adm = entra(); check("o dono entra com a mesma senha", bool(adm)); check("o cliente entra com a mesma senha", "token" in api("POST", "/api/auth/login", None, {"email": mail, "password": "Teste12345"})); depois = foto(adm)
    # regras da casa (23/12/2026): só o produto magro sobe, e só até os 20%; cupom aberto passa a valer a partir de R$ 150 e entram os três por valor
    piso = lambda c: float((D(str(c)) / D("0.8") * 100).to_integral_value(rounding="ROUND_CEILING") / 100); sobe_ = [(a, b) for a, b in zip(antes["produtos"], depois["produtos"]) if a != b]
    check("só o produto abaixo de 20% mudou de preço, e parou nos 20%", [(a[0], b[2]) for a, b in sobe_] == [(magro["id"], piso(magro["cost"]))], sobe_)
    velhos = {c for c, _ in antes["cupons"]}; agora = {c["code"]: c for c in api("GET", "/api/coupons", adm)}
    check("nenhum cupom antigo sumiu nem mudou de valor", all((c, v) in depois["cupons"] for c, v in antes["cupons"]), depois["cupons"]); check("entraram só os três cupons por valor", set(agora) - velhos == {"CUPOM5", "CUPOM10", "CUPOM15"}, set(agora) - velhos)
    check("cupom aberto ligado pede R$ 150 ou mais", all(c["minOrder"] >= 150 for c in agora.values() if c["active"] and not c.get("userId")), [(c["code"], c["minOrder"]) for c in agora.values() if c["active"]])
    for k in ("pedidos", "campanhas"): check(f"{k}: iguais depois de atualizar ({len(antes[k])})", antes[k] == depois[k], [x for x in zip(antes[k], depois[k]) if x[0] != x[1]][:2])
    check("a sessão antiga do cliente continua valendo", len(api("GET", "/api/orders", cli)) == 12, api("GET", "/api/orders", cli)); fin = api("GET", "/api/finance/overview?range=30d", adm); check("o financeiro novo abre com os pedidos antigos", "statement" in fin, fin); print("     vendas do banco antigo no financeiro novo:", fin.get("orders"), fin.get("revenue"), "| custo desconhecido:", (fin.get("statement") or {}).get("cogs"))
    soma = sum(D(o[1]) for o in depois["pedidos"] if o[2] in ("paid", "approved")); check("faturamento novo = pedidos antigos pagos", abs(D(str(fin.get("revenue"))) - soma) < D("0.01"), (fin.get("revenue"), str(soma)))
    o = api("POST", "/api/orders", cli, {"items": [{"productId": ps[0]["id"], "quantity": int(80 / ps[0]["price"]) + 1, "label": ps[0]["unit"]}], "paymentMethod": "pix", "customerName": "Cliente Antigo", "address": "Rua Um, 10", "requestKey": uuid.uuid4().hex, **vagas[-1]}); check("cliente antigo compra na versão nova", "id" in o, o); final = foto(adm)
finally: desce(p)
hist = sql('select "MigrationId" from "__EFMigrationsHistory" order by 1'); print("     migrações aplicadas:", len(hist)); arquivos = [f for f in os.listdir(f"backend/src/Fruvi.Infrastructure/Persistence/Migrations/{'Sqlite' if banco == 'sq' else 'Postgres'}") if f[:4] == "2026" and "Designer" not in f]; check("todas as migrações entraram, uma vez cada", len(hist) == len(set(hist)) == len(arquivos), (hist, arquivos))
p, t = sobe(nova, raiz_nova, "reinicio"); print(f"reinício em {t:.1f} s")
try: check("reiniciar não muda nem recria dado", foto(entra()) == final); check("reiniciar não aplica migração de novo", len(sql('select 1 from "__EFMigrationsHistory"')) == len(hist))
finally: desce(p)
if banco == "sq":
    check("integridade do arquivo", sql("pragma integrity_check") == [("ok",)]); check("nenhuma ligação quebrada", not sql("pragma foreign_key_check"), sql("pragma foreign_key_check")[:3]); print("     tabelas:", sql("select count(*) from sqlite_master where type='table'")[0][0], "índices:", sql("select count(*) from sqlite_master where type='index'")[0][0])
else:
    ruim = sql("select table_name, column_name, data_type from information_schema.columns where table_schema='public' and data_type in ('real','double precision')"); print("     colunas de ponto flutuante:", ruim); check("dinheiro nunca em ponto flutuante", not [c for c in ruim if any(k in c[1] for k in ("Price", "Total", "Cost", "Amount", "Fee"))], ruim)
    print("     tipos de dinheiro:", sql("select data_type||'('||coalesce(numeric_precision::text,'')||','||coalesce(numeric_scale::text,'')||')', count(*) from information_schema.columns where table_schema='public' and data_type='numeric' group by 1")); print("     tabelas:", sql("select count(*) from information_schema.tables where table_schema='public'")[0][0], "índices:", sql("select count(*) from pg_indexes where schemaname='public'")[0][0], "inválidos:", sql("select count(*) from pg_index where not indisvalid")[0][0])
check("nenhum item sem pedido", sql('select count(*) from "OrderLineItems" i where not exists (select 1 from "Orders" o where o."Id" = i."OrderId")')[0][0] == "0"); check("nenhum e-mail repetido", not sql('select lower("Email") from "UserProfiles" where "Email" <> \'\' group by 1 having count(*) > 1')); check("nenhum pedido com a mesma chave", not sql('select "UserId", "RequestKey" from "Orders" where "RequestKey" <> \'\' group by 1, 2 having count(*) > 1'))
print(f"\n{total - len(falhas)}/{total} na atualização ({banco[:2]})"); sys.exit(1 if falhas else 0)
