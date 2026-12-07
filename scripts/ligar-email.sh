#!/bin/sh
# Roda NO SERVIDOR: pede a senha da caixa de e-mail, testa e grava no .env (a senha não aparece na tela).
set -e
cd /opt/fruvi
CAIXA="${1:-fruvi@newflowsys.cloud}"
printf 'Senha da caixa %s (nao aparece enquanto digita): ' "$CAIXA"
stty -echo; IFS= read -r SENHA; stty echo; echo
[ -n "$SENHA" ] || { echo "Senha vazia. Nada foi alterado."; exit 1; }

echo "Testando o login no servidor de e-mail..."
if ! SENHA="$SENHA" CAIXA="$CAIXA" python3 -c '
import os, smtplib
s = smtplib.SMTP("smtp.hostinger.com", 587, timeout=20)
s.starttls()
s.login(os.environ["CAIXA"], os.environ["SENHA"])
s.quit()
' 2>/dev/null; then
  echo "Nao consegui entrar: confira a senha e rode de novo. Nada foi alterado."
  exit 1
fi

# aspas simples: o Docker nao mexe em $ nem em outros simbolos da senha
ESCAPADA=$(printf '%s' "$SENHA" | sed "s/'/\\\\'/g")
umask 077
grep -v '^SMTP_' .env > .env.novo || true
{
  echo "SMTP_HOST=smtp.hostinger.com"
  echo "SMTP_PORT=587"
  echo "SMTP_USER=$CAIXA"
  printf "SMTP_PASSWORD='%s'\n" "$ESCAPADA"
  echo "SMTP_FROM='Fruvi <$CAIXA>'"
} >> .env.novo
mv .env.novo .env
chmod 600 .env
docker compose up -d fruvi-api >/dev/null 2>&1
echo "Pronto: e-mail ligado."
