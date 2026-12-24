"""Cruza o catálogo com a lista do fornecedor. Só lê; não muda preço, custo, estoque nem foto.
Uso: python -X utf8 scripts/cruzar-fornecedor.py BANCO.db LISTA.tsv CONFERENCIA.tsv PASTA_DE_SAIDA
A lista e a conferência têm custos e ficam em precos/ (fora do Git). As saídas não levam preço nem nome de fornecedor."""
import csv, os, re, sqlite3, sys, unicodedata

banco, lista, conferencia, saida = sys.argv[1:5]
os.makedirs(saida, exist_ok=True)


def tsv(path):
    return [l.split("\t") for l in open(path, encoding="utf-8-sig").read().splitlines() if l.strip()]


def grava(nome, cab, linhas):
    with open(os.path.join(saida, nome), "w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f, delimiter=";", lineterminator="\n")
        w.writerow(cab)
        w.writerows(linhas)
    print(f"{nome}: {len(linhas)} linhas")


def plano(s):
    s = unicodedata.normalize("NFD", s).encode("ascii", "ignore").decode().upper()
    s = s.replace("AMENDOIN", "AMENDOIM").replace("TOMPSON", "THOMPSON")
    return re.sub(r"\s+", " ", re.sub(r"[^A-Z0-9]+", " ", s)).strip()


con = sqlite3.connect(f"file:{banco}?mode=ro", uri=True)
con.row_factory = sqlite3.Row
prod = {r["Id"]: dict(r) for r in con.execute("select * from Products")}
linhas = tsv(lista)
conf = {r[0]: r for r in tsv(conferencia)}
por_rotulo = {}
for r in conf.values():
    if r[2]:
        por_rotulo.setdefault(plano(r[2]), []).append(r[0])

# linhas cujo texto mudou de uma lista para a outra: ligação feita à mão, com o motivo
MANUAL = {
    "MELAO TIPO AMARELO KG": ("melao-tipo-7-9", "conferir", "a lista não diz mais o tipo (7/9); confirmar se é o mesmo melão"),
    "UVA THOMPSON MEDIA BDJ": ("uva-thompson", "conferir", "a lista não diz mais 500 g; confirmar o peso da bandeja"),
    "UVA VITORIA BDJ BDJ": ("uva-vitoria", "conferir", "a lista não diz mais 500 g; confirmar o peso da bandeja"),
    "ALHO TOP TIPO 6 ROXO KG": ("", "novo", "não é o Alho Extra Tipo 7 do catálogo; decidir se vira produto"),
    "LARANJA PERA RIO 5 KG 5 KG": ("", "nova apresentação", "o catálogo tem o saco de 4 kg, que saiu da lista; decidir se troca"),
}
NOTAS = {
    "ALFACE CRESPA LISA MIMOSA ROXA UN": "uma linha para quatro alfaces; o catálogo só tem a crespa. Lisa, mimosa e roxa: confirmar com o fornecedor",
    "COCO VERDE 10 UND": "a linha é de 10 unidades, igual ao produto",
    "KIWI VERDE BDJ 500 GR": "bandeja de 500 g, igual ao produto",
    "MANDIOCA VACUO DESCASCADA 1 KG": "pacote a vácuo de 1 kg, igual ao produto",
    "TOMATE MOLHO KG": "no catálogo chama Tomate Italiano",
    "LIMAO M KG": "tamanho médio",
    "MORGOTE TANGERINA KG": "no catálogo chama Tangerina Murcote",
}
usados, saida_linhas, tot = {}, [], {}
for n, l in enumerate(linhas, 1):
    chave = plano(f"{l[0]} {l[1]}")
    ids = por_rotulo.get(chave, [])
    if ids:
        situacao, nota = "ligada", NOTAS.get(chave, "")
        pid = ids[0]
    elif chave in MANUAL:
        pid, situacao, nota = MANUAL[chave]
    else:
        pid, situacao, nota = "", "sem par", ""
    if pid and pid not in prod:
        situacao, nota = "fora do banco local", "produto criado na loja publicada em 14/12; não existe na cópia deste computador"
    if pid:
        usados.setdefault(pid, []).append(n)
    p = prod.get(pid)
    nome = p["Name"] if p else conf[pid][1] if pid in conf else ""
    tot[situacao] = tot.get(situacao, 0) + 1
    saida_linhas.append([n, l[0], l[1], situacao, pid, nome, p["Unit"] if p else "", nota])
grava("cruzamento-96-linhas.csv", ["linha", "texto_na_lista", "unidade_na_lista", "resultado", "codigo", "produto", "unidade_de_venda", "observacao"], saida_linhas)
print("  ", tot)

sem = [[i, p["Name"], p["Unit"], "Ativo" if p["Active"] else "Pausado",
        "não vem deste fornecedor; confirmar a origem" if not (p["Supplier"] or "").strip() else "não está na lista de 14/12; confirmar se ainda é entregue"]
       for i, p in sorted(prod.items(), key=lambda x: x[1]["Name"]) if i not in usados]
grava("produtos-sem-linha.csv", ["codigo", "produto", "unidade", "situacao", "o_que_confirmar"], sem)

fora = [[i, r[1], r[2], "tem foto própria no acervo"] for i, r in sorted(conf.items()) if i not in prod]
grava("produtos-so-na-loja-publicada.csv", ["codigo", "produto", "texto_na_lista", "foto"], fora)

# custo e fornecedor
rot = {i: conf[i][2] for i in conf}
pend = []
for i, p in sorted(prod.items(), key=lambda x: x[1]["Name"]):
    sem_custo = not float(p["Cost"] or 0)
    fornecedor = (p["Supplier"] or "").strip()
    if not sem_custo and fornecedor:
        continue
    na_lista = usados.get(i)
    trocado = " · " in fornecedor and plano(fornecedor) != plano(rot.get(i, ""))
    pend.append([i, p["Name"], p["Unit"], "falta" if sem_custo else "ok",
                 "falta" if not fornecedor else "ligado à linha errada" if trocado else "ok",
                 f"linha {na_lista[0]}" if na_lista else "não está na lista",
                 "aprovar o custo pela tabela do fornecedor em Compras" if na_lista else "informar de quem se compra"])
grava("custo-e-fornecedor-pendentes.csv", ["codigo", "produto", "unidade", "custo", "fornecedor", "na_lista", "como_resolver"], pend)

# apresentação: só o que o texto da lista prova; o resto é pergunta
DICA = {
    "mamao-formosa": "caixa de 20 kg, tipo 12: cerca de 1,7 kg cada (conta: 20 ÷ 12)",
    "mamao-papaia": "caixa de 10 kg, tipo 15: cerca de 670 g cada (conta: 10 ÷ 15)",
    "melancia-g": "9 a 10 kg cada", "melancia-m": "7 a 8 kg cada",
}
PEDACO = {"abobora-kabotia", "abobora-paulista", "abobora-seca-pescoco", "melancia", "melao-tipo-7-9"}
GRANEL = {"amendoim-cru", "amendoim-torrado", "ervilha-torta", "vagem", "quiabo", "tomate-cereja", "jilo",
          "pimenta-cambuci", "pimenta-de-cheiro", "pimenta-dedo-de-moca", "gengibre"}
FOLHA = {"acelga", "agriao", "alface-americana", "alface-crespa", "couve-manteiga", "escarola", "manjericao", "repolho-roxo", "repolho-verde", "brocolis-ninja", "couve-flor"}
fichas = {}
if con.execute("select 1 from sqlite_master where name='ProductProfiles'").fetchone():
    fichas = {r[0]: (r[1] or "").strip() for r in con.execute("select ProductId, Presentation from ProductProfiles")}
apres = []
for i, p in prod.items():
    if p["Unit"].strip() not in ("1 kg", "1 un", "") or fichas.get(i):
        continue
    if p["Unit"].strip() == "1 kg":
        if i in PEDACO:
            g, q = "A. Quilo: inteiro ou pedaço", "vai inteiro ou cortado? qual o peso de cada um?"
        elif i in GRANEL:
            g, q = "C. Quilo: a granel miúdo", "vai solto ou em saquinho?"
        else:
            g, q = "B. Quilo: unidades soltas", "quantas unidades dão 1 kg, em média?"
    elif i in FOLHA:
        g, q = "D. Unidade: folhas e flores", "é pé, cabeça ou maço?"
    else:
        g, q = "E. Unidade: fruta inteira", "qual o peso médio de cada uma?"
    apres.append([g, i, p["Name"], p["Unit"], "Ativo" if p["Active"] else "Pausado", DICA.get(i, ""), q, ""])
apres.sort(key=lambda r: (r[0], r[2]))
grava("apresentacoes-pendentes.csv", ["grupo", "codigo", "produto", "unidade", "situacao", "o_que_a_lista_ja_diz", "pergunta_ao_fornecedor", "resposta"], apres)
for g in sorted({r[0] for r in apres}):
    print("  ", g, sum(r[0] == g for r in apres))

# inventário único: uma linha por produto, com tudo que falta
base = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "docs", "evolucao-fruvi", "fase-04d", "inventario-catalogo.csv")
antigo = {r["codigo"]: r for r in csv.DictReader(open(base, encoding="utf-8-sig"), delimiter=";") if r["tipo"] == "produto"}
divid = os.path.join(saida, "fotos-divididas.csv")
parecer = {r["codigo"]: r["parecer"] for r in csv.DictReader(open(divid, encoding="utf-8-sig"), delimiter=";")} if os.path.exists(divid) else {}
grupo = {r[1]: r[0] for r in apres}
falta = {r[0]: r for r in pend}
pac = os.path.join(saida, "comparacao-pacote.csv")
nova = {r["codigo"]: r["foto_nova"] for r in csv.DictReader(open(pac, encoding="utf-8-sig"), delimiter=";") if r["codigo"] and r["foto_nova"]} if os.path.exists(pac) else {}
nova.pop("alface-crespa", None)  # as três alfaces novas não são da crespa
tudo = []
for i, p in sorted(prod.items(), key=lambda x: x[1]["Name"]):
    a = antigo.get(i, {})
    tudo.append([i, p["Name"], p["Unit"], "Ativo" if p["Active"] else "Pausado", (usados.get(i) or [""])[0], a.get("imagem", ""),
                 parecer.get(i, "própria"), "sem aprovação", grupo.get(i, "ok"), falta[i][3] if i in falta else "ok", falta[i][4] if i in falta else "ok", a.get("cadastro_pct", ""), f"{nova[i]} aguarda revisão" if i in nova else ""])
for i, r in sorted(conf.items()):
    if i not in prod:
        tudo.append([i, r[1], "", "só na loja publicada", (usados.get(i) or [""])[0], "p_" + i, "própria", "sem aprovação", "conferir na loja publicada", "", "", "", ""])
grava("inventario-atualizado.csv", ["codigo", "produto", "unidade", "situacao", "linha_na_lista", "foto", "foto_dividida", "conferencia_da_foto", "apresentacao", "custo", "fornecedor", "cadastro_pct", "foto_nova"], tudo)
