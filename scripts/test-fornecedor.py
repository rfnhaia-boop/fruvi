"""Central do fornecedor pela API e no navegador (Chromium, tela de celular). Só em servidor local, com banco descartável.
Precisa de: pip install playwright && playwright install chromium
Uso: python -X utf8 scripts/test-fornecedor.py http://localhost:5193 [pasta-para-prints]
Com SO_MONTAR=1 só cria o fornecedor, os clientes e os pedidos fictícios, e mostra o acesso de teste."""
import datetime as dt, json, os, re, sys, time, urllib.error, urllib.request

BASE = sys.argv[1].rstrip("/")
PRINTS = sys.argv[2] if len(sys.argv) > 2 else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
total, fails = 0, []
run = str(int(time.time()))
SENHA = "Teste12345"  # só para contas fictícias deste teste


def api(method, path, token=None, body=None):
    req = urllib.request.Request(BASE + path, method=method, data=json.dumps(body).encode() if body is not None else None)
    req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    for _ in range(3):
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                raw = r.read()
                return r.status, json.loads(raw) if raw[:1] in (b"{", b"[") else None
        except urllib.error.HTTPError as e:
            if e.code == 429:
                time.sleep(20)
                continue
            raw = e.read()
            return e.code, json.loads(raw) if raw[:1] == b"{" else None
    return 429, None


def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "FALHA ") + name, "" if ok else str(detail)[:400])
    if not ok:
        fails.append(name)


dono = api("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]  # conta de teste do banco local


def conta(nome, email):
    code, r = api("POST", "/api/auth/register", body={"name": nome, "email": email, "password": SENHA, "phone": "11999990000"})
    assert code in (200, 201), (code, r)
    return r["token"]


CLIENTES = [("Marina Souza", "Rua das Laranjeiras, 120", "Vila Arens"), ("Renato Alves", "Av. dos Ipês, 88", "Anhangabaú"), ("Sílvia Prado", "Rua do Pomar, 301", "Eloy Chaves"),
            ("Otávio Reis", "Rua Nova, 45", "Jardim Bonfiglioli"), ("Lívia Campos", "Rua do Sol, 210", "Centro"), ("Bruno Teles", "Rua das Mangueiras, 77", "Vila Rami")]
email = f"fornecedor-{run}@exemplo.test"
loja = {p["id"]: p for p in api("GET", "/api/products", dono)[1]}
bons = [p for p in loja.values() if p.get("active") and p.get("cost", 0) > 0 and (not p.get("trackStock") or p.get("stockMilli", 0) > 40000)]
preferidos = [loja[i] for i in ("banana-prata", "tomate-italiano", "ovos", "batata-comum", "manga-palmer", "alface-crespa", "cenoura", "limao") if i in loja and loja[i] in bons]
cesta = (preferidos + [p for p in bons if p not in preferidos])[:8]
abertos = [d for d in api("GET", "/api/delivery/availability")[1]["days"] if any(s.get("open") for s in d["slots"])]
dia, outro_dia = abertos[:2]
clientes = []


def cliente(i):
    while len(clientes) <= i:
        nome, rua, bairro = CLIENTES[len(clientes)]
        t = conta(nome, f"cliente-{len(clientes)}-{run}@exemplo.test")
        code, r = api("POST", "/api/profile/addresses", t, {"label": "Casa", "street": rua, "complement": "casa 3", "neighborhood": bairro, "placeType": "casa", "isDefault": True})
        assert code in (200, 201), (code, r)
        clientes.append(t)
    return clientes[i]


def pedido(i, itens, vizinho=False, cedo=True, nota="", recado="", quando=None):
    quando = quando or dia
    nome, rua, bairro = CLIENTES[i]
    code, r = api("POST", "/api/orders", cliente(i), {"items": [{"productId": cesta[k]["id"], "quantity": q, "label": cesta[k]["unit"], "note": recado if j == 0 else ""} for j, (k, q) in enumerate(itens)],
                  "customerName": nome, "address": f"{rua} · casa 3 · {bairro}", "deliveryDate": quando["date"], "deliverySlot": next(s for s in quando["slots"] if s.get("open"))["id"], "allowEarlyDelivery": cedo, "neighborOk": vizinho, "note": nota})
    assert code in (200, 201), (code, r)
    return r["id"], r["total"]


code, forn = api("POST", "/api/purchasing/suppliers", dono, {"name": f"Fornecedor Teste {run}"})
assert code == 200, (code, forn)
parceiro = conta("Téo Teste", email)
# banco reaproveitado: desliga os fornecedores de rodadas anteriores
for f in api("GET", "/api/team/fornecedor", dono)[1]["fornecedores"]:
    for m in api("GET", f"/api/purchasing/suppliers/{f['id']}/access", dono)[1] if f["acesso"] else []:
        api("DELETE", f"/api/purchasing/suppliers/{f['id']}/access/{m['userId']}", dono)
rota = f"/api/purchasing/suppliers/{forn['id']}/access"
if os.environ.get("SO_MONTAR"):
    # o banco de demonstração é uma cópia: só este fornecedor fica ligado
    print(api("POST", rota, dono, {"email": email})[0])
    for args in ([0, [(0, 2), (1, 1), (5, 2), (2, 1)], True, True, "", "Mais verde, por favor"], [1, [(3, 3), (4, 2), (1, 2), (2, 1), (6, 1)]], [2, [(0, 1), (6, 1), (7, 1)], True],
                 [3, [(3, 2), (5, 1), (4, 1)], True, True, "Interfone com defeito, pode ligar"], [4, [(0, 1), (7, 1), (2, 2)]], [5, [(6, 2), (3, 2), (1, 1)]]):
        print(pedido(*args))
    print("acesso de teste:", email, SENHA)
    sys.exit(0)

# ---------------- pela API ----------------
check("conta comum não entra na central", api("GET", "/api/fornecedor/hoje", parceiro)[0] == 403)
check("sem conta também não", api("GET", "/api/fornecedor/hoje")[0] == 401)
check("equipe não vira fornecedor", api("POST", rota, dono, {"email": "rafael@fruvi.com.br"})[0] == 409)
check("e-mail sem conta explica o que fazer", api("POST", rota, dono, {"email": "ninguem@exemplo.test"})[0] == 404)
check("cliente não libera acesso", api("POST", rota, parceiro, {"email": email})[0] == 403)
check("Fruvi libera pelo e-mail", api("POST", rota, dono, {"email": email})[0] == 200)
check("fornecedor não vê o painel da Fruvi", {api("GET", p, parceiro)[0] for p in ("/api/team/fornecedor", "/api/finance/summary", "/api/purchasing/suppliers", f"/api/team/fornecedor/{forn['id']}/receber", "/api/team/customers")} <= {403, 404})

ids = [pedido(0, [(0, 2), (1, 1), (2, 1)], vizinho=True, recado="Mais verde, por favor")[0], pedido(1, [(0, 1), (2, 2)])[0], pedido(2, [(1, 2), (3, 1)])[0], pedido(3, [(0, 1)], cedo=False)[0], pedido(4, [(0, 3)], quando=outro_dia)[0]]
code, hoje = api("GET", "/api/fornecedor/hoje", parceiro)
meus = {p["id"]: p for p in hoje["pedidos"]}
check("os pedidos novos chegam sozinhos", set(ids) <= set(meus), list(meus))
custo = round(2 * cesta[0]["cost"] + cesta[1]["cost"] + cesta[2]["cost"], 2)
check("valor do fornecedor é o custo", abs(meus[ids[0]]["total"] - custo) < 0.02, (meus[ids[0]]["total"], custo))
cru = json.dumps(hoje, ensure_ascii=False)
check("sem preço de venda, margem ou forma de pagamento", not re.search(r'"(price|total_?venda|unitPrice|preco|venda|margem|markup|frete|deliveryFee|payment\w*)"', cru, re.I))
check("sem endereço nem sobrenome antes de separar", not any(x in cru for x in ("Laranjeiras", "Souza", "casa 3")))
check("bairro aparece", meus[ids[0]]["bairro"] == "Vila Arens", meus[ids[0]]["bairro"])
check("cliente não vê nada do fornecedor", "ornecedor" not in json.dumps(api("GET", f"/api/orders/{ids[0]}", cliente(0))[1], ensure_ascii=False))
outro = conta("Outro Teste", f"outro-{run}@exemplo.test")
check("conta sem acesso não mexe em pedido", api("POST", "/api/fornecedor/aceitar", outro, {"pedidos": ids})[0] == 403)

# ---------------- no navegador ----------------
from playwright.sync_api import sync_playwright

SOBRA = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth"
CORTE = """() => { const b = document.querySelector('#app').getBoundingClientRect(); return [...document.querySelectorAll('#tela *, #pe *, #pop *, #nav *, .fundo *')].filter(e => { if (!e.offsetWidth || e.closest('.cena,.tira,.chips,.fotos,svg')) return false;
  const r = e.getBoundingClientRect(); return r.right > b.right + 1 || r.left < b.left - 1; }).map(e => e.className + ':' + e.textContent.slice(0, 30)).slice(0, 4); }"""
PEQUENOS = """() => [...document.querySelectorAll('#app button, #app a')].filter(e => e.offsetWidth && !e.disabled && (e.offsetHeight < 44 || e.offsetWidth < 44)).map(e => e.className + ':' + e.textContent.trim().slice(0, 20) + ' ' + e.offsetWidth + 'x' + e.offsetHeight).slice(0, 5)"""

with sync_playwright() as pw:
    nav = pw.chromium.launch()
    pg = nav.new_page(viewport={"width": 390, "height": 844}, locale="pt-BR", has_touch=True)
    pg.set_default_timeout(8000)
    forn_pg, erros = pg, []
    pg.on("pageerror", lambda e: erros.append(str(e)[:200]))
    pg.on("response", lambda r: r.status >= 500 and erros.append(f"{r.status} {r.url}"))

    def foto(nome, pg=None):
        pg = pg or forn_pg
        for l in (360, 390):
            pg.set_viewport_size({"width": l, "height": 844})
            pg.wait_for_timeout(120)
            ruim = [pg.evaluate(SOBRA) > 0, pg.evaluate(CORTE), pg.evaluate(PEQUENOS)]
            check(f"{nome}: cabe em {l} e botões têm tamanho de dedo", not any(ruim), ruim)
        if PRINTS:
            os.makedirs(PRINTS, exist_ok=True)
            pg.wait_for_timeout(300)
            pg.screenshot(path=os.path.join(PRINTS, nome + ".png"))

    def toca(sel, i=0):
        try:
            pg.locator(sel).nth(i).click()
        except Exception:
            print("não achei", sel, "na tela:", pg.inner_text("#app")[:600])
            if PRINTS:
                pg.screenshot(path=os.path.join(PRINTS, "erro.png"))
            raise

    texto = lambda sel="#tela": pg.inner_text(sel)
    espera = lambda t: pg.wait_for_function("t => document.querySelector('#app').innerText.includes(t)", arg=t)

    pg.goto(BASE + "/fornecedor/", wait_until="domcontentloaded", timeout=30000)
    pg.wait_for_selector("#email")
    foto("01-entrar")
    pg.fill("#email", f"outro-{run}@exemplo.test"); pg.fill("#senha", SENHA); toca(".cta")
    espera("Falta liberar")
    foto("02-falta-liberar")
    toca("#outra")
    pg.fill("#email", email); pg.fill("#senha", "errada12345"); toca(".cta")
    pg.wait_for_function("document.querySelector('#erro').textContent.length > 0")
    pg.fill("#senha", SENHA); toca(".cta")
    pg.wait_for_selector(".vez")
    n = pg.locator(".etapas b").first.inner_text()
    check("início mostra os novos", f"{n} pedidos novos" in texto() and "Oi, Téo" in texto(), texto()[:200])
    foto("03-inicio")

    toca("[data-filtro='0']")
    toca(f"[data-sel='{ids[0]}']"); toca(f"[data-sel='{ids[1]}']")
    check("botão conta os escolhidos", "Aceitar 2 pedidos" in texto("#pe"), texto("#pe"))
    foto("04-novos-escolher")
    toca(f"[data-sel='{ids[0]}']"); toca(f"[data-sel='{ids[1]}']")
    toca(f"[data-abre='{ids[2]}']")
    foto("05-pedido-novo")
    toca("[data-volta]")
    toca("[data-lote='0']")  # sem escolher ninguém, aceita todos
    espera("produtos separados")
    check("aceitar todos leva para separar juntos", pg.locator("[data-modo='produto'].on").count() == 1)
    foto("06-separar-por-produto")
    chips = "#tela .chips [data-aba='lista'][data-dia]"
    check("separa um dia de cada vez", pg.locator(chips).count() == 2 and "Lívia" not in texto(), texto()[:300])
    toca(chips, 1)
    check("o outro dia mostra só os pedidos dele", "Lívia" in texto() and "Marina" not in texto() and "0 de 1" in texto(), texto()[:300])
    toca(chips, 0)
    if pg.locator(f"[data-junto='{ids[3]}'][aria-pressed='true']").count():
        toca(f"[data-junto='{ids[3]}']")
    linhas = pg.locator(".sep:not(.feito)").count()
    toca(".sep:not(.feito) .pega1")
    pg.wait_for_function("n => document.querySelectorAll('.sep:not(.feito)').length === n - 1", arg=linhas)
    check("produto marcado desce para 'Já separados'", "Já separados" in texto() and pg.locator(".sep").last.get_attribute("class").endswith("feito"))
    foto("07-um-produto-separado")

    # não tenho: a Fruvi tira
    toca("[data-modo='pedido']")
    espera("Por pedido")
    toca(f"[data-abre='{ids[2]}']")
    foto("08-separar-um-pedido")
    faltou = pg.locator("[data-falta]").last
    alvo = int(faltou.get_attribute("data-falta")); faltou.click()
    meio = pg.evaluate("() => { const r = document.querySelector('.pop').getBoundingClientRect(); return [Math.abs(r.left + r.width / 2 - innerWidth / 2), Math.abs(r.top + r.height / 2 - innerHeight / 2)]; }")
    check("janela abre no centro", max(meio) < 2, meio)
    foto("09-nao-tenho")
    toca("[data-motivo='Acabou']")
    espera("A Fruvi vai decidir")
    outros = pg.locator(".sep:not(.feito) .pega1[data-marca]")
    while outros.count():
        q = outros.count(); outros.first.click()
        pg.wait_for_function("n => document.querySelectorAll('.sep:not(.feito) .pega1[data-marca]').length < n", arg=q)
    check("pedido espera a decisão da Fruvi", pg.locator("#pe .cta").is_disabled() and "Esperando a Fruvi" in texto("#pe"), texto("#pe"))
    foto("10-esperando-a-fruvi")
    geral = api("GET", "/api/team/fornecedor", dono)[1]
    aviso = next(f for f in geral["faltas"] if f["item"] == alvo)
    check("Fruvi recebe o aviso", aviso["situacao"] == "open" and aviso["motivo"] == "Acabou")

    # do outro lado, a Fruvi decide pelo celular da equipe
    eq = nav.new_page(viewport={"width": 390, "height": 844}, locale="pt-BR", has_touch=True)
    eq.set_default_timeout(8000)
    eq.on("pageerror", lambda e: erros.append("equipe: " + str(e)[:200]))
    eq.goto(BASE + "/equipe/", wait_until="domcontentloaded", timeout=30000)
    eq.fill("#email", "rafael@fruvi.com.br"); eq.fill("#senha", "fruvi123"); eq.click(".entrar .cta")  # conta de teste do banco local
    eq.wait_for_selector(".chama")
    nome_falta = aviso["nome"]
    check("tela Hoje da equipe mostra a falta e o resumo", f"Falta {nome_falta}" in eq.inner_text("#tela") and "separando" in eq.inner_text("#tela"))
    if PRINTS:
        eq.screenshot(path=os.path.join(PRINTS, "20-equipe-hoje.png"))
    eq.click("[data-sub='fornecedor']")
    eq.wait_for_selector(".partes")
    foto("21-equipe-fornecedor", eq)
    eq.click(f".chama[data-id='{ids[2]}']")
    eq.wait_for_selector("[data-forn='decidir']")
    foto("22-equipe-pedido", eq)
    eq.click("[data-forn='decidir']")
    eq.wait_for_selector("#fTirar")
    foto("23-equipe-decidir", eq)
    eq.click("#fTirar")
    eq.wait_for_function("() => !document.querySelector('[data-forn=decidir]') && document.body.innerText.includes('saiu do pedido')")
    depois = next(f for f in api("GET", "/api/team/fornecedor", dono)[1]["faltas"] if f["item"] == alvo)
    check("Fruvi tira o item pela tela", depois["situacao"] == "removed", depois)
    eq.click("[data-forn='ficha']")
    eq.wait_for_selector("#folha.on")
    check("ficha do pedido mostra que o item saiu", "em falta, saiu do pedido" in eq.inner_text("#folha"))
    eq.click("#folha", position={"x": 20, "y": 20})
    pg.evaluate("() => atualizar()")
    pg.wait_for_function("() => !document.querySelector('#pe .cta').disabled")
    check("app segue sem o item", "A Fruvi tirou do pedido" in texto())
    toca("#pe .cta")
    espera("Pronto para sair")
    check("endereço aparece depois de separar", "Rua do Pomar, 301" in texto())
    foto("11-pronto")
    toca("[data-volta]")

    # termina os outros dois juntos
    toca("[data-aba='lista']"); toca("[data-modo='produto']")
    while pg.locator(".sep:not(.feito)").count():
        q = pg.locator(".sep:not(.feito)").count(); toca(".sep:not(.feito) .pega1")
        pg.wait_for_function("n => document.querySelectorAll('.sep:not(.feito)').length < n", arg=q)
    pg.wait_for_selector("[data-lote='1']")
    foto("12-tudo-separado")
    toca("[data-lote='1']")
    pg.wait_for_function("() => D.pedidos.filter(p => p.etapa === 2).length >= 3")
    if "Entregar" not in texto("h1"):
        toca("#nav [data-aba='entregar']")
    foto("13-escolher-saida")
    for i in (ids[1], ids[0], ids[2]):
        toca(f"[data-sel='{i}']")
    check("botão diz quantos vão", "Sair com 3 pedidos" in texto("#pe"), texto("#pe"))
    toca("[data-lote='2']")
    espera("Paradas")
    check("uma saída com três paradas, na ordem escolhida", pg.evaluate("() => D.saidas.at(-1).pedidos") == [ids[1], ids[0], ids[2]])
    foto("14-saida")
    mapa = pg.locator("#pe a.vidro").get_attribute("href")
    check("rota no mapa leva só rua e número", mapa.count("%7C") == 1 and "Ip%C3%AAs" in mapa and "Renato" not in mapa and "casa" not in mapa, mapa)
    eq.evaluate("() => carregar().then(() => ir('mais', 'fornecedor'))")
    eq.click(".via")
    eq.wait_for_function("() => document.body.innerText.includes('A caminho de Renato')")
    foto("24-equipe-saida", eq)
    toca(f"[data-proxima='{ids[0]}']")
    espera("Entregue para Marina")
    toca("[data-vizinho]")
    toca("[data-com-vizinho]")
    check("vizinho precisa dizer qual casa", api("GET", "/api/fornecedor/hoje", parceiro)[1]["entregueHoje"] == 0)
    pg.fill("#onde", "casa 12")
    foto("15-vizinho")
    toca("[data-com-vizinho]")
    espera("Com o vizinho, casa 12")
    toca("#pe .cta"); espera("Entregue para Sílvia"); toca("#pe .cta"); espera("Tudo entregue")
    foto("16-saida-entregue")
    toca("[data-volta]"); toca("#nav [data-aba='inicio']")
    check("início avisa os próximos dias", "Próximos dias" in texto())
    foto("19-inicio-proximos-dias")
    toca("#tela .opcao[data-aba='agenda']", -1)
    check("entregas do dia: quem, até que horas e a soma dos produtos", "Lívia" in texto() and "Produtos do dia" in texto() and "3 kg" in texto() and "Renato" not in texto(), texto())
    foto("19-entregas-do-dia")
    toca("#pe [data-aba='lista']")
    check("vai direto separar aquele dia", "Lívia" in texto() and "Otávio" not in texto(), texto()[:300])
    toca("#nav [data-aba='inicio']"); toca("[data-aba='receber']")
    espera("Total que a Fruvi tem a acertar")
    h = dt.date.fromisoformat(hoje["dia"]); domingo = h - dt.timedelta(days=(h.weekday() + 1) % 7); sabado = domingo + dt.timedelta(days=6)
    semana = f"{domingo:%d/%m} a {sabado:%d/%m}"
    check("recebe por semana, fechando no sábado", "Nesta semana" in texto() and "Dia a dia" in texto() and semana in texto(), (semana, texto()[:300]))
    foto("17-receber")

    # pedido de outro dia que não pode sair antes
    if dia["date"] > hoje["dia"]:
        toca("#nav [data-aba='lista']"); toca("[data-modo='produto']"); toca(chips, 0)
        while pg.locator(".sep:not(.feito)").count():
            q = pg.locator(".sep:not(.feito)").count(); toca(".sep:not(.feito) .pega1")
            pg.wait_for_function("n => document.querySelectorAll('.sep:not(.feito)').length < n", arg=q)
        pg.wait_for_selector("[data-lote='1']"); toca("[data-lote='1']")
        pg.wait_for_function("id => D.pedidos.find(p => p.id === id).etapa === 2", arg=ids[3])
        toca("#nav [data-aba='entregar']")
        espera("Para outro dia")
        check("pedido de outro dia não pode ser escolhido", pg.locator(f"[data-sel='{ids[3]}']").count() == 0)
        check("servidor também não deixa sair antes", api("POST", "/api/fornecedor/sair", parceiro, {"pedidos": [ids[3]]})[1]["code"] == "early_not_allowed")
        foto("18-outro-dia")

    # contas e fim do acesso
    receber = api("GET", f"/api/team/fornecedor/{forn['id']}/receber", dono)[1]
    esperado = round(sum(p["total"] for p in api("GET", "/api/fornecedor/hoje", parceiro)[1]["pedidos"] if p["etapa"] == 4), 2)
    check("conta da Fruvi bate com a do fornecedor", round(receber["aberto"], 2) == esperado and esperado > 0, (receber["aberto"], esperado))
    eq.evaluate("() => carregar().then(() => ir('mais', 'fornecedor'))")
    eq.click(f"[data-forn='dia'][data-id='{outro_dia['date']}']")
    lista = eq.inner_text("#tela")
    check("Fruvi vê outro dia", "Entregas de" in lista and "Lívia" in lista and "Renato" not in lista, lista[:400])
    foto("28-equipe-outro-dia", eq)
    eq.click("[data-forn='anteriores']"); eq.wait_for_selector(".fundo .pop")
    foto("29-equipe-dias-anteriores", eq)
    eq.click("[data-fecha]")
    # nenhum pedido novo nasce entregue no passado: a tela recebe ontem na lista e o dia vem com as entregas de hoje
    ontem = eq.evaluate("() => { const o = fSoma(fHoje(), -1); forn.dias = [{ dia: o, pedidos: 3 }]; return o; }")
    eq.route(f"**/api/team/fornecedor?dia={ontem}", lambda r: r.continue_(url=BASE + f"/api/team/fornecedor?dia={hoje['dia']}"))
    eq.click("[data-forn='anteriores']"); eq.click(f".fundo [data-id='{ontem}']")
    eq.wait_for_function("() => document.querySelector('#tela').innerText.includes('Entregue ontem') && document.querySelectorAll('.lin').length >= 3")
    check("Fruvi abre um dia anterior", eq.locator(".fundo").count() == 0 and "Renato" in eq.inner_text("#tela") and "Lívia" not in eq.inner_text("#tela"))
    foto("30-equipe-dia-anterior", eq)
    eq.click("[data-forn='dia'][data-id='']")
    feito = api("GET", f"/api/team/fornecedor?dia={hoje['dia']}", dono)[1]
    check("dia pedido traz os entregues com o custo", set(ids[:3]) <= {p["id"] for p in feito["pedidos"]} and set(ids[:3]) <= {o["id"] for o in feito["ordens"]} and all(o["lineItems"] for o in feito["ordens"]))
    check("dia sem entrega vem vazio e dia errado é recusado", api("GET", "/api/team/fornecedor?dia=2020-01-01", dono)[1]["pedidos"] == [] and api("GET", "/api/team/fornecedor?dia=ontem", dono)[0] == 400)
    eq.click(f"[data-forn='contas'][data-id='{forn['id']}']")
    eq.wait_for_selector("[data-forn='pagar']")
    check("contas por semana, fechando no sábado", "Esta semana" in eq.inner_text("#tela") and semana in eq.inner_text("#tela"), semana)
    foto("25-equipe-contas", eq)
    eq.click("[data-forn='pagar']"); eq.wait_for_selector("#fPago")
    foto("26-equipe-pagar", eq)
    eq.click("#fPago")
    eq.wait_for_function("() => !document.querySelector('[data-forn=pagar]') && document.querySelector('#tela').innerText.includes('Pago')")
    check("Fruvi marca como pago pela tela", api("GET", "/api/fornecedor/receber", parceiro)[1]["aberto"] == 0)
    code, r = api("POST", f"/api/team/fornecedor/{forn['id']}/acertar", dono, {"ate": hoje["dia"]})
    check("pagar de novo não soma nada", code == 200 and r["pedidos"] == 0, r)
    eq.evaluate("() => ir('mais', 'fornecedor')")
    eq.click(f"[data-forn='acesso'][data-id='{forn['id']}']")
    eq.wait_for_selector("[data-forn='desligar']")
    foto("27-equipe-acesso", eq)
    eq.fill("#fEmail", f"outro-{run}@exemplo.test"); eq.click("[data-forn='liberar']")
    eq.wait_for_function("() => document.querySelectorAll('[data-forn=desligar]').length === 2")
    check("liberar pela tela", api("GET", "/api/fornecedor/hoje", outro)[0] == 200)
    for _ in range(2):
        q = eq.locator("[data-forn='desligar']").count()
        eq.locator("[data-forn='desligar']").first.click(); eq.click("#fDesliga")
        eq.wait_for_function("n => document.querySelectorAll('[data-forn=desligar]').length < n && !document.querySelector('.fundo')", arg=q)
    check("desligar pela tela vale na hora", api("GET", "/api/fornecedor/hoje", parceiro)[0] == 403 and api("GET", "/api/fornecedor/hoje", outro)[0] == 403)
    pg.evaluate("() => atualizar()")
    pg.wait_for_selector("#email")
    check("app volta para a entrada na hora", "acesso de fornecedor" in texto("#erro"), texto("#erro"))
    check("nenhum erro na página", not erros, erros)
    nav.close()

print(f"\n{total - len(fails)}/{total} passaram")
if fails:
    print("FALHAS:", *fails, sep="\n- ")
    sys.exit(1)
