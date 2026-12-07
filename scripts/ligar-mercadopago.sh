#!/bin/sh
# Roda NO SERVIDOR. Recebe pela entrada duas linhas (Access Token e assinatura do webhook),
# confere e grava no .env. Quem manda as linhas e o scripts/ligar-mercadopago.ps1, no computador.
# Nada das chaves aparece na tela.
set -e
cd "${FRUVI_DIR:-/opt/fruvi}"

# tira quebras de linha do Windows e outros sinais invisiveis
limpar() { printf '%s' "$1" | tr -cd 'A-Za-z0-9_-'; }
IFS= read -r L1 || L1=''
IFS= read -r L2 || L2=''
TOKEN=$(limpar "$L1")
SEGREDO=$(limpar "$L2")

case "$TOKEN" in
  APP_USR-*) ;;
  *) echo "O Access Token nao chegou certo. Nada foi alterado."; exit 1 ;;
esac
[ ${#SEGREDO} -ge 48 ] || { echo "A assinatura nao chegou completa. Nada foi alterado."; exit 1; }

echo "Testando a chave no Mercado Pago..."
RESPOSTA=$(printf 'Authorization: Bearer %s\n' "$TOKEN" | curl -s -w '\n%{http_code}' -H @- https://api.mercadopago.com/users/me)
CODIGO=$(printf '%s\n' "$RESPOSTA" | tail -n 1)
[ "$CODIGO" = "200" ] || { echo "O Mercado Pago recusou a chave (codigo $CODIGO). Nada foi alterado."; exit 1; }
CONTA=$(printf '%s' "$RESPOSTA" | sed -n 's/.*"nickname" *: *"\([^"]*\)".*/\1/p' | head -n 1)

umask 077
grep -v '^MP_ACCESS_TOKEN=\|^MP_WEBHOOK_SECRET=' .env > .env.novo || true
{
  echo "MP_ACCESS_TOKEN=$TOKEN"
  echo "MP_WEBHOOK_SECRET=$SEGREDO"
} >> .env.novo
mv .env.novo .env
chmod 600 .env
docker compose up -d fruvi-api >/dev/null 2>&1
echo "Pronto: Pix, cartao e aviso de pagamento ligados. Conta: ${CONTA:-sem apelido}"
