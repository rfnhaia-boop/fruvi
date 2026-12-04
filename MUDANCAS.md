# Fruvi: o que mudou desde a versão original

Versão original recebida: commit `b422fba` ("Fruvi OS Command Cockpit + App Mobile 100% Frutas e Precificação Custo + 70%"), de 03/12/2026.
Este documento lista tudo o que foi feito depois dela, até 04/12/2026.

## Como o projeto está organizado

- **Código:** tudo continua em `src/fruvi-os-template.html`, com o app e o painel no mesmo arquivo.
- **Build:** `scripts/build.ps1` gera o `index.html` com todas as imagens embutidas, a partir de `assets/images.json`.
- **Testes:** `node scripts/teste/harness.js src/fruvi-os-template.html`. São 4 blocos e todos passam (T1 a T4).
- **Git:**
  - Branch `app-design-food`. O commit `124ecdd` tem a primeira parte do trabalho.
  - Tudo o que foi feito depois disso **ainda não está commitado**. Isso inclui as mudanças no template, no `images.json`, no `test.js` e as pastas novas `assets/campanhas/` e `assets/produtos/`.
  - A `main` continua na versão original.
- **Funções novas:** o código novo do app usa o prefixo `dd` (por exemplo `ddGo`, `ddDayPicker`, `ddCompleteSugestoes`). O README antigo ainda descreve a versão original.

---

## 1. Identidade visual

- **App:** redesenhado inteiro a partir do kit de referência "Design Food", com fundo preto e vermelho.
  - Vermelho principal `#FF080A`. Vermelho de apoio `#FF3B45`, usado só em detalhes pequenos.
  - Fundo `#121212`, cards `#1E1D1D`, campos `#2B2929`, texto secundário `#9C9A9A`.
  - Verde `#4ADE80` só com sentido de status: verificado, grátis, desconto.
- **Regra de cor:** existe um vermelho só em tudo que é sólido (texto, botão, ícone). Fundos grandes podem ter um degradê discreto, de `#FF161C` a `#FF080A` a `#E00007`.
- **Tipografia:**
  - Roboto em toda a interface.
  - Shrikhand só nas frases de assinatura: "Hortifrúti fresco", "Acesse sua conta", "Crie sua conta" e "Descubra as cestas da semana".
- **Marca:** a logo redonda saiu. A marca agora é a palavra "fruvi" em prata (`assets/wordmark-fruvi-prata.png`).
- **Escolha de cor do app:** foi removida, e o app tem um tema só.
- **Painel (dashboard):** recebeu a mesma identidade.
  - O verde foi trocado pelo vermelho, via `@theme`, que remapeia as cores `emerald` e `lime`.
  - Fundo `#121212`, cards `#1E1D1D` e fonte Roboto.
  - O topo ficou só com a marca prata.
- **Painel responsivo:**
  - Usa container queries no `#osWorkspace` (`@container`; `lg:` virou `@4xl:`, `md:` virou `@2xl:`, `sm:` virou `@lg:`).
  - Grades automáticas em produtos e galeria.
  - No modo Split, o celular ao lado fica limitado a 30% da largura.

## 2. App do cliente: telas

As 4 abas fixas são Início, Busca, Sacola e Perfil. A aba ativa aparece com uma bolinha vermelha e o nome.

1. **Abertura:**
   - Splash vermelho e onboarding com deslizar.
   - Login e cadastro numa tela só: e-mail, Apple ou Google.
   - Carregamento de 3 segundos com bolinhas brancas.
2. **Início:**
   - Saudação com nome e cidade, e a busca.
   - "O que vai na sua feira?": grade de 4 colunas com Frutas, Cítricas, Tropicais, Folhas, Legumes, Raízes, Temperos e Ver tudo.
   - Seleções para cada rotina.
   - Banner de campanha.
   - Mais vendidos, Linha premium, "Preço de feira" (ofertas) e Cestas da semana.
3. **Listas por categoria:** frutas, legumes, folhas, temperos etc., com pílulas de filtro.
4. **Busca:** com sugestões e resultados.
5. **Produto:**
   - Foto grande, descrição e kcal por 100 g (tabela TACO).
   - Escolha da porção, "Leve junto" e favorito.
6. **Seleções:** Corrida, Academia, Receitas, Churrasco e Café da manhã.
   - Os itens já vêm marcados e o botão soma tudo ("Adicionar 6 itens").
   - "Desmarcar todos" está disponível.
7. **Cestas:**
   - Lista das 3 cestas e a tela de cada uma, com itens, frequência, dia e horário.
8. **Sacola:**
   - Itens com contador e lixeira, e aviso de quanto falta para o frete grátis.
   - "Complete e ganhe frete grátis": 4 sugestões com "+" direto, que aparecem só abaixo de R$ 150 e somem quando o frete é liberado.
9. **Pagamento:** endereço, cupom e forma de pagamento.
   - "Quando você quer receber": dia (Ter/Qui/Sáb) e horário, com o mesmo seletor da cesta.
10. **Pós-compra:**
    - Tela "Parabéns" com o dia e o horário agendados.
    - Rastreio com mapa e "Entrega agendada".
    - Notificações.
11. **Perfil e Meus pedidos**, com "Peça de novo".

Saíram do app: kits por distância (5/10 km), quiz, maturação, escolha de cor, carrossel de banners antigo e categoria Exóticas.

## 3. Catálogo e produtos

- **Tabela do fornecedor:** o catálogo inteiro foi cadastrado a partir dela (Good Fruits, 01/12/2026).
  - São 90 produtos cadastrados e **84 visíveis** no app.
  - Por categoria: 25 frutas, 25 legumes, 10 folhas, 9 raízes, 12 temperos e 3 outros.
  - 48 produtos são vendidos por kg e 36 por unidade, bandeja ou maço.
- **Campos novos por produto:**
  - `cost`: custo.
  - `boxCost`: custo da caixa.
  - `supplier`: nome na tabela do fornecedor.
  - `sale`: kg ou unidade.
  - `markupPct`, `description` e kcal.
- **Duplicadas:** 6 ficaram escondidas no app e continuam no painel. São Cebola Cx 4, Batata Diversa, Beterraba Graúda, Cenoura Graúda, Cheiro-verde Industrial e Melão Tipo 6.
- **Nomes para o cliente:** alguns foram renomeados (Cebola, Batata, Melão Amarelo, Coentro, Salsa). O nome do fornecedor continua no campo `supplier`.
- **Caixa fechada:** não aparece no app por enquanto (`DD_SHOW_BOX_IN_APP = false`). O preço da caixa existe só no painel.
- **Vitrines sem repetição:** o mesmo produto não aparece em duas vitrines.
  - `DD_BESTSELLERS`: 10 básicos.
  - `DD_PREMIUM_ORDER`: 8 nobres.
  - `DD_OFFERS`: 6 ofertas.
- **Produtos sem foto:** ficam desligados (`active:false`). Hoje todos têm foto.

## 4. Fotos

- **Produtos:** os 90 têm foto, no padrão de estúdio.
  - Fundo grafite liso, em degradê radial de `#3A3A3A` a `#161616`.
  - Luz lateral suave e cor forte.
  - A fruta aparece inteira e, quando dá, também cortada.
  - Gotinhas finas só na casca, nunca no fundo.
  - Chaves `p_<id>` em `assets/images.json`.
- **Categorias:** Frutas, Folhas, Legumes etc., no mesmo padrão.
- **Cestas:** palha (Frutas), caixote de madeira (Feira) e caixa preta (Premium).
- **Seleções:** pessoas em estúdio grafite segurando o alimento.
- **Campanhas:** 4 fotos, em `assets/campanhas/`.
- **Banner "Ofertas da semana":** chave `ofertas`.
- **Regra dos banners:** o texto fica numa coluna e a foto em outra. Nenhum texto passa por cima da foto.

## 5. Regras de negócio

- **Preço de venda:** é o custo mais a margem.
  - O painel tem uma régua com 3 opções: **+50%, +60% e +70%** (padrão 70%).
  - Um toque recalcula todos os produtos, as caixas e os itens que já estão na sacola (`OS_MARKUP_OPTIONS`, `osApplyGlobalMarkup`).
- **Porções** (produtos por kg):

  | Porção | Preço |
  |---|---|
  | 500 g | 0,55 × preço do kg |
  | 1 kg | preço do kg |
  | 2 kg | 1,9 × preço do kg (5% off) |
  | "+ de 2 kg" (3 a 30 kg) | n × 0,95 × preço do kg |

- **Frete:** R$ 15 abaixo de R$ 150 e grátis a partir de R$ 150. Não existe desconto automático no pedido.
- **Cupons:**
  - BEMVINDO15: 15%.
  - FRUVI10: R$ 10.
  - FRETEZERO: frete grátis.
- **Cestas** (o preço cheio é a soma avulsa dos itens):

  | Cesta | Só uma vez | Quinzenal (−5%) | Semanal (−10%) |
  |---|---|---|---|
  | Frutas da Semana (~7,5 kg) | R$ 72,90 | R$ 68,90 | R$ 64,90 |
  | Feira Completa (~13 kg) | R$ 155,90 | R$ 147,90 | R$ 139,90 |
  | Premium (~5 kg) | R$ 126,90 | R$ 119,90 | R$ 113,90 |

  - O plano de 1 mês foi removido.
  - Os IDs internos continuam os antigos: `feira-casa`, `familia-ceasa` e `reserva-exoticas`.
- **Entrega:**
  - Dias: terça, quinta e sábado.
  - Horários: 07h–09h, 11h–13h e 17h–19h.
  - O pedido guarda `when`, `dayId` e `slot`.
- **Seleções:**
  - Os itens estão em `DD_MOMENTS`.
  - O campo `half` faz o item de quilo entrar com 500 g.

## 6. Painel (dashboard)

- **Produtos:**
  - Abre na **Tabela de preços**, com os campos custo, venda, custo da caixa, venda da caixa e a chave "No app".
  - Tem filtros (Todos, No app, Sem foto, Com caixa) e busca.
  - A régua de margem fica no topo. A aba alterna com a Vitrine.
- **Modalidades & Cestas:** as Modalidades são as mesmas seleções do app (`DD_MOMENTS`).
- **Campanhas:** 4 campanhas com as fotos novas.
  1. Primeira compra, que aplica o cupom BEMVINDO15.
  2. Café da manhã.
  3. Feira da semana.
  4. Frete grátis acima de R$ 150.

  O banner segue o padrão do app: card grafite com a foto à direita. A ordem final das campanhas ainda vai ser definida.
- **Galeria:** mostra só as fotos usadas no app.
- **Pedidos & Chat:** mostram o dia e o horário escolhidos pelo cliente.
- **Textos:** os sobretítulos das abas foram removidos.

## 7. Textos

- A marca escreve sempre **"para"**, nunca "pra" ou "pro". Todos os textos do app foram corrigidos.
- Foram removidos dados inventados, como nota 4.9, "colhido às 04h" e preço riscado falso.

## 8. O que ainda é protótipo (precisa de back-end)

- **Dados:** não existe servidor. Produtos, pedidos, sacola e cupons ficam na memória da página.
- **Login e pagamento:** são simulados.
- **Datas de entrega:** estão fixas no código (08, 10 e 12 de dezembro). Precisam vir de um calendário real.
- **Mapa do rastreio e chat:** são simulados.
- **Campanha "Entrega refrigerada na sua porta":** o texto é ilustrativo.
- **Imagens:** ficam embutidas no `index.html` (cerca de 6,7 MB). Em produção, devem ir para armazenamento de arquivos.
- **Aba "GPS, App & Quiz" do painel:** ainda é da versão original. O quiz não existe mais no app.
- **Preço por unidade:** falta confirmar a unidade de venda do alho-poró e da cebolinha.

## Materiais de apoio

- **Manual do App:** cores, tipografia, fotos, telas e regras, em 80 páginas. https://claude.ai/artifact/HZbcYKoGkMtbkScHmxJdZU
- **Fotolivro do App:** só as telas do app e do painel. https://claude.ai/artifact/1Wt3Ha4W44fBxRLRyUV5Mr
