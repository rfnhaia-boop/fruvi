/* Fruvi OS · Inteligência de preço (central, gaveta do produto e caixa de aprovação).
   Carregado só pelo painel. Não calcula preço: mostra o que o servidor calculou. */
(function () {
  const P = {
    rows: null, meta: null, denied: false, loading: false, error: '', at: 0,
    filter: 'all', q: '', tab: 'produtos', open: {}, settings: null, market: null, suppliers: null,
    box: null, boxAt: 0, sel: new Set(), edits: {}, msg: '', smart: {}, draft: {}, allBox: false
  };
  // o painel redesenha sozinho: o que foi digitado nos formulários precisa sobreviver
  const remember = e => { const t = e.target; if (t.id && /^(regra|cfg|mkt|promo)/.test(t.id)) P.draft[t.id] = t.type === 'checkbox' ? t.checked : t.value; };
  document.addEventListener('input', remember, true);
  document.addEventListener('change', remember, true);
  const checked = (id, fallback) => (P.draft[id] ?? fallback) ? 'checked' : '';
  const forget = prefix => Object.keys(P.draft).filter(k => k.startsWith(prefix)).forEach(k => delete P.draft[k]);
  let cols;
  try { cols = JSON.parse(localStorage.getItem('fruvi_precos_cols') || 'null'); } catch {}

  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const brl = v => v == null || v === undefined ? '—' : Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  const pct = v => v == null || v === undefined ? '—' : Number(v).toLocaleString('pt-BR', { maximumFractionDigits: 2 }) + '%';
  const day = v => v ? new Date(String(v).length === 10 ? v + 'T12:00:00' : v).toLocaleDateString('pt-BR') : '—';
  const num = v => { const n = parseFloat(String(v ?? '').replace(',', '.')); return isNaN(n) ? null : n; };
  const COLORS = { excellent: '#A1CC29', healthy: '#A1CC29', attention: '#FBBE24', limit: '#FB923C', review: '#DE5752', loss: '#DE5752', pending: '#A1A1AA' };
  const ACTIONS = { raise: 'Subir', lower: 'Baixar', promote: 'Criar promoção', keep: 'Manter', review_supplier: 'Rever fornecedor', review_presentation: 'Rever apresentação', suspend: 'Avaliar suspensão', hold_no_info: 'Falta informação' };
  const CONF = { high: 'alta', medium: 'média', low: 'baixa' };
  const FILTERS = [['all', 'Todos'], ['cost_up', 'Custo subiu'], ['cost_down', 'Custo caiu'], ['loss', 'Prejuízo'], ['low_margin', 'Margem baixa'],
    ['above_market', 'Acima do mercado'], ['below_market', 'Abaixo do mercado'], ['no_reference', 'Sem referência'], ['no_cost', 'Sem custo'], ['pending', 'Para aprovar']];
  const chip = (text, color) => `<span class="inline-flex items-center h-[22px] px-2 rounded-full text-[11px] font-semibold whitespace-nowrap" style="background:${color}22;color:${color};">${esc(text)}</span>`;
  const note = text => `<div class="text-[12px] text-zinc-400">${esc(text)}</div>`;

  async function api(path, method = 'GET', body) {
    let token = window.FruviApi?.token || '';
    try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
    const res = await fetch((window.FRUVI_API_BASE || '') + path, {
      method, cache: 'no-store', body: body ? JSON.stringify(body) : undefined,
      headers: { Authorization: 'Bearer ' + token, ...(body ? { 'Content-Type': 'application/json' } : {}) }
    });
    const data = res.status === 204 ? {} : await res.json().catch(() => ({}));
    if (!res.ok) throw Object.assign(new Error(data.error || ('Erro ' + res.status)), { status: res.status, data });
    return data;
  }
  const fail = e => { if (e.status === 403) P.denied = true; else P.error = e.message; };
  const redraw = () => { if (state.osTab === 'products' || state.osTab === 'inbox') renderDashboard(); };

  /* ---------- central ---------- */
  function load(force) {
    if (P.loading || P.denied || (!force && P.rows && Date.now() - P.at < 30000)) return;
    P.loading = true;
    Promise.all([api('/api/pricing/products'), api('/api/pricing/settings')])
      .then(([d, s]) => { P.rows = d.rows; P.meta = d; P.settings = s; P.error = ''; })
      .catch(fail)
      .finally(() => { P.loading = false; P.at = Date.now(); redraw(); });
  }

  const moved = v => v == null ? '—' : `${v > 0 ? '+' : ''}${pct(v)}`;
  const validity = r => { if (!r.market.count) return 'sem pesquisa'; const left = P.meta.marketValidityDays - r.market.newestAgeDays; return left > 0 ? `pesquisa vale ${left} dia${left > 1 ? 's' : ''}` : 'pesquisa vence hoje'; };
  const DECIDED = { pending: ['Para aprovar', '#FBBE24'], postponed: ['Adiada', '#A1A1AA'], review: ['Em revisão', '#FB923C'], applied: ['Aplicada', '#A1CC29'], rejected: ['Recusada', '#A1A1AA'], kept: ['Mantido o atual', '#A1A1AA'], reverted: ['Desfeita', '#A1A1AA'] };
  const approval = r => { const a = P.meta?.approvals?.[r.id]; if (!a) return '<span class="text-zinc-400">sem sugestão</span>'; const [label, color] = DECIDED[a.status] || [a.status, '#A1A1AA']; return `${chip(label, color)}<div class="text-[11px] text-zinc-400 mt-1">${brl(a.appliedPrice ?? a.proposedPrice)}${a.decidedAtUtc ? ' · ' + day(a.decidedAtUtc) : ''}</div>`; };
  const COLS = [
    ['strategy', 'Estratégia', r => `<span class="text-zinc-300">${esc(r.rule.label)}</span><div class="text-[11px] text-zinc-400">+${pct(r.rule.surchargePct)} sobre tabela</div>`],
    ['prevCost', 'Custo anterior', r => brl(r.previousCost)],
    ['cost', 'Custo atual', r => `<span class="${r.flags.includes('cost_up') ? 'text-amber-300' : ''}">${brl(r.cost)}</span>`],
    ['price', 'Venda atual', r => `<span class="font-semibold text-white">${brl(r.price)}</span>`],
    ['rulePrice', 'Calculada', r => brl(r.rulePrice)],
    ['minimum', 'Mínimo', r => brl(r.minimum.price) + (r.minimum.complete || r.minimum.price == null ? '' : ' <span title="Só o piso sobre o custo" class="text-amber-300">*</span>')],
    ['market', 'Mercado', r => r.market.count ? `${brl(r.market.median)}<div class="text-[11px] ${r.market.position === 'above' ? 'text-amber-300' : 'text-zinc-400'}">${r.market.differencePct > 0 ? '+' : ''}${pct(r.market.differencePct)} · ${r.market.count}</div>` : '<span class="text-zinc-400">sem ref.</span>'],
    ['proposed', 'Recomendado', r => `<span class="font-semibold" style="color:#A1CC29;">${brl(r.advice.proposedPrice)}</span>`],
    ['margin', 'Margem', r => pct(r.current.contributionMarginPct)],
    ['health', 'Situação', r => chip(r.health.label, COLORS[r.health.key] || '#A1A1AA')],
    ['list', 'Tabela', r => `${brl(r.listPrice)}<div class="text-[11px] text-zinc-400">${r.previousListPrice == null ? 'sem anterior' : `era ${brl(r.previousListPrice)} · ${moved(r.listChangePct)}`}</div>`],
    ['range', 'Menor e maior', r => r.market.count ? `${brl(r.market.min)}<div class="text-[11px] text-zinc-400">até ${brl(r.market.max)}</div>` : '<span class="text-zinc-400">sem ref.</span>'],
    ['gross', 'Margem bruta', r => pct(r.current.grossMarginPct)],
    ['payments', 'Sobra por pagamento', r => r.payments.map(x => `<div class="flex justify-between gap-3"><span class="text-zinc-400">${x.label}</span><span>${x.contribution == null ? '—' : `${brl(x.contribution)} · ${pct(x.marginPct)}`}</span></div>`).join('')],
    ['discount', 'Pode descontar', r => r.maxDiscountPct == null ? '—' : pct(r.maxDiscountPct)],
    ['trust', 'Confiança', r => `${CONF[r.advice.confidence]}<div class="text-[11px] text-zinc-400">${validity(r)}</div>`],
    ['approval', 'Aprovação', r => approval(r)]
  ];
  // colunas a mais: começam escondidas para a tabela não ficar larga; a ficha do produto mostra tudo
  const EXTRA = ['list', 'range', 'gross', 'payments', 'discount', 'trust', 'approval'];
  const visibleCols = () => COLS.filter(c => cols ? cols.includes(c[0]) : !EXTRA.includes(c[0]));
  function toggleCol(key, on) {
    const set = new Set(visibleCols().map(c => c[0]));
    on ? set.add(key) : set.delete(key);
    cols = [...set];
    try { localStorage.setItem('fruvi_precos_cols', JSON.stringify(cols)); } catch {}
    P.colsOpen = true;
    redraw();
  }

  const shown = () => (P.rows || []).filter(r => (P.filter === 'all' || r.flags.includes(P.filter)) && (!P.q || r.name.toLowerCase().includes(P.q.toLowerCase())));
  const photo = r => { const src = r.image || (typeof getProd === 'function' && getProd(r.id)?.img) || ''; return src ? `<img src="${esc(src)}" alt="" class="w-9 h-9 rounded-[10px] object-cover shrink-0 bg-zinc-950">` : '<div class="w-9 h-9 rounded-[10px] bg-white/5 shrink-0"></div>'; };

  function listHtml() {
    const rows = shown(), used = visibleCols();
    if (!rows.length) return `<div class="os-glass rounded-[22px] p-8 text-center text-[13px] text-zinc-400">Nenhum produto neste filtro.</div>`;
    return `
      <div class="hidden @3xl:block os-glass rounded-[22px] overflow-x-auto thin-scroll">
        <table class="w-full text-[12.5px] tabular-nums text-zinc-300">
          <thead><tr class="text-left text-[11px] uppercase tracking-[0.08em] text-zinc-400 bg-white/[0.025]">
            <th class="p-3 sticky left-0 bg-[#1a1a1f]">Produto</th>${used.map(c => `<th class="p-3 whitespace-nowrap">${c[1]}</th>`).join('')}<th class="p-3">Ação</th></tr></thead>
          <tbody>${rows.map(r => `<tr class="lg-row ${r.active ? '' : 'opacity-50'}">
            <td class="p-3 sticky left-0 bg-[#1a1a1f]"><div class="flex items-center gap-2.5 min-w-[170px]">${photo(r)}<div class="min-w-0"><div class="font-semibold text-white truncate">${esc(r.name)}</div><div class="text-[11px] text-zinc-400">${esc(r.unit)}</div></div></div></td>
            ${used.map(c => `<td class="p-3 align-middle whitespace-nowrap">${c[2](r)}</td>`).join('')}
            <td class="p-3"><button class="lg-btn-glass lg-btn-sm whitespace-nowrap" title="${esc(r.advice.reason)}" onclick="FruviPrecos.openProduct('${esc(r.id)}')">${ACTIONS[r.advice.action] || 'Ver'}</button></td></tr>`).join('')}
          </tbody>
        </table>
      </div>
      <div class="@3xl:hidden space-y-2.5">${rows.map(r => `
        <div class="os-glass rounded-[18px] p-3.5">
          <button class="w-full flex items-center gap-2.5 text-left cursor-pointer" onclick="FruviPrecos.expand('${esc(r.id)}')" aria-expanded="${!!P.open[r.id]}">
            ${photo(r)}<div class="flex-1 min-w-0"><div class="text-[14px] font-semibold text-white truncate">${esc(r.name)}</div>
              <div class="text-[12px] text-zinc-400 tabular-nums">${brl(r.price)}${r.advice.proposedPrice !== r.price ? ` → <span style="color:#A1CC29;">${brl(r.advice.proposedPrice)}</span>` : ''} · ${pct(r.current.contributionMarginPct)}</div></div>
            ${chip(r.health.label, COLORS[r.health.key] || '#A1A1AA')}
          </button>
          ${P.open[r.id] ? `<div class="mt-3 grid grid-cols-2 gap-2.5 text-[12.5px] text-zinc-300 tabular-nums">${used.filter(c => c[0] !== 'health').map(c => `<div><div class="text-[10.5px] text-zinc-400">${c[1]}</div>${c[2](r)}</div>`).join('')}</div>
          <div class="mt-2 text-[12px] text-zinc-400">${esc(r.advice.reason)}</div>
          <button class="lg-btn-glass lg-btn-sm mt-2" onclick="FruviPrecos.openProduct('${esc(r.id)}')">Abrir · ${ACTIONS[r.advice.action] || 'Ver'}</button>` : ''}
        </div>`).join('')}</div>`;
  }

  function productsTab() {
    const count = k => k === 'all' ? P.rows.length : P.rows.filter(r => r.flags.includes(k)).length;
    return `
      <div class="flex flex-wrap items-center gap-2.5">
        <div class="relative flex-1 min-w-[200px]">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" class="absolute left-3.5 top-1/2 -translate-y-1/2 text-zinc-400 pointer-events-none"><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/></svg>
          <input id="precoBusca" value="${esc(P.q)}" oninput="FruviPrecos.search(this.value)" placeholder="Buscar produto..." class="w-full h-[34px] pl-9 pr-4 rounded-full lg-cost-box text-xs text-white placeholder-zinc-400 outline-none"></div>
        <div class="flex flex-wrap items-center gap-1.5">${FILTERS.filter(f => f[0] === 'all' || count(f[0])).map(([k, l]) => `<button class="lg-btn-glass ${P.filter === k ? 'active' : ''}" onclick="FruviPrecos.setFilter('${k}')"><span>${l}</span><span class="${P.filter === k ? 'text-zinc-600' : 'text-zinc-400'} tabular-nums">${count(k)}</span></button>`).join('')}
          <details class="relative hidden @3xl:block" ${P.colsOpen ? 'open' : ''} ontoggle="FruviPrecos.colsOpen(this.open)"><summary class="lg-btn-glass cursor-pointer list-none">Colunas</summary>
            <div class="fk-pop absolute right-0 z-20 mt-2 w-60 p-4 space-y-2.5 max-h-[420px] overflow-y-auto thin-scroll">${COLS.map(c => `<label class="flex items-center gap-2.5 text-[12.5px] text-zinc-200 cursor-pointer"><input type="checkbox" ${visibleCols().includes(c) ? 'checked' : ''} onchange="FruviPrecos.toggleCol('${c[0]}', this.checked)">${c[1]}</label>`).join('')}</div></details></div>
      </div>
      <div id="precoLista">${listHtml()}</div>`;
  }

  /* ---------- regras ---------- */
  const field = (label, inner) => `<label class="block text-[12px] text-zinc-400 min-w-0">${label}<div class="mt-1.5">${inner}</div></label>`;
  const input = (id, extra = '') => `<input id="${id}" class="fk-in" ${P.draft[id] === undefined ? extra : extra.replace(/value="[^"]*"/, '') + ` value="${esc(P.draft[id])}"`}>`;
  const select = (id, options, value, extra = '') => `<select id="${id}" class="fk-in" ${extra}>${options.map(([k, l]) => `<option value="${esc(k)}" ${k === (P.draft[id] ?? value) ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const val = id => document.getElementById(id)?.value.trim() || '';

  function scopeOptions(scope) {
    const rows = P.rows || [];
    if (scope === 'product') return rows.map(r => [r.id, r.name]);
    if (scope === 'presentation') return rows.map(r => [`${r.id}|${r.unit}`, `${r.name} · ${r.unit}`]);
    if (scope === 'category') return [...new Set(rows.map(r => r.category))].map(c => [c, c]);
    if (scope === 'campaign') return (state.campaigns || []).map(c => [c.id, c.title || c.id]);
    return (P.suppliers || []).map(s => [String(s.id), s.name]);
  }
  function setScope(scope) {
    P.scope = scope;
    if (scope === 'supplier' && !P.suppliers) return api('/api/purchasing/suppliers').then(d => { P.suppliers = d.map(x => x.supplier); redraw(); }).catch(e => { P.suppliers = []; fail(e); redraw(); });
    redraw();
  }

  function rulesTab() {
    const s = P.settings, scope = P.scope || 'product';
    const names = Object.fromEntries(['product', 'presentation', 'category', 'campaign', 'supplier'].flatMap(k => scopeOptions(k).map(([id, l]) => [k + ':' + id, l])));
    const SCOPE = { campaign: 'Campanha', presentation: 'Apresentação', product: 'Produto', supplier: 'Fornecedor', category: 'Categoria' };
    return `
      <div class="os-glass rounded-[22px] p-5 space-y-3">
        <div class="text-[14px] font-semibold text-white">Regras de sugestão</div>
        ${note('Vale a mais específica: campanha, apresentação, produto, fornecedor, categoria e por último a política geral (+' + pct(s.surchargeOnListPct) + ' sobre a tabela). Regra não muda preço: só a sugestão.')}
        ${s.rules.map(r => `<div class="flex flex-wrap items-center justify-between gap-2 py-2 border-t border-white/[0.06] text-[12.5px] text-zinc-300">
          <div>${SCOPE[r.scope]} · <b class="text-white">${esc(names[r.scope + ':' + r.scopeKey] || r.scopeKey)}</b> · +${pct(r.surchargePct)}${r.minContributionMarginPct != null ? ` · margem mín. ${pct(r.minContributionMarginPct)}` : ''}${r.validFrom || r.validTo ? ` · ${day(r.validFrom)} a ${day(r.validTo)}` : ''}</div>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.removeRule(${r.id})">Remover</button></div>`).join('') || note('Nenhuma regra: todos seguem a política geral.')}
        <div class="grid grid-cols-2 @3xl:grid-cols-4 gap-2.5 pt-2">
          ${field('Vale para', select('regraEscopo', Object.entries(SCOPE), scope, 'onchange="FruviPrecos.setScope(this.value)"'))}
          ${field('Qual', select('regraAlvo', scopeOptions(scope), ''))}
          ${field('Estratégia', select('regraEstrategia', s.strategies.map(x => [x.key, x.key === 'custom' ? x.label : `${x.label} +${x.pct}%`]), 'standard'))}
          ${field('Acréscimo % (vazio = o da estratégia)', input('regraPct', 'inputmode="decimal"'))}
          ${field('Margem de contribuição mín. %', input('regraMin', 'inputmode="decimal"'))}
          ${field('De', input('regraDe', 'type="date" style="color-scheme:dark"'))}
          ${field('Até', input('regraAte', 'type="date" style="color-scheme:dark"'))}
          <div class="flex items-end"><button class="lg-btn-primary w-full justify-center" onclick="FruviPrecos.saveRule()">Salvar regra</button></div>
        </div>
      </div>
      <div class="os-glass rounded-[22px] p-5 space-y-3">
        <div class="text-[14px] font-semibold text-white">Arredondamento, faixas e proteção</div>
        <div class="grid grid-cols-1 @3xl:grid-cols-3 gap-2.5">
          ${field('Arredondar sugestões para', select('cfgArred', s.roundings.map(m => [m, m === 'exact' ? 'centavo exato' : 'final ,' + m.slice(2)]), s.priceRounding || 'exact'))}
          ${field('Preço de concorrente vale por (dias)', input('cfgDias', `inputmode="numeric" value="${s.marketValidityDays || 15}"`))}
          ${field(`Faixas de margem (%)${s.healthBands ? '' : ' · demonstração'}`, input('cfgFaixas', `value="${s.bands.join(',')}"`))}
        </div>
        <label class="flex items-start gap-3 text-[12.5px] text-zinc-300"> <input id="cfgTravar" type="checkbox" class="fk-switch" ${checked('cfgTravar', s.enforceContributionFloor)}>
          <span>Travar descontos na loja pela margem de contribuição mínima (${pct(s.minContributionMarginPct)}).<br><span class="text-zinc-400">Desligado, a margem mínima só aparece aqui. O piso sobre o custo (+${pct(s.floorMarkupPct)}) continua valendo sempre.</span></span></label>
        <button class="lg-btn-primary" onclick="FruviPrecos.saveSettings()">Salvar</button>
      </div>`;
  }
  const act = (promise, message) => promise.then(() => { P.msg = message; P.error = ''; load(true); })
    .catch(e => { P.error = [e.message, ...(e.data?.errors || [])].join(' · '); redraw(); });
  function saveRule() {
    act(api('/api/pricing/rules', 'POST', {
      scope: val('regraEscopo'), scopeKey: val('regraAlvo'), strategy: val('regraEstrategia'), surchargePct: num(val('regraPct')),
      minContributionMarginPct: num(val('regraMin')), validFrom: val('regraDe') || null, validTo: val('regraAte') || null
    }).then(() => forget('regra')), 'Regra salva.');
  }
  const removeRule = id => act(api('/api/pricing/rules/' + id, 'DELETE'), 'Regra removida.');
  const pergunta = (t, x, ok) => window.FruviKit?.ask ? FruviKit.ask(t, x, ok) : Promise.resolve(confirm(x));
  async function saveSettings() {
    const enforce = document.getElementById('cfgTravar').checked;
    if (enforce && !P.settings.enforceContributionFloor && !await pergunta('Ligar o mínimo?', 'A loja vai passar a recusar descontos que passem do mínimo.', 'Ligar')) return;
    const bands = val('cfgFaixas');
    act(api('/api/pricing/settings', 'PATCH', {
      version: P.settings.version, priceRounding: val('cfgArred'), marketValidityDays: num(val('cfgDias')),
      healthBands: bands === P.settings.bands.join(',') ? null : bands, enforceContributionFloor: enforce
    }).then(() => forget('cfg')), 'Configuração salva.');
  }

  /* ---------- mercado ---------- */
  const CSV = 'estabelecimento;regiao;produto_id;produto;variedade;classificacao;unidade;quantidade;embalagem;atacado;preco;preco_promo;condicao;data;validade;fonte;evidencia;confianca';
  function loadMarket() { api('/api/pricing/market').then(d => { P.market = d; redraw(); }).catch(e => { P.market = []; fail(e); redraw(); }); }
  // pesquisas de mercado moram em outro arquivo, carregado só quando alguém abre
  function research(seg = '') {
    if (window.FruviPesquisa) return FruviPesquisa.html(seg);
    if (!document.getElementById('osPesquisaJs')) { const s = document.createElement('script'); s.id = 'osPesquisaJs'; s.src = '/painel-pesquisa.js'; s.onload = redraw; document.head.appendChild(s); }
    return note('Carregando…');
  }
  // radar, comparação, compra, simulador, curva ABC e sacola: outro arquivo, também só quando alguém abre
  function intel(view, seg = '') {
    if (window.FruviIntel) return seg + FruviIntel.html(view);
    if (!document.getElementById('osIntelJs')) { const s = document.createElement('script'); s.id = 'osIntelJs'; s.src = '/painel-inteligencia.js'; s.onload = redraw; document.head.appendChild(s); }
    return note('Carregando…');
  }
  function marketTab() {
    const view = P.marketView || 'comparacao', seg = `<div class="lg-seg">${[['comparacao', 'Comparação'], ['referencias', 'Referências'], ['pesquisas', 'Pesquisas']].map(([k, l]) => `<button class="lg-seg-btn ${view === k ? 'active' : ''}" onclick="FruviPrecos.setMarketView('${k}')">${l}</button>`).join('')}</div>`;
    return view === 'pesquisas' ? research(seg) : view === 'referencias' ? seg + referencesTab() : intel('comparacao', seg);
  }
  function referencesTab() {
    if (!P.market) { loadMarket(); return note('Carregando…'); }
    const names = Object.fromEntries(P.rows.map(r => [r.id, r.name]));
    return `
      <div class="os-glass rounded-[22px] p-5 space-y-3">
        <div class="text-[14px] font-semibold text-white">Registrar preço visto no mercado</div>
        <div class="grid grid-cols-2 @3xl:grid-cols-4 gap-2.5">
          ${field('Estabelecimento', input('mktLoja'))}${field('Região', input('mktRegiao', 'value="Jundiaí"'))}
          ${field('Produto da Fruvi', select('mktProduto', P.rows.map(r => [r.id, `${r.name} · ${r.unit}`]), ''))}${field('Nome no anúncio', input('mktNome'))}
          ${field('Unidade', select('mktUnidade', [['kg', 'kg'], ['g', 'gramas'], ['un', 'unidade'], ['dz', 'dúzia']], 'kg'))}${field('Quantidade', input('mktQtd', 'inputmode="decimal" value="1"'))}
          ${field('Embalagem', select('mktEmb', [['loose', 'a granel'], ['tray', 'bandeja'], ['pack', 'pacote/caixa']], 'loose'))}
          ${field('Tipo', select('mktClasse', [['conventional', 'convencional'], ['organic', 'orgânico']], 'conventional'))}
          ${field('Variedade', input('mktVar'))}${field('Preço normal (R$)', input('mktPreco', 'inputmode="decimal"'))}
          ${field('Preço promocional', input('mktPromo', 'inputmode="decimal"'))}${field('Condição da promoção', input('mktCond', 'placeholder="clube, mínimo…"'))}
          ${field('Data da coleta', input('mktData', `type="date" style="color-scheme:dark" value="${new Date(Date.now() - 3 * 3600e3).toISOString().slice(0, 10)}"`))}
          ${field('Válido até', input('mktAte', 'type="date" style="color-scheme:dark"'))}${field('Fonte', input('mktFonte', 'placeholder="visita, site, encarte"'))}
          ${field('Confiança', select('mktConf', [['high', 'alta'], ['medium', 'média'], ['low', 'baixa']], 'medium'))}
        </div>
        <label class="flex items-center gap-2 text-[12.5px] text-zinc-300"><input id="mktAtacado" type="checkbox" ${checked('mktAtacado')}>Preço de atacado</label>
        ${field('Evidência (link, foto, anotação)', input('mktEvid'))}
        <button class="lg-btn-primary" onclick="FruviPrecos.saveMarket()">Registrar</button>
        <details class="pt-2"><summary class="text-[12.5px] text-zinc-400 cursor-pointer">Importar várias (CSV separado por ;)</summary>
          <textarea id="mktCsv" rows="5" class="fk-in mt-2 font-mono" style="height:130px;padding:12px 14px!important;font-size:12px">${esc(P.draft.mktCsv ?? CSV + '\n')}</textarea>
          <button class="lg-btn-glass mt-2" onclick="FruviPrecos.importMarket()">Importar</button></details>
      </div>
      <div class="os-glass rounded-[22px] p-5">
        <div class="text-[14px] font-semibold text-white mb-2">Referências <span class="text-zinc-400 font-normal">· ${P.market.length}</span></div>
        ${P.market.slice(0, 100).map(m => `<div class="flex flex-wrap items-center justify-between gap-2 py-2 border-t border-white/[0.06] text-[12.5px] text-zinc-300">
          <div class="min-w-0"><b class="text-white">${esc(m.establishment)}</b> · ${esc(names[m.productId] || m.productName || 'sem produto ligado')} · ${brl(m.normalPrice || m.promoPrice)} por ${m.quantity} ${esc(m.unit)} · ${day(m.collectedOn)} · ${esc(m.source)}</div>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.removeMarket(${m.id})">Remover</button></div>`).join('') || note('Nenhuma referência registrada ainda.')}
      </div>`;
  }
  const afterMarket = p => p.then(d => { forget('mkt'); P.msg = d?.skipped ? `${d.imported} linha(s) nova(s). ${d.skipped} já estava(m) registrada(s) e não entrou(aram) de novo.` : 'Mercado atualizado.'; P.error = ''; P.market = null; load(true); redraw(); })
    .catch(e => { P.error = [e.message, ...(e.data?.errors || [])].join(' · '); redraw(); });
  function saveMarket() {
    afterMarket(api('/api/pricing/market', 'POST', {
      establishment: val('mktLoja'), region: val('mktRegiao'), productId: val('mktProduto'), productName: val('mktNome'), variety: val('mktVar'),
      classification: val('mktClasse'), unit: val('mktUnidade'), quantity: num(val('mktQtd')), packaging: val('mktEmb'),
      wholesale: document.getElementById('mktAtacado').checked, normalPrice: num(val('mktPreco')), promoPrice: num(val('mktPromo')),
      promoCondition: val('mktCond'), collectedOn: val('mktData') || null, validUntil: val('mktAte') || null, source: val('mktFonte'),
      evidence: val('mktEvid'), confidence: val('mktConf')
    }));
  }
  const importMarket = () => afterMarket(api('/api/pricing/market/import', 'POST', { csv: document.getElementById('mktCsv').value }));
  const removeMarket = id => afterMarket(api('/api/pricing/market/' + id, 'DELETE'));

  const TABS = [['produtos', 'Produtos'], ['radar', 'Radar'], ['mercado', 'Mercado'], ['compra', 'Compra'], ['simulador', 'Simulador'], ['abc', 'Curva ABC'], ['sacola', 'Sacola'], ['regras', 'Regras']];
  function central(toggle) {
    load();
    const head = `
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex items-center gap-3"><h1 class="text-[22px] font-semibold tracking-[-0.02em] leading-tight text-white">Inteligência de preço</h1>
          ${P.rows ? `<span class="h-[24px] px-2.5 rounded-full text-[11.5px] font-medium lg-chip text-zinc-300 tabular-nums">${P.rows.length} produtos</span>` : ''}</div>
        <div class="flex flex-wrap items-center gap-2.5 max-w-full">${toggle}</div>
      </div>`;
    let body;
    if (P.denied) body = research() + '<div class="os-glass rounded-[22px] p-8 text-center text-[13px] text-zinc-400">Seu acesso não inclui a inteligência de preço.</div>';
    else if (!P.rows) body = `<div class="os-glass rounded-[22px] p-8 text-center text-[13px] text-zinc-400">${esc(P.error || 'Carregando…')}</div>`;
    else body = `
      <div class="flex flex-wrap items-center justify-between gap-2.5">
        <div class="lg-seg max-w-full overflow-x-auto no-scrollbar">${TABS.map(([k, l]) => `<button class="lg-seg-btn ${P.tab === k ? 'active' : ''}" onclick="FruviPrecos.setTab('${k}')">${l}</button>`).join('')}</div>
        <div class="flex flex-wrap gap-2"><button class="lg-btn-glass" onclick="FruviPrecos.help('questions')">Perguntas</button><button class="lg-btn-glass" onclick="FruviPrecos.help('glossary')">Palavras</button><button class="lg-btn-glass" onclick="FruviPrecos.refresh()">Gerar sugestões</button></div>
      </div>
      ${P.meta.missing.length ? `<div class="text-[12.5px] text-zinc-400"><span style="display:inline-block;width:6px;height:6px;border-radius:99px;background:#FBBE24;margin-right:8px;vertical-align:2px"></span>Para fechar a margem falta ${esc(P.meta.missing.join(', '))}. <a href="/compras/#suppliers" class="font-semibold text-white hover:underline">Preencher</a></div>` : ''}
      ${P.error ? `<div class="text-[12.5px]" style="color:#DE8582;">${esc(P.error)}</div>` : ''}${P.msg ? `<div class="text-[12.5px] text-zinc-300">${esc(P.msg)}</div>` : ''}
      ${P.tab === 'regras' ? rulesTab() : P.tab === 'mercado' ? marketTab() : P.tab === 'produtos' ? productsTab() : intel(P.tab)}`;
    return `<div class="space-y-4 anim-enter max-w-[1200px] mx-auto pb-8">${head}${body}</div>`;
  }

  /* ---------- caixa de aprovação ---------- */
  function loadBox(force) {
    if (P.denied || P.boxLoading || (!force && P.box && Date.now() - P.boxAt < 15000)) return;
    P.boxLoading = true;
    api('/api/pricing/recommendations').then(d => { P.box = d; }).catch(fail)
      .finally(() => { P.boxLoading = false; P.boxAt = Date.now(); paintBox(); });
  }
  const paintBox = () => { const el = document.getElementById('osPriceBox'); if (el && !el.contains(document.activeElement)) el.outerHTML = boxHtml(); };
  function boxHtml() {
    loadBox();
    if (P.denied || !P.box) return '<div id="osPriceBox"></div>';
    const { open, done } = P.box;
    const STATUS = { applied: 'Aplicada', rejected: 'Recusada', kept: 'Mantido o atual', reverted: 'Desfeita', invalidated: 'Perdeu a validade', postponed: 'Adiada', review: 'Em revisão' };
    return `<div id="osPriceBox" class="space-y-3">
      <div class="flex flex-wrap items-center justify-between gap-2.5">
        <div class="text-[14px] font-semibold text-white">Preços sugeridos pelo motor <span class="text-zinc-400 font-normal">· ${open.length}</span></div>
        <div class="flex flex-wrap gap-2">
          ${P.sel.size ? `<button class="lg-btn-primary lg-btn-sm" onclick="FruviPrecos.batch('approve')">Aprovar ${P.sel.size}</button><button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.batch('postpone')">Adiar</button><button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.batch('reject')">Recusar</button>` : ''}
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.refresh()">Gerar sugestões</button>
        </div>
      </div>
      ${P.msg ? `<div class="text-[12.5px] px-4 py-2.5 rounded-[14px] bg-white/5 text-zinc-200">${esc(P.msg)}</div>` : ''}
      ${open.slice(0, P.allBox ? open.length : 8).map(({ item: r, stale }) => `<div class="os-glass rounded-[22px] p-4 space-y-2.5">
        <div class="flex items-start gap-3">
          <input type="checkbox" class="mt-1" aria-label="Selecionar ${esc(r.productName)}" ${P.sel.has(r.id) ? 'checked' : ''} ${stale ? 'disabled' : ''} onchange="FruviPrecos.pick(${r.id}, this.checked)">
          <div class="flex-1 min-w-0"><div class="text-[14px] font-semibold text-white">${esc(r.productName)} ${r.status !== 'pending' ? chip(STATUS[r.status], '#A1A1AA') : ''} ${stale ? chip('Dados mudaram', '#FB923C') : ''}</div>
            <div class="text-[12px] text-zinc-400 mt-0.5">${esc(r.reason)}</div>
            <div class="text-[11.5px] text-zinc-400 mt-0.5 tabular-nums">Margem ${pct(r.marginBeforePct)} → ${pct(r.marginAfterPct)} · mínimo ${brl(r.minimumPrice)} · ${esc(r.rule)} · confiança ${CONF[r.confidence]} · vale até ${day(r.expiresAtUtc)}</div></div>
          <div class="text-right shrink-0"><div class="text-[12px] text-zinc-400 tabular-nums">${brl(r.currentPrice)} →</div>
            <input aria-label="Novo preço de ${esc(r.productName)}" inputmode="decimal" value="${esc(P.edits[r.id] ?? r.proposedPrice.toFixed(2).replace('.', ','))}" oninput="FruviPrecos.edit(${r.id}, this.value)" class="fk-in text-right tabular-nums" style="width:112px;color:#A1CC29;font-size:15px;font-weight:600"></div>
        </div>
        <div class="flex flex-wrap justify-end gap-2">
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.decide(${r.id}, 'keep')">Manter atual</button>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.decide(${r.id}, 'postpone')">Adiar</button>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.decide(${r.id}, 'review')">Pedir revisão</button>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.decide(${r.id}, 'reject')">Recusar</button>
          <button class="lg-btn-primary lg-btn-sm" ${stale ? 'disabled style="opacity:.45"' : ''} onclick="FruviPrecos.decide(${r.id}, 'approve')">Aprovar e aplicar</button>
        </div></div>`).join('') || '<div class="os-glass rounded-[22px] p-5 text-center text-[12.5px] text-zinc-400">Nenhum preço esperando. “Gerar sugestões” recalcula com os dados de agora.</div>'}
      ${open.length > 8 ? `<button class="lg-btn-glass w-full justify-center" onclick="FruviPrecos.showAll()">${P.allBox ? 'Mostrar menos' : `Ver as ${open.length} sugestões`}</button>` : ''}
      ${done.length ? `<details class="os-glass rounded-[22px] p-4"><summary class="text-[13px] font-semibold text-white cursor-pointer">Decisões recentes</summary>
        ${done.map(r => `<div class="flex flex-wrap justify-between gap-2 py-2 border-t border-white/[0.06] mt-1 text-[12.5px] text-zinc-300"><span>${esc(r.productName)} · ${brl(r.previousPrice ?? r.currentPrice)} → ${brl(r.appliedPrice ?? r.proposedPrice)}</span>
          <span class="flex items-center gap-2 text-zinc-400">${STATUS[r.status]}${r.decidedBy ? ' · ' + esc(r.decidedBy) : ''}${r.status === 'applied' ? `<button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.decide(${r.id}, 'revert')">Desfazer</button>` : ''}</span></div>`).join('')}</details>` : ''}
    </div>`;
  }
  async function afterDecision(message) {
    P.msg = message; P.boxAt = 0; P.at = 0; P.smart = {};
    try { P.box = await api('/api/pricing/recommendations'); P.boxAt = Date.now(); } catch (e) { fail(e); }
    if (window.FruviApi?.bootstrap) { try { await window.FruviApi.bootstrap(false); } catch {} }
    document.activeElement?.blur?.();
    redraw();
  }
  async function decide(id, action, extra = {}) {
    const found = P.box?.open.find(x => x.item.id === id)?.item;
    const price = action === 'approve' && found ? num(P.edits[id] ?? found.proposedPrice) : null;
    if (action === 'approve' && !(price > 0)) return afterDecision('Preço inválido.');
    if (action === 'approve' && !extra.confirmed && !await pergunta(`Aplicar ${brl(price)}?`, `${found.productName}. O app do cliente muda na hora.`, 'Aplicar')) return;
    if (action === 'revert' && !await pergunta('Voltar o preço anterior?', 'O app do cliente muda na hora.', 'Voltar')) return;
    try {
      const out = await api('/api/pricing/recommendations/' + id, 'POST', { action, price, ...extra });
      delete P.edits[id]; P.sel.delete(id);
      await afterDecision(out.message);
    } catch (e) {
      const code = e.data?.code;
      if (code === 'unknown_margin' && await pergunta('Margem incompleta', e.message, 'Aplicar assim')) return decide(id, action, { ...extra, confirmed: true, acceptUnknownMargin: true });
      if (code === 'below_minimum' && !extra.acceptBelowMinimum && await pergunta('Abaixo do mínimo', e.message, 'Aplicar exceção')) return decide(id, action, { ...extra, confirmed: true, acceptBelowMinimum: true });
      await afterDecision(e.message);
    }
  }
  async function batch(action) {
    const ids = [...P.sel];
    if (action === 'approve' && !await pergunta(ids.length === 1 ? 'Aplicar 1 preço?' : `Aplicar ${ids.length} preços?`, 'Vale o preço sugerido. O que você digitou nos campos não entra no lote.', 'Aplicar')) return;
    try {
      const out = await api('/api/pricing/recommendations/batch', 'POST', { ids, action });
      P.sel.clear();
      const left = out.results.filter(r => !r.ok);
      await afterDecision(`${out.results.length - left.length} feito(s)${left.length ? `, ${left.length} ficou(aram) de fora: ${left[0].message}` : ''}.`);
    } catch (e) { await afterDecision(e.message); }
  }
  async function refresh() {
    try {
      const out = await api('/api/pricing/recommendations/refresh', 'POST', {});
      await afterDecision(`${out.created} sugestão(ões) nova(s)${out.invalidated ? `, ${out.invalidated} caducou(aram)` : ''}. Elas esperam na Caixa de aprovação.`);
    } catch (e) { P.error = e.message; redraw(); }
  }

  /* ---------- gaveta do produto ---------- */
  function composition(s) {
    if (s.contribution == null) return note('Falta informar: ' + s.missing.join(', ') + '.');
    const parts = [['Mercadoria', s.unitCost, '#71717A'], ['Pagamento', s.fee, '#60A5FA'], ['Tributos', s.tax, '#C084FC'],
      ['Embalagem e entrega', s.packaging + s.logistics, '#FBBE24'], ['Outros', s.other, '#A1A1AA'], ['Contribuição', s.contribution, s.contribution < 0 ? '#DE5752' : '#A1CC29']];
    const total = parts.reduce((a, p) => a + Math.max(0, p[1]), 0) || 1;
    return `<div class="flex h-3 rounded-full overflow-hidden bg-white/5">${parts.map(p => `<div style="width:${Math.max(0, p[1]) * 100 / total}%;background:${p[2]}" title="${p[0]}"></div>`).join('')}</div>
      <div class="grid grid-cols-[repeat(auto-fit,minmax(140px,1fr))] gap-x-3 gap-y-1 mt-2">${parts.filter(p => p[1] !== 0).map(p => `<div class="flex justify-between gap-2"><span class="flex items-center gap-1.5 min-w-0"><span class="w-2 h-2 rounded-full shrink-0" style="background:${p[2]}"></span><span class="truncate">${p[0]}</span></span><span class="tabular-nums text-white">${brl(p[1])}</span></div>`).join('')}</div>`;
  }
  const block = (title, inner) => `<div class="pt-3 border-t border-white/[0.08] space-y-2"><div class="font-semibold text-zinc-200">${title}</div>${inner}</div>`;
  const roundTable = options => options.map(o => `<div class="flex justify-between gap-2 tabular-nums ${o.allowed ? '' : 'opacity-50'}"><span>${brl(o.price)}</span><span>${!o.allowed ? 'abaixo do mínimo' : o.contributionMarginPct == null ? 'margem desconhecida' : 'margem ' + pct(o.contributionMarginPct)}</span></div>`).join('');

  function simResult(s) {
    if (!s) return '';
    if (s.error) return note(s.error);
    return `<div class="space-y-2"><div class="flex flex-wrap items-center justify-between gap-2"><span>Margem <b class="text-white">${pct(s.scenario.contributionMarginPct)}</b> · contribuição <b class="text-white">${brl(s.scenario.contribution)}</b></span>${chip(s.health.label, COLORS[s.health.key])}</div>
      ${composition(s.scenario)}
      <div class="text-zinc-400">Mínimo nestas condições: ${brl(s.minimum.price)}${s.belowMinimum ? ' · <span style="color:#DE8582;">este preço fica abaixo</span>' : ''}${s.market.count ? ` · mercado ${s.market.differencePct > 0 ? '+' : ''}${pct(s.market.differencePct)}` : ''}</div></div>`;
  }
  function promoResult(p) {
    if (!p) return '';
    if (p.error) return note(p.error);
    return `<div class="space-y-1 tabular-nums">
      <div class="flex justify-between"><span>De → por</span><span class="text-white">${brl(p.before.goods)} → ${brl(p.after.goods)} (−${pct(p.discountPct)})</span></div>
      <div class="flex justify-between"><span>Contribuição</span><span class="text-white">${brl(p.before.contribution)} → ${brl(p.after.contribution)}</span></div>
      <div class="flex justify-between"><span>Margem</span><span class="text-white">${pct(p.before.marginPct)} → ${pct(p.after.marginPct)}</span></div>
      <div class="flex justify-between"><span>Maior desconto que aguenta</span><span class="text-white">${pct(p.maxSupportableDiscountPct)}</span></div>
      <div class="flex justify-between"><span>Vender a mais para empatar</span><span class="text-white">${p.extraQuantityPct == null ? '—' : '+' + pct(p.extraQuantityPct)}</span></div>
      ${p.notes.map(n => `<div style="color:#FBBE24;">${esc(n)}</div>`).join('')}
      ${p.missing.length ? note('Falta informar: ' + p.missing.join(', ') + '.') : ''}
      <div class="text-zinc-400">Simulação: nada foi salvo e isso não é previsão de vendas.</div></div>`;
  }

  function drawer(id) {
    const c = P.smart[id] || (P.smart[id] = { open: false });
    if (P.denied) return '<div id="osPriceSmart" hidden></div>';
    const d = c.data, r = d?.row;
    return `<div id="osPriceSmart" class="fk-sec text-xs text-zinc-400 space-y-3">
      <button class="w-full flex items-center justify-between gap-2 cursor-pointer" onclick="FruviPrecos.toggleSmart('${esc(id)}')" aria-expanded="${c.open}">
        <span class="fk-title">Inteligência de preço</span><span class="lg-btn-glass lg-btn-sm">${c.open ? 'Fechar' : 'Abrir'}</span></button>
      ${!c.open ? '' : c.error ? note(c.error) : !d ? note('Calculando…') : `
        <div class="space-y-1.5">
          <div class="flex flex-wrap items-center justify-between gap-2"><span class="text-[15px] font-bold text-white">${ACTIONS[r.advice.action]}${r.advice.proposedPrice !== r.price ? ` para ${brl(r.advice.proposedPrice)}` : ''}</span>${chip(r.health.label, COLORS[r.health.key])}</div>
          <div class="text-zinc-300">${esc(r.advice.reason)}</div>
          <div class="text-zinc-400">${esc(r.rule.label)} · confiança ${CONF[r.advice.confidence]}${r.advice.missing.length ? ' · falta ' + esc(r.advice.missing.join(', ')) : ''}</div>
          <div class="grid grid-cols-3 gap-2 pt-1">${[['Tabela', brl(r.listPrice)], ['Tabela anterior', brl(r.previousListPrice)], ['Mudou', moved(r.listChangePct)], ['Desconto', r.listPrice ? pct(r.discountPct) : '—'], ['Custo', brl(r.cost)], ['Custo mudou', moved(r.costChangePct)], ['Venda', brl(r.price)], ['Calculada', brl(r.rulePrice)], ['Mínimo', brl(r.minimum.price)], ['Markup', pct(r.current.markupPct)], ['Margem bruta', pct(r.current.grossMarginPct)], ['Margem contrib.', pct(r.current.contributionMarginPct)], ['Pode descontar', pct(r.maxDiscountPct)]].map(([l, v]) => `<div><div class="text-[10.5px] text-zinc-400">${l}</div><div class="text-[13px] font-semibold text-white tabular-nums">${v}</div></div>`).join('')}</div>
          <div class="text-zinc-400">${esc(r.minimum.note)}</div>
        </div>
        ${block('Para onde vai o preço atual', composition(r.current))}
        ${block('Mercado', (r.market.count ? `<div class="flex justify-between tabular-nums"><span>menor ${brl(r.market.min)}</span><span class="text-white">mediana ${brl(r.market.median)}</span><span>maior ${brl(r.market.max)}</span></div><div>${r.market.count} comparável(is) · a Fruvi está ${r.market.differenceValue >= 0 ? brl(r.market.differenceValue) + ' acima' : brl(-r.market.differenceValue) + ' abaixo'}</div>` : note(r.market.position === 'no_reference' ? 'Sem referência registrada.' : 'Há referências, mas nenhuma comparável.'))
          + r.market.items.slice(0, 8).map(i => `<div class="flex justify-between gap-2 ${i.comparable ? '' : 'opacity-60'}"><span class="truncate">${esc(i.establishment)}${i.comparable ? '' : ' · ' + esc(i.why)}</span><span class="tabular-nums shrink-0">${brl(i.pricePerUnit ?? i.price)} · ${day(i.collectedOn)}</span></div>`).join(''))}
        ${block('Simular um preço', `<div class="grid grid-cols-2 gap-2">
          ${field('Preço (R$)', input('simPreco', `inputmode="decimal" value="${esc(c.price ?? r.price.toFixed(2))}" oninput="FruviPrecos.simulate('${esc(id)}')"`))}
          ${field('Custo (R$)', input('simCusto', `inputmode="decimal" value="${esc(c.cost ?? (r.cost ?? ''))}" oninput="FruviPrecos.simulate('${esc(id)}')"`))}</div>
          <div id="simResultado">${simResult(c.sim)}</div>`)}
        ${block('Arredondamentos', roundTable(d.rounding))}
        ${block('Simular promoção', `<div class="grid grid-cols-2 gap-2">
          ${field('Porção', select('promoLabel', (d.portions || []).map(p => [p.label, p.label]), c.label || r.unit))}
          ${field('Quantidade', input('promoQtd', 'inputmode="numeric" value="1"'))}
          ${field('Desconto %', input('promoPct', 'inputmode="decimal"'))}${field('ou em R$', input('promoValor', 'inputmode="decimal"'))}
          ${field('Cupom', input('promoCupom'))}
          <label class="flex items-center gap-1.5 self-end h-[34px]"><input id="promoFrete" type="checkbox" ${checked('promoFrete')}>Frete grátis</label></div>
          <label class="flex items-center gap-1.5"><input id="promoPedido" type="checkbox" ${checked('promoPedido')}>Contar embalagem e entrega de um pedido</label>
          <button class="lg-btn-glass lg-btn-sm" onclick="FruviPrecos.promo('${esc(id)}')">Simular</button>
          <div id="promoResultado">${promoResult(c.promo)}</div>`)}
        ${d.portions?.length ? block('Peso e quantidade (como a loja cobra hoje)', d.portions.map(p => `<div class="flex justify-between gap-2 tabular-nums"><span>${esc(p.label)}</span><span class="${p.belowMinimum ? '' : 'text-white'}" style="${p.belowMinimum ? 'color:#DE8582' : ''}">${brl(p.price)} · ${pct(p.marginPct)}${p.coupon ? ` · com ${esc(p.coupon)} ${brl(p.priceWithBestCoupon)} (${pct(p.marginWithCouponPct)})` : ''}</span></div>`).join('')) : ''}
        ${block('Histórico', (d.priceHistory.map(h => `<div class="flex justify-between gap-2 tabular-nums"><span>${day(h.atUtc)} · preço ${brl(h.previousPrice)} → ${brl(h.newPrice)}</span><span class="text-zinc-400 truncate">${esc(h.by)}</span></div>`).join('') + d.costHistory.slice(0, 6).map(h => `<div class="flex justify-between gap-2 tabular-nums"><span>${day(h.date)} · custo ${brl(h.cost)}</span><span class="text-zinc-400">${esc(h.kind)}</span></div>`).join('')) || note('Sem mudanças registradas.'))}
        ${d.recommendations.length ? block('Sugestões', d.recommendations.slice(0, 4).map(x => `<div class="flex justify-between gap-2 tabular-nums"><span>${day(x.createdAtUtc)} · ${brl(x.currentPrice)} → ${brl(x.proposedPrice)}</span><span class="text-zinc-400">${esc(x.status)}</span></div>`).join('') + `<button class="lg-btn-glass lg-btn-sm" onclick="osCloseDrawer(); setOsTab('inbox')">Ir para a Caixa de aprovação</button>`) : ''}`}
    </div>`;
  }
  const paintDrawer = id => { const el = document.getElementById('osPriceSmart'); if (el && state.osDrawer?.id === id) el.outerHTML = drawer(id); };
  function toggleSmart(id) {
    const c = P.smart[id];
    c.open = !c.open;
    forget('promo');
    paintDrawer(id);
    if (c.open && !c.data) api('/api/pricing/products/' + encodeURIComponent(id)).then(d => { c.data = d; c.error = ''; })
      .catch(e => { fail(e); c.error = e.message; }).finally(() => paintDrawer(id));
  }
  let timer;
  function simulate(id) {
    const c = P.smart[id];
    c.price = val('simPreco'); c.cost = val('simCusto');
    clearTimeout(timer);
    timer = setTimeout(() => api('/api/pricing/simulate', 'POST', { productId: id, price: num(c.price), cost: num(c.cost) })
      .then(s => { c.sim = s; }).catch(e => { c.sim = { error: e.message }; })
      .finally(() => { const el = document.getElementById('simResultado'); if (el) el.innerHTML = simResult(c.sim); }), 300);
  }
  function promo(id) {
    const c = P.smart[id];
    c.label = val('promoLabel');
    api('/api/pricing/promotions/simulate', 'POST', {
      items: [{ productId: id, label: c.label, quantity: num(val('promoQtd')) || 1 }], percent: num(val('promoPct')), amount: num(val('promoValor')),
      couponCode: val('promoCupom') || null, freeShipping: document.getElementById('promoFrete').checked, includeOrderCosts: document.getElementById('promoPedido').checked
    }).then(p => { c.promo = p; }).catch(e => { c.promo = { error: e.message }; })
      .finally(() => { const el = document.getElementById('promoResultado'); if (el) el.innerHTML = promoResult(c.promo); });
  }

  window.FruviPrecos = {
    central, boxHtml, drawer, toggleSmart, simulate, promo, decide, batch, refresh, saveRule, removeRule, saveSettings, setScope,
    saveMarket, importMarket, removeMarket, toggleCol,
    setTab(t) { P.tab = t; P.msg = ''; P.error = ''; redraw(); },
    help(what) { if (window.FruviIntel) return FruviIntel[what](); intel('radar'); document.getElementById('osIntelJs').addEventListener('load', () => FruviIntel[what](), { once: true }); },
    newResearch(id) { P.tab = 'mercado'; P.marketView = 'pesquisas'; P.msg = ''; P.error = ''; const go = () => FruviPesquisa.start([id]); redraw(); window.FruviPesquisa ? go() : document.getElementById('osPesquisaJs').addEventListener('load', go, { once: true }); },
    setMarketView(v) { P.marketView = v; P.msg = ''; P.error = ''; P.market = null; redraw(); },
    setFilter(f) { P.filter = f; redraw(); },
    search(q) { P.q = q; const el = document.getElementById('precoLista'); if (el) el.innerHTML = listHtml(); },
    colsOpen(open) { P.colsOpen = open; },
    expand(id) { P.open[id] = !P.open[id]; const el = document.getElementById('precoLista'); if (el) el.innerHTML = listHtml(); },
    openProduct(id) { osOpenProdDrawer(id); if (P.smart[id]) P.smart[id].open = false; else P.smart[id] = { open: false }; toggleSmart(id); },
    pick(id, on) { on ? P.sel.add(id) : P.sel.delete(id); document.activeElement?.blur?.(); paintBox(); },
    edit(id, v) { P.edits[id] = v; },
    showAll() { P.allBox = !P.allBox; document.activeElement?.blur?.(); paintBox(); }
  };
})();
