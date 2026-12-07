#!/bin/sh
# Roda NO SERVIDOR. Recebe pela entrada a assinatura secreta do webhook e compara com a do .env.
# Se for diferente, troca. A assinatura nunca aparece na tela.
set -e
cd "${FRUVI_DIR:-/opt/fruvi}"

IFS= read -r LINHA || LINHA=''
NOVA=$(printf '%s' "$LINHA" | tr -cd 'A-Za-z0-9')
[ ${#NOVA} -ge 48 ] || { echo "A assinatura nao chegou completa. Nada foi alterado."; exit 1; }

ATUAL=$(sed -n 's/^MP_WEBHOOK_SECRET=//p' .env | tr -cd 'A-Za-z0-9')
if [ "$NOVA" = "$ATUAL" ]; then
  echo "BATE: o servidor ja tem essa assinatura. Nada foi alterado."
  exit 0
fi

umask 077
grep -v '^MP_WEBHOOK_SECRET=' .env > .env.novo || true
echo "MP_WEBHOOK_SECRET=$NOVA" >> .env.novo
mv .env.novo .env
chmod 600 .env
docker compose up -d fruvi-api >/dev/null 2>&1
echo "CORRIGIDO: a assinatura do servidor era outra. Troquei e reiniciei o site."
