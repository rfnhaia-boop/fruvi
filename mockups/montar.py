# Aplica a tela 1 nova na maquete e embute as imagens (a previa nao carrega arquivos soltos).
import base64, os, re, io
here = os.path.dirname(os.path.abspath(__file__))
path = os.path.join(here, "completar-cadastro.html")
html = open(path, encoding="utf-8").read()
imgs = {n[:-5]: "data:image/webp;base64," + base64.b64encode(open(os.path.join(here, "avatares", "maquete", n), "rb").read()).decode()
        for n in sorted(os.listdir(os.path.join(here, "avatares", "maquete"))) if n.endswith(".webp")}
data = "const IMG = {" + ",".join(f'"{k}":"{v}"' for k, v in imgs.items()) + "}; // imagens embutidas"
html, n = re.subn(r"const IMG = \{.*?\}; // imagens embutidas", lambda m: data, html, count=1, flags=re.S)
assert n == 1
open(path, "w", encoding="utf-8", newline="").write(html)
print(len(imgs), len(html))
