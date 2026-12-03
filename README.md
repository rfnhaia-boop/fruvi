# Fruvi OS — Command Cockpit & App Mobile 100% Frutas

Protótipo interativo **Split-Screen** unindo o **Dashboard de Controle (Fruvi OS)** ao **App Mobile Fruvi (390×844)** com sincronização em tempo real — 100% focado em frutas selecionadas, exóticas e cestas (zero sucos).

## Principais Recursos

- **Visão Geral (Command Cockpit):** Curva SVG interativa de faturamento (`Hoje / 7 dias / 30 dias`), fila de despacho ao vivo sincronizada com `Pedidos` no celular e giro das frutas mais pedidas.
- **Produtos & Precificação Automática (`Custo + 70%`):**
  - Motor global de precificação com slider (`+10%` a `+200%`), atalhos (`50%`, `70%`, `85%`, `100%`) e aplicação em lote.
  - Edição inline de **Custo (R$)** e **% de Margem** em cada fruta com cálculo imediato de **Lucro unitário** e atualização ao vivo no app e na sacola.
  - Cadastro/edição via gaveta lateral (Slide-Over Drawer) com troca de foto pela galeria ou upload direto do computador.
- **Modalidades & Cestas:** Editor ao vivo das 5 modalidades (`Para sua Corrida`, `Energia pra Academia`, `Foco no Trabalho`, `Sobremesa da Noite`, `Café da Manhã`) e das 3 cestas (`Semanal`, `Quinzenal` e `Só 1 mês · 4 entregas`).
- **Campanhas, Meta & Cupons:** Edição ao vivo dos slides do carrossel principal, régua de desconto/frete grátis e cupons da sacola.
- **Pedidos & Central de Conversas:** Rastreamento sincronizado e chat bidirecional entre o cliente no app e a equipe no dashboard.
- **Geolocalização GPS & Quiz:** Radar SVG de raio de entrega (`3–25 km`), gestão de condomínios/bairros conectados ao seletor GPS do celular e construtor do Quiz de Gosto.

## Como Executar

Basta abrir `index.html` diretamente no navegador (todas as 38 imagens já estão embutidas) ou publicar via **GitHub Pages / Vercel / Netlify**.

## Como Recompilar após Editar `src/`

Edite `src/fruvi-os-template.html` e execute no PowerShell:

```powershell
.\scripts\build.ps1
```
