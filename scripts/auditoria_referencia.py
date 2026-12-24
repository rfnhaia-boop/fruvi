"""Referência independente das contas da Fruvi (Fase 04F).

Não importa nem copia o código do sistema: cada fórmula sai da definição comercial, em fração exata,
e só no fim vira centavo. O resultado é um JSON que o teste em C# e o teste da loja (Node) conferem.
Uso: python scripts/auditoria_referencia.py saida.json [quantidade por grupo] [semente]
"""
import json, math, random, sys
from fractions import Fraction as F

def cent(x):  # meio centavo sobe (afasta do zero)
    x = F(x) * 100
    return F(math.floor(x + F(1, 2)) if x >= 0 else -math.floor(-x + F(1, 2)), 100)
def teto(x): return F(math.ceil(F(x) * 100), 100)
def s(x, n=10):
    if x is None: return None
    q = F(x); k = 10 ** n
    v = q * k
    v = math.floor(abs(v) + F(1, 2)) * (1 if v >= 0 else -1)
    t = str(abs(v)).rjust(n + 1, "0")
    return ("-" if v < 0 else "") + t[:-n] + "." + t[-n:]
def D(r, a, b, casas=2): return F(r.randint(int(a * 10 ** casas), int(b * 10 ** casas)), 10 ** casas)

def sobra(p, c, t):  # cada cobrança cai em centavos, como o banco cobra
    return p - c - sum((cent(p * t[k] / 100) for k in ("fee", "tax", "pack", "log")), F(0)) - cent(t["other"])

def cenarios(n, seed):
    r = random.Random(seed)
    out = dict(preco=[], minimo=[], redondo=[], compra=[], caixa=[], linha=[], sacola=[], cupom=[], pedido=[], rateio=[], equilibrio=[], porcao=[])
    # ---- preço: markup, margem bruta, contribuição
    fixos = [("0.01", "0.0001"), ("0.50", "0.5"), ("100000", "0.01"), ("6.75", "5"), ("5", "5"), ("4.99", "5"), ("1", "7.7777"), ("9.99", "3.3333")]
    for i in range(n + len(fixos)):
        if i < len(fixos): p, c = map(F, fixos[i])
        else: p, c = D(r, .1, 90), D(r, .05, 60, 4)
        t = dict(fee=D(r, 0, 7), tax=D(r, 0, 12), pack=D(r, 0, 6), log=D(r, 0, 9), other=D(r, 0, 1.5))
        k = sobra(p, c, t); k2 = cent(k)
        out["preco"].append(dict(price=s(p), cost=s(c), **{a: s(b) for a, b in t.items()},
            markup=s(cent((p - c) / c * 100)), gross=s(cent((p - c) / p * 100)), contribution=s(k2), margin=s(cent(k2 / p * 100))))
        piso, minimo = D(r, 0, 60, 0), D(r, 0, 40, 0)
        out["minimo"].append(dict(cost=s(c), **{a: s(b) for a, b in t.items()}, floor=s(piso), min=s(minimo),
            commercial=s(max(teto(c * (1 + piso / 100)), teto(c * 100 / 80))), feasible=1 - (t["fee"] + t["tax"] + t["pack"] + t["log"] + minimo) / 100 > 0))
        m = ["exact", "x.99", "x.90", "x.49", "x.50"][i % 5]
        alvo = p
        if m == "exact": res = teto(alvo)
        else:
            fim = F(m[1:].replace(".", "0.", 1)) if m[1] == "." else F(0)
            res = F(math.floor(alvo)) + fim
            while res < alvo: res += 1
        out["redondo"].append(dict(price=s(alvo), mode=m, result=s(res)))
    # ---- compra: desconto comercial, acréscimo sobre tabela, custo por unidade / kg / grama / caixa
    for i in range(n):
        lista, desc, acr = D(r, .3, 300), D(r, 0, 40, 1), D(r, 0, 90, 0)
        liq = lista * (1 - desc / 100)
        out["compra"].append(dict(list=s(lista), discount=s(desc), surcharge=s(acr), net=s(liq), sale=s(cent(lista * (1 + acr / 100)))))
        cont, cx, av, dem = F(r.randint(1, 25)), D(r, 5, 200), D(r, .5, 15), F(r.randint(1, 160))
        melhor = min(k * cx + max(F(0), dem - k * cont) * av for k in range(0, math.ceil(dem / cont) + 1))
        out["caixa"].append(dict(demand=s(dem), box=s(cx), content=s(cont), loose=s(av), unit=s(cx / cont), gram=s(cx / cont / 1000), total=s(melhor), saving=s(dem * av - melhor)))
    # ---- preço da linha: campanha, porção, desconto por peso, piso
    for i in range(n * 2):
        unidade = r.choice(["1 kg", "1 kg", "1 kg", "2 kg", "500g", "1 un"]); venda = "kg"
        if r.random() < .25: unidade, venda = r.choice(["1 un", "Maço", "Bandeja 500g"]), "un"
        base, custo, camp = D(r, 1, 45), D(r, .5, 40), F(r.choice([0, 0, 5, 7, 10, 12, 20, 33, 50, 90]))
        folga = (1 - custo / F(80, 100) / base) * 100  # 20% da venda ficam com a loja
        maxoff = max(0, min(35, math.floor(folga / 5) * 5))
        if venda == "un": rot, mult, cheio, kg = unidade, F(1), F(1), 0
        elif unidade == "1 kg":
            kg = r.choice([0, 0, 0, 3, 4, 5, 7, 10, 12, 15, 20, 30])
            if kg: rot, cheio = f"{kg} kg", F(kg); mult = kg * (1 - F(15 if kg >= 15 else 10 if kg >= 10 else 5 if kg >= 5 else 0, 100))
            else: rot, mult, cheio = r.choice([("500g", F(55, 100), F(55, 100)), ("1 kg", F(1), F(1)), ("2 kg", F(19, 10), F(2))])
        elif unidade == "2 kg": rot, mult, cheio = r.choice([("1 kg", F(55, 100), F(55, 100)), ("2 kg", F(1), F(1)), ("4 kg", F(19, 10), F(2))]); kg = 0
        else: rot, mult, cheio = r.choice([(unidade, F(1), F(1)), ("2 un" if unidade == "1 un" else f"2× {unidade}", F(19, 10), F(2))]); kg = 0
        ef = base if camp == 0 else max(F(1, 2), cent(base * (1 - camp / 100)))
        ef = max(ef, cent(base * (1 - F(maxoff, 100))))
        teto_desc = min(F(maxoff), max(F(15), camp)) if kg else F(maxoff)
        preco = max(cent(ef * mult), cent(base * cheio * (1 - teto_desc / 100)))
        out["linha"].append(dict(unit=unidade, sale=venda, price=s(base), cost=s(custo), maxOff=maxoff, campaign=s(camp), label=rot, kg=kg, result=s(preco)))
    # ---- sacola: subtotal, desconto automático, cupom, piso, frete
    for i in range(n * 2):
        itens = [dict(q=r.randint(1, 9), p=D(r, .5, 40)) for _ in range(r.randint(1, 8))]
        for it in itens: it["f"] = cent(it["p"] * F(r.randint(60, 100), 100))
        sub = sum((it["q"] * it["p"] for it in itens), F(0)); folga = sum((it["q"] * (it["p"] - it["f"]) for it in itens), F(0))
        minimo, auto, entrega = F(r.choice([50, 100, 150, 200])), F(r.choice([0, 0, 3, 5, 10])), F(r.choice(["0", "7.9", "9.9", "12.5"]))
        tipo = r.choice(["", "fixed", "pct", "shipping", "min"]); val = F(r.choice([5, 10, 25])) if tipo == "fixed" else F(r.choice([5, 10, 12, 15]), 100) if tipo in ("pct", "min") else F(0)
        livre = sub >= minimo; d = min(folga, cent(sub * auto / 100)) if livre else F(0)
        cmin = sub + 1 if tipo == "min" else F(0)
        c = min(sub - d, val) if tipo == "fixed" else cent((sub - d) * val) if tipo == "pct" else F(0)
        c = max(F(0), min(c, folga - d)); fr = F(0) if livre or tipo == "shipping" else entrega
        out["sacola"].append(dict(items=[dict(q=x["q"], p=s(x["p"]), f=s(x["f"])) for x in itens], minOrder=s(minimo), auto=s(auto), fee=s(entrega),
            coupon=tipo, value=s(val), couponMin=s(cmin), subtotal=s(sub), discount=s(d), couponDiscount=s(c), delivery=s(fr), total=s(sub - d - c + fr)))
    # ---- cupom com regras: categorias, produtos, exclusões, promoção, peso e teto (sorteio próprio, para não mexer nos casos acima)
    rc = random.Random(seed + 77)
    for i in range(n * 2):
        itens = [dict(id="p%d" % k, q=rc.randint(1, 9), p=D(rc, .5, 40), cat=rc.choice("abc"), promo=rc.random() < .3, peso=rc.random() < .25) for k in range(rc.randint(1, 7))]
        for it in itens: it["f"] = cent(it["p"] * F(rc.randint(60, 100), 100))
        ids = [it["id"] for it in itens]; cats = rc.sample("abc", rc.choice([0, 0, 1, 2])); so = rc.sample(ids, min(len(ids), rc.choice([0, 0, 1, 2]))); fora = rc.sample(ids, min(len(ids), rc.choice([0, 0, 1])))
        semPromo, semPeso = rc.random() < .3, rc.random() < .3; tetoR = rc.choice([None, None, F(3), F(8), F("12.5")])
        vale = [it for it in itens if it["id"] not in fora and not (semPromo and it["promo"]) and not (semPeso and it["peso"]) and ((not cats and not so) or it["cat"] in cats or it["id"] in so)]
        tot = lambda l: sum((x["q"] * x["p"] for x in l), F(0)); fol = lambda l: sum((x["q"] * (x["p"] - x["f"]) for x in l), F(0))
        sub, folga = tot(itens), fol(itens); minimo, auto, entrega = F(rc.choice([50, 100, 200])), F(rc.choice([0, 0, 5, 10])), F("9.9")
        tipo = rc.choice(["fixed", "pct", "shipping"]); val = F(rc.choice([5, 10, 25])) if tipo == "fixed" else F(rc.choice([5, 10, 15]), 100) if tipo == "pct" else F(0)
        livre = sub >= minimo; d = min(folga, cent(sub * auto / 100)) if livre else F(0)
        # quando só parte da sacola vale, essa parte carrega a sua fatia do desconto automático
        base = sub - d if len(vale) == len(itens) else cent(tot(vale) - d * tot(vale) / sub)
        c = F(0) if not vale or tipo == "shipping" else min(base, val) if tipo == "fixed" else cent(base * val)
        if tetoR is not None: c = min(c, tetoR)
        c = max(F(0), min(c, folga - d, fol(vale))); fr = F(0) if livre or (tipo == "shipping" and vale) else entrega
        out["cupom"].append(dict(items=[dict(id=x["id"], q=x["q"], p=s(x["p"]), f=s(x["f"]), cat=x["cat"], promo=x["promo"], bulk=x["peso"]) for x in itens], cats=cats, only=so, out=fora, noPromo=semPromo, noBulk=semPeso,
            max=s(tetoR) if tetoR is not None else None, minOrder=s(minimo), auto=s(auto), fee=s(entrega), coupon=tipo, value=s(val), valid=bool(vale), discount=s(d), couponDiscount=s(c), total=s(sub - d - c + fr)))
    # ---- resultado do pedido
    for i in range(n * 2):
        linhas = []
        for _ in range(r.randint(1, 7)):
            rec = D(r, 1, 120); desc = cent(rec * F(r.randint(0, 20), 100)); linhas.append(dict(rev=rec - desc, disc=desc, cost=D(r, .1, 30, 4), q=F(r.randint(1, 40), 4)))
        fre = F(r.choice(["0", "9.9"])); total = sum((l["rev"] for l in linhas), F(0)) + fre
        dev = F(0) if r.random() < .6 else total if r.random() < .2 else cent(total * F(r.randint(1, 90), 100))
        x = dict(fee=D(r, 0, 5), inst=r.choice([1, 1, 1, 2, 6, 12]), extra=D(r, 0, 3), tax=D(r, 0, 10), pack=D(r, 0, 4), log=D(r, 0, 12), other=D(r, 0, .5))
        real = D(r, 0, 6) if r.random() < .4 else None; recf = D(r, 0, 1) if dev else F(0); merc = D(r, 0, 9) if dev else F(0)
        # regra: cada parcela fecha em centavos e o resultado é a subtração delas
        trib = cent((total - dev) * x["tax"] / 100); cmv = max(F(0), cent(sum((l["cost"] * l["q"] for l in linhas), F(0))) - merc)
        taxa = max(F(0), (real if real is not None else cent(total * (x["fee"] + (x["extra"] * (x["inst"] - 1))) / 100)) - recf)
        out_ = cent(x["other"] * sum((l["q"] for l in linhas), F(0))); liq = total - dev - trib
        out["pedido"].append(dict(lines=[{k: s(v) for k, v in l.items()} for l in linhas], delivery=s(fre), total=s(total), returns=s(dev), real=s(real) if real is not None else None,
            feeBack=s(recf), goods=s(merc), inst=x["inst"], **{k: s(x[k]) for k in ("fee", "extra", "tax", "pack", "log", "other")},
            gross=s(total + sum((l["disc"] for l in linhas), F(0))), net=s(cent(liq)), cogs=s(cent(cmv)), grossResult=s(cent(liq - cmv)), feeOut=s(cent(taxa)),
            contribution=s(cent(liq - cmv - taxa - x["pack"] - x["log"] - out_))))
    # ---- despesa mensal proporcional e ponto de equilíbrio
    import calendar, datetime as dt
    for i in range(n):
        a = dt.date(2026, 1, 1) + dt.timedelta(days=r.randint(0, 330)); b = a + dt.timedelta(days=r.randint(0, 75)); mes = dt.date(2026, r.randint(1, 12), 1); v = D(r, 10, 5000)
        dias = calendar.monthrange(mes.year, mes.month)[1]
        dentro = sum(1 for d in range(dias) if a <= mes + dt.timedelta(days=d) <= b)
        out["rateio"].append(dict(a=str(a), b=str(b), month=str(mes), amount=s(v), result=s(v * dentro / dias)))
        fixo, contr, fat, k, dop = D(r, 100, 9000), D(r, -200, 6000), D(r, 500, 30000), r.randint(3, 400), r.choice([None, 22, 26, 30])
        ok = k >= 5 and contr > 0
        ped = math.ceil(fixo / (contr / k)) if ok else None
        out["equilibrio"].append(dict(fixed=s(fixo), contribution=s(contr), revenue=s(fat), n=k, days=dop, required=s(cent(fixo / (contr / fat))) if ok else None, orders=ped, perDay=math.ceil(F(ped, dop)) if ok and dop else None))
    # ---- quanto do custo cada porção consome
    for venda, un, rot, q in [("kg", "1 kg", "500g", "0.5"), ("kg", "1 kg", "1 kg", "1"), ("kg", "1 kg", "2 kg", "2"), ("kg", "1 kg", "15 kg (-15%)", "15"), ("kg", "2 kg", "1 kg", "0.5"),
        ("kg", "2 kg", "4 kg", "2"), ("kg", "500g", "500g", "1"), ("kg", "500g", "2× 500g", "2"), ("kg", "Pacote 1 kg", "2× Pacote 1 kg", "2"), ("kg", "1 un", "2 un", "2"), ("un", "Maço", "Maço", "1"),
        ("un", "1 un", "1 un", "1"), ("un", "10 un", "10 un", "1"), ("un", "Bandeja 500g", "Bandeja 500g", "1"), ("kg", "1 kg", "2 kg · Pronta hoje", "2"), ("kg", "Bandeja 300g", "2× Bandeja 300g", "2")]:
        out["porcao"].append(dict(sale=venda, unit=un, label=rot, result=q))
    return out

if __name__ == "__main__":
    n = int(sys.argv[2]) if len(sys.argv) > 2 else 15
    d = cenarios(n, int(sys.argv[3]) if len(sys.argv) > 3 else 20261222)
    json.dump(d, open(sys.argv[1], "w", encoding="utf-8"), ensure_ascii=False, separators=(",", ":"))
    print({k: len(v) for k, v in d.items()}, "total", sum(map(len, d.values())))
