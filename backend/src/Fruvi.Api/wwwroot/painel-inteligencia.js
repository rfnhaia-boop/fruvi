/* Fruvi OS · Inteligência comercial (radar, comparação, compra, simulador, curva ABC e sacola).
   Carregado só pelo painel, quando alguém abre uma dessas abas. Não faz conta de preço: mostra o que o servidor calculou. */
(function () {
  if (window.FruviIntel) return;
  const G = '#A1CC29', Y = '#FBBE24', O = '#FB923C', R = '#EE8A85', Z = '#A1A1AA', B = '#8FB8DE';
  const BASE = '/api/pricing/intelligence';
  const I = {
    d: {}, busy: {}, err: {}, q: '', open: {}, filter: {}, range: '30d', from: '', to: '', criterion: 'contribution', cls: 'all', cell: '',
    sim: { kind: 'all', value: '', ids: new Set(), limit: '15', sc: null, now: 0, result: null, busy: false, err: '', show: 'changed', limitRows: 30 }, more: {}, modal: null
  };

  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const arg = v => esc(JSON.stringify(v));
  const brl = v => v == null ? '—' : Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  const nf = (v, d = 1) => v == null ? '—' : Number(v).toLocaleString('pt-BR', { maximumFractionDigits: d });
  const pct = (v, d = 1) => v == null ? '—' : nf(v, d) + '%';
  const sign = v => v == null ? '—' : (v > 0 ? '+' : '') + pct(v);
  const money = v => v == null ? '—' : (v > 0 ? '+' : '') + brl(v);
  const day = v => v ? new Date(String(v).length === 10 ? v + 'T12:00:00' : v).toLocaleDateString('pt-BR') : '—';
  const num = v => { const n = parseFloat(String(v ?? '').replace(',', '.')); return isNaN(n) ? null : n; };
  const plain = v => String(v).normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  const CONF = { high: ['alta', G], medium: ['média', Y], low: ['baixa', O], none: ['sem base', Z] };
  const chip = (t, c) => `<span class="iq-chip" style="--c:${c}">${esc(t)}</span>`;
  const conf = (k, what = 'Confiança') => { const [l, c] = CONF[k] || CONF.none; return `<span class="iq-conf" style="--c:${c}" title="${what} ${l}"><i></i><i class="${k === 'low' || k === 'none' || !k ? 'off' : ''}"></i><i class="${k === 'high' ? '' : 'off'}"></i>${what} ${l}</span>`; };
  const btn = (l, go, c = 'lg-btn-glass lg-btn-sm', x = '') => `<button type="button" class="${c}" onclick="${go}" ${x}>${l}</button>`;
  const empty = (t, p, b = '') => `<div class="iq-card iq-empty"><b>${esc(t)}</b><p>${esc(p)}</p>${b}</div>`;
  const msg = (t, bad) => `<div class="iq-msg ${bad ? 'bad' : ''}" ${bad ? 'role="alert"' : ''}>${esc(t)}</div>`;
  const kpi = (v, l, c = '#fff', go = '', on) => `<${go ? 'button type="button"' : 'div'} class="iq-kpi ${on ? 'on' : ''}" ${go ? `onclick="${go}" aria-pressed="${!!on}"` : ''}><b style="color:${c}">${v}</b><span>${esc(l)}</span></${go ? 'button' : 'div'}>`;
  const pill = (l, n, on, go) => `<button type="button" class="lg-btn-glass ${on ? 'active' : ''}" aria-pressed="${!!on}" onclick="${go}"><span>${esc(l)}</span>${n == null ? '' : `<span class="${on ? 'text-zinc-600' : 'text-zinc-400'}">${n}</span>`}</button>`;
  const photo = id => { const s = (typeof getProd === 'function' && getProd(id)?.img) || ''; return s ? `<img src="${esc(s)}" alt="" class="iq-ph" loading="lazy">` : '<span class="iq-ph"></span>'; };
  const find = `<label class="iq-find"><span class="iq-sr">Buscar produto</span><input id="iqBusca" class="fk-in" placeholder="Buscar produto…" oninput="FruviIntel.search(this.value)"></label>`;
  const searchBox = () => find.replace('placeholder=', `value="${esc(I.q)}" placeholder=`);
  const hit = n => !I.q || plain(n).includes(plain(I.q));

  /* ---------- servidor ---------- */
  async function api(path, method = 'GET', body) {
    let token = window.FruviApi?.token || '';
    try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
    const res = await fetch((window.FRUVI_API_BASE || '') + BASE + path, { method, cache: 'no-store', body: body ? JSON.stringify(body) : undefined, headers: { Authorization: 'Bearer ' + token, ...(body ? { 'Content-Type': 'application/json' } : {}) } });
    const data = res.status === 204 ? {} : await res.json().catch(() => ({}));
    if (!res.ok) throw Object.assign(new Error(res.status === 403 ? 'Seu acesso não inclui esta parte.' : data.error || 'Não deu para carregar agora. Tente de novo.'), { status: res.status });
    return data;
  }
  const redraw = () => { if (state.osTab === 'products' && state.osProdView === 'inteligencia') renderDashboard(); };
  // cada aba pede só o que mostra; o que chegou vale por 1 minuto
  function need(key, path, force) {
    const now = I.d[key];
    if (I.busy[key]) return now?.data;
    if (!force && now && now.path === path && Date.now() - now.at < 60000) return now.data;
    if (!force && I.err[key] && I.err[key].path === path && Date.now() - I.err[key].at < 15000) return null;
    I.busy[key] = path;
    api(path).then(data => { I.d[key] = { data, path, at: Date.now() }; delete I.err[key]; })
      .catch(e => { I.err[key] = { text: e.message, path, at: Date.now() }; })
      .finally(() => { delete I.busy[key]; redraw(); });
    return now && now.path === path ? now.data : null;
  }
  const wait = key => I.err[key] ? empty('Não abriu', I.err[key].text, btn('Tentar de novo', `FruviIntel.reload(${arg(key)})`)) : `<div class="iq-card iq-empty" aria-busy="true"><p>Calculando…</p></div>`;
  const range = () => I.range === 'custom' ? (I.from && I.to ? `from=${I.from}&to=${I.to}&range=custom` : 'range=30d') : 'range=' + I.range;
  const RANGES = [['today', 'Hoje'], ['7d', '7 dias'], ['15d', '15 dias'], ['30d', '30 dias'], ['90d', '90 dias'], ['custom', 'Escolher']];
  const rangeBar = () => `<div class="iq-row iq-side">${RANGES.map(([k, l]) => pill(l, null, I.range === k, `FruviIntel.setRange('${k}')`)).join('')}
    ${I.range === 'custom' ? `<input type="date" class="fk-in iq-date" aria-label="De" value="${I.from}" onchange="FruviIntel.setDate('from',this.value)"><input type="date" class="fk-in iq-date" aria-label="Até" value="${I.to}" onchange="FruviIntel.setDate('to',this.value)">` : ''}</div>`;
  const few = d => d.enough === false || d.orders < d.minOrders ? msg(`${d.reason || `Há ${d.orders} pedidos no período. O mínimo para confiar é ${d.minOrders}.`} Trate estes números como primeira impressão.`) : '';
  const more = (key, total, size) => total > size ? `<div style="text-align:center">${btn(`Mostrar mais ${Math.min(40, total - size)}`, `FruviIntel.more(${arg(key)})`)}</div>` : '';
  const size = key => I.more[key] || 40;

  /* ---------- radar ---------- */
  const PRIOR = { high: ['Prioridade alta', O], medium: ['Prioridade média', Y], low: ['Prioridade baixa', Z] };
  function radar() {
    const d = need('radar', '/radar?all=true');
    if (!d) return wait('radar');
    const f = I.filter.radar || 'all', all = d.open, by = {};
    all.forEach(o => (by[o.item.kind] = by[o.item.kind] || { t: o.item.title, n: 0 }).n++);
    if (f === 'decided') return radarHead(all, by, f, d) + decided(d);
    const rows = all.filter(o => (f === 'all' || o.item.kind === f) && hit(o.item.product));
    return radarHead(all, by, f, d) + (d.orders < d.minOrders ? few(d) : '') + (rows.length ? `<div class="iq-cards">${rows.slice(0, size('radar')).map(card).join('')}</div>${more('radar', rows.length, size('radar'))}`
      : empty('Nada por aqui', all.length ? 'Nenhuma oportunidade neste filtro.' : 'Nenhuma oportunidade aberta agora. Quando custo, preço ou mercado mudarem, elas aparecem aqui.'));
  }
  const radarHead = (all, by, f, d) => `<div class="iq-row iq-bar">${pill('Abertas', all.length, f !== 'decided', "FruviIntel.setFilter('radar','all')")}${d.decided?.length ? pill('Já decididas', d.decided.length, f === 'decided', "FruviIntel.setFilter('radar','decided')") : ''}
    ${f === 'decided' ? '' : `<span class="iq-kind">${sel('iqRadar', [['all', 'Todos os tipos'], ...Object.entries(by).map(([k, v]) => [k, `${v.t} (${v.n})`])], f, "FruviIntel.setFilter('radar',this.value)", 'Tipo')}</span>${searchBox()}`}</div>`;
  const show = (label, v) => v == null ? '—' : /dias|lojas|pedidos/i.test(label) ? nf(v) : /%|margem/i.test(label) ? pct(v) : brl(v);
  function card({ item: o, inApprovalBox }) {
    const [pl, pc] = PRIOR[o.priority] || PRIOR.low;
    const go = o.action === 'research' ? btn('Pedir pesquisa', `FruviIntel.research(${arg(o.productId)})`, 'lg-btn-primary lg-btn-sm') : inApprovalBox ? btn('Ver na Caixa de aprovação', 'FruviIntel.box()', 'lg-btn-primary lg-btn-sm') : btn(o.action === 'supplier' ? 'Ver a compra' : 'Simular', o.action === 'supplier' ? `FruviIntel.buy(${arg(o.productId)})` : `FruviIntel.product(${arg(o.productId)})`, 'lg-btn-primary lg-btn-sm');
    return `<article class="iq-card iq-op">
      <header>${photo(o.productId)}<div><b>${esc(o.product)}</b><small>${esc(o.title)}</small></div>${chip(pl, pc)}</header>
      <p>${esc(o.diagnosis)}</p>
      ${o.current != null || o.simulated != null ? `<div class="iq-duo"><div><span>${esc(o.valueLabel)} hoje</span><b>${show(o.valueLabel, o.current)}</b></div>${o.simulated != null ? `<div><span>Simulado</span><b style="color:${G}">${show(o.valueLabel, o.simulated)}</b></div>` : ''}${o.monthlyImpact != null ? `<div><span>Efeito em 30 dias*</span><b style="color:${o.monthlyImpact < 0 ? R : G}">${money(o.monthlyImpact)}</b></div>` : ''}</div>` : ''}
      <details><summary>Por que apareceu</summary><ul>${o.evidence.map(e => `<li>${esc(e)}</li>`).join('')}<li>${esc(o.actionLabel)}.</li></ul></details>
      <footer>${conf(o.confidence)}<div class="iq-row">${btn('Abrir', `FruviIntel.openProduct(${arg(o.productId)})`)}${btn('Decidir', `FruviIntel.decide(${arg(o.key)})`)}${go}</div></footer>
    </article>`;
  }
  const ACT = { refused: ['Recusada', R], ignored: ['Ignorada', Z], postponed: ['Adiada', Y], done: ['Resolvida', G], reopened: ['Reaberta', B] };
  const decided = d => `<div class="iq-card iq-list">${d.decided.map(x => { const [l, c] = ACT[x.action] || [x.action, Z], k = x.key.split(':'); return `<div class="iq-line">${photo(k[1])}<div class="grow"><b>${esc((typeof getProd === 'function' && getProd(k[1])?.name) || k[1])}</b><small>${esc((d.kinds.find(y => y.kind === k[0]) || {}).title || k[0])}${x.reason ? ' · ' + esc(x.reason) : ''}</small></div><small>${esc(x.by || '')} · ${day(x.atUtc)}</small>${chip(l, c)}${!/^reopen/.test(x.action) ? btn('Reabrir', `FruviIntel.reopen(${x.id})`) : ''}</div>`; }).join('')}</div>`;
  function decide(key) {
    const o = I.d.radar.data.open.find(x => x.item.key === key)?.item;
    if (!o) return;
    I.modal = { o, action: 'postpone' };
    pop('O que fazer com isto?', `<div class="iq-line" style="border:0;padding:0">${photo(o.productId)}<div class="grow"><b>${esc(o.product)}</b><small>${esc(o.title)}</small></div></div>
      <div class="iq-opts" role="radiogroup" aria-label="Decisão">${[['postpone', 'Adiar', 'Volta a aparecer depois do prazo.'], ['refuse', 'Recusar', 'Não concordo com a sugestão.'], ['ignore', 'Ignorar', 'Não é um problema para nós.'], ['done', 'Já resolvi', 'Foi tratado por outro caminho.']].map(([k, l, t]) => `<button type="button" role="radio" aria-checked="${k === 'postpone'}" data-a="${k}" onclick="FruviIntel.act('${k}')"><b>${l}</b><small>${t}</small></button>`).join('')}</div>
      <label class="iq-f" id="iqDias">Voltar em quantos dias<input id="iqDays" class="fk-in" inputmode="numeric" value="7"></label>
      <label class="iq-f">Motivo<input id="iqWhy" class="fk-in" maxlength="300" placeholder="Ex.: combinado com o fornecedor para sexta"></label>
      <div class="fk-help">Nenhum preço muda aqui. Se o preço, o custo ou o mercado mudar, o aviso volta sozinho.</div>`, btn('Voltar', 'FruviIntel.close()', 'lg-btn-glass') + btn('Guardar', 'FruviIntel.saveDecision()', 'lg-btn-primary'), 1);
  }
  async function saveDecision() {
    const { o, action } = I.modal, v = id => document.getElementById(id)?.value.trim() || '';
    try { await api('/radar/decide', 'POST', { key: o.key, fingerprint: o.fingerprint, action, reason: v('iqWhy'), days: action === 'postpone' ? num(v('iqDays')) : null }); close(); need('radar', '/radar?all=true', true); }
    catch (e) { popError(e); }
  }

  /* ---------- comparação ---------- */
  const POS = { very_below: ['Muito abaixo', B], competitive: ['Competitivo', G], aligned: ['Alinhado', G], above: ['Acima', Y], very_above: ['Muito acima', O], expired: ['Pesquisa vencida', Z], insufficient: ['Faltam dados', Z] };
  const GRADE = { A: ['A', G, 'Idêntico'], B: ['B', B, 'Equivalente'], C: ['C', Y, 'Aproximado, não entra na conta'], D: ['D', Z, 'Não dá para comparar'] };
  // onde está o nosso preço entre o menor e o maior do mercado
  function ruler(r) {
    const m = r.market; if (!m.count) return '';
    const lo = Math.min(m.min, r.price) * .96, hi = Math.max(m.max, r.price) * 1.04, at = v => (100 * (v - lo) / (hi - lo)).toFixed(1);
    return `<div class="iq-ruler" role="img" aria-label="Mercado de ${brl(m.min)} a ${brl(m.max)}, meio ${brl(m.median)}, Fruvi ${brl(r.price)}"><i class="band" style="left:${at(m.min)}%;right:${100 - at(m.max)}%"></i><i class="mid" style="left:${at(m.median)}%"></i><i class="us" style="left:${at(r.price)}%"></i></div>`;
  }
  const MCOLS = [
    ['price', 'Fruvi', r => `<b>${brl(r.price)}</b><small>${esc(r.unit)}</small>`],
    ['median', 'Meio do mercado', r => r.market.count ? `<b>${brl(r.market.median)}</b><small>${r.market.count} loja${r.market.count > 1 ? 's' : ''}</small>` : '<small>sem preço comparável</small>'],
    ['ruler', 'Do menor ao maior', r => ruler(r) || '—'],
    ['diff', 'Diferença', r => { const c = POS[r.reading.key][1]; return r.reading.differencePct == null ? '—' : `<b style="color:${c}">${sign(r.reading.differencePct)}</b>`; }],
    ['minimum', 'Preço mínimo', r => r.minimum == null ? '<small>falta custo</small>' : `<b style="${r.price < r.minimum ? `color:${R}` : ''}">${brl(r.minimum)}</b>${r.price < r.minimum ? '<small>preço abaixo</small>' : ''}`],
    ['data', 'Dados', r => conf(r.reading.dataConfidence, 'Dados')],
    ['advice', 'Sugestão', r => r.recommended ? `<b>${brl(r.recommended)}</b><small>confiança ${CONF[r.commercialConfidence]?.[0] || '—'}</small>` : '<small>manter</small>']
  ];
  const DEFAULT_COLS = ['price', 'median', 'ruler', 'diff', 'data', 'advice'];
  let mcols; try { mcols = JSON.parse(localStorage.getItem('fruvi_iq_cols') || 'null'); } catch {}
  const cols = () => MCOLS.filter(c => (mcols || DEFAULT_COLS).includes(c[0]));
  function market() {
    const d = need('market', '/market');
    if (!d) return wait('market');
    const f = I.filter.market || 'all', n = k => d.rows.filter(r => r.reading.key === k).length;
    const rows = d.rows.filter(r => (f === 'all' || r.reading.key === f) && hit(r.name)).sort((a, b) => (b.reading.key === 'insufficient' || b.reading.key === 'expired' ? 0 : 1) - (a.reading.key === 'insufficient' || a.reading.key === 'expired' ? 0 : 1) || Math.abs(b.reading.differencePct ?? 0) - Math.abs(a.reading.differencePct ?? 0));
    return `<div class="iq-row iq-side">${pill('Todos', d.rows.length, f === 'all', "FruviIntel.setFilter('market','all')")}${Object.entries(POS).filter(([k]) => n(k)).map(([k, [l]]) => pill(l, n(k), f === k, `FruviIntel.setFilter('market','${k}')`)).join('')}</div>
      <div class="iq-row nowrap">${searchBox()}<details class="iq-cols" ${I.colsOpen ? 'open' : ''} ontoggle="FruviIntel.colsOpen(this.open)"><summary class="lg-btn-glass">Colunas</summary><div class="fk-pop">${MCOLS.map(c => `<label><input type="checkbox" ${cols().includes(c) ? 'checked' : ''} onchange="FruviIntel.col('${c[0]}',this.checked)">${c[1]}</label>`).join('')}</div></details>${btn('Faixas', 'FruviIntel.settings()', 'lg-btn-glass')}</div>
      ${d.demoBands ? msg('As faixas (−12%, −3%, +5% e +15%) são de demonstração. Você define as suas em Faixas.') : ''}
      ${rows.length ? `<div class="iq-card iq-list">${rows.slice(0, size('market')).map(r => { const [l, c] = POS[r.reading.key]; return `<div class="iq-item ${I.open['m' + r.id] ? 'on' : ''}">
        <button type="button" class="iq-mrow" aria-expanded="${!!I.open['m' + r.id]}" onclick="FruviIntel.toggle(${arg('m' + r.id)})"><span class="who">${photo(r.id)}<span><b>${esc(r.name)}</b>${chip(l, c)}</span></span><span class="cells" style="--n:${cols().length}">${cols().map(x => `<span data-k="${x[0]}"><em>${x[1]}</em>${x[2](r)}</span>`).join('')}</span></button>
        ${I.open['m' + r.id] ? `<div class="iq-more"><p>${esc(r.reading.text)} <span class="mut">Base: ${esc(r.reading.dataWhy)}.</span></p>${r.market.items.map(i => { const [g, gc, gt] = GRADE[i.grade] || GRADE.D; return `<div class="iq-line"><span class="iq-g" style="--c:${gc}" title="${gt}">${g}</span><div class="grow"><b>${esc(i.establishment)}</b><small>${esc(i.productName)} · ${day(i.collectedOn)}${i.used ? '' : ` · fora da conta: ${esc(i.why || i.gradeWhy || 'há uma leitura mais nova desta loja')}`}</small></div><b>${i.pricePerUnit != null ? brl(i.pricePerUnit) : brl(i.price)}</b></div>`; }).join('')}
          <p class="mut">Sugestão: ${esc(r.actionWhy)}</p><div class="iq-row">${btn('Simular preço', `FruviIntel.product(${arg(r.id)})`)}${btn('Pedir pesquisa', `FruviIntel.research(${arg(r.id)})`)}${btn('Abrir produto', `FruviIntel.openProduct(${arg(r.id)})`)}</div></div>` : ''}</div>`; }).join('')}</div>${more('market', rows.length, size('market'))}` : empty('Nenhum produto', 'Nada neste filtro.')}`;
  }

  /* ---------- compra ---------- */
  const BUY = { good: ['Comprando bem', G], fair: ['Compra razoável', B], negotiate: ['Negociar', O], unknown: ['Sem comparação', Z] };
  function buying() {
    const d = need('buying', '/buying');
    if (!d) return wait('buying');
    const f = I.filter.buying || 'all', n = k => d.rows.filter(r => r.reading.key === k).length;
    const rows = d.rows.filter(r => (f === 'all' || r.reading.key === f) && hit(r.name)).sort((a, b) => (b.reading.negotiate || 0) * (b.sold || 0) - (a.reading.negotiate || 0) * (a.sold || 0) || (b.reading.negotiatePct || 0) - (a.reading.negotiatePct || 0));
    return `<div class="iq-kpis">${['good', 'fair', 'negotiate', 'unknown'].map(k => kpi(n(k), BUY[k][0], BUY[k][1], `FruviIntel.setFilter('buying','${f === k ? 'all' : k}')`, f === k)).join('')}${kpi(brl(d.savingInPeriod), 'economia possível em 30 dias, se negociar tudo')}</div>
      ${d.suppliers.length ? `<details class="iq-card iq-sup"><summary><b>Quem mais aumentou</b><small>média do custo na última mudança</small></summary>${d.suppliers.map(s => `<div class="iq-line"><div class="grow"><b>${esc(s.name || 'Sem fornecedor')}</b><small>${s.products} produto${s.products > 1 ? 's' : ''} · ${s.worst.map(w => `${esc(w.name)} ${sign(w.pct)}`).join(' · ')}</small></div><b style="color:${s.averagePct > 0 ? O : G}">${sign(s.averagePct)}</b></div>`).join('')}</details>` : ''}
      ${searchBox()}${rows.length ? `<div class="iq-card iq-list">${rows.slice(0, size('buying')).map(r => { const x = r.reading, [, c] = BUY[x.key] || BUY.unknown; return `<div class="iq-item ${I.open['b' + r.id] ? 'on' : ''}">
        <button type="button" class="iq-mrow" aria-expanded="${!!I.open['b' + r.id]}" onclick="FruviIntel.toggle(${arg('b' + r.id)})"><span class="who">${photo(r.id)}<span><b>${esc(r.name)}</b>${chip(x.label, c)}</span></span><span class="cells" style="--n:5">
          <span><em>Pagamos</em><b>${brl(r.cost)}</b><small>${r.costDate ? 'desde ' + day(r.costDate) : ''}</small></span><span><em>Dá para pagar até</em><b>${brl(x.maxCost)}</b><small>${esc(x.maxCostRule || '')}</small></span>
          <span><em>Pedir de desconto</em><b style="${x.negotiate > 0 ? `color:${O}` : ''}">${x.negotiate > 0 ? brl(x.negotiate) : '—'}</b><small>${x.negotiate > 0 ? pct(x.negotiatePct) : ''}</small></span><span><em>Compra anterior</em><b>${brl(x.previous)}</b></span><span><em>Margem hoje</em><b style="${x.marginNowPct < 0 ? `color:${R}` : ''}">${pct(x.marginNowPct)}</b></span></span></button>
        ${I.open['b' + r.id] ? `<div class="iq-more"><p>${esc(x.text)}</p><ul>${x.evidence.map(e => `<li>${esc(e)}</li>`).join('')}</ul>
          <div class="iq-kpis">${['7', '15', '30', '90'].map(k => kpi(x.changePct?.[k] == null ? '—' : sign(x.changePct[k]), `custo em ${k} dias`, x.changePct?.[k] > 0 ? O : x.changePct?.[k] < 0 ? G : '#fff')).join('')}${kpi(brl(x.average), 'custo médio')}${kpi(brl(x.lowest), 'menor custo')}</div>
          ${r.box ? `<p class="mut">Caixa: ${nf(r.box.boughtPct ?? r.box.useExcessPct ?? null)}</p>`.replace(/<p class="mut">Caixa: —<\/p>/, '') : ''}${r.problems ? `<p class="mut">${r.problems} problema(s) registrado(s) em ${r.ordersWithProduct} pedidos.</p>` : ''}
          ${x.missing?.length ? `<p class="mut">Para responder melhor, falta: ${x.missing.map(esc).join(', ')}.</p>` : ''}<div class="iq-row">${conf(x.confidence)}<a class="lg-btn-glass lg-btn-sm" href="/compras/">Abrir Compras</a></div></div>` : ''}</div>`; }).join('')}</div>${more('buying', rows.length, size('buying'))}` : empty('Nenhum produto', 'Nada neste filtro.')}`;
  }

  /* ---------- simulador ---------- */
  const MODES = [['current', 'Manter o preço de hoje'], ['surcharge', 'Tabela + acréscimo'], ['rules', 'Regra de cada produto'], ['market', 'Seguir o mercado']];
  const ROUND = [['', 'Como a política manda'], ['exact', 'Sem arredondar'], ['x.99', 'Final 99'], ['x.90', 'Final 90'], ['x.49', 'Final 49'], ['x.50', 'Final 50']];
  const SCOPE = [['all', 'Catálogo inteiro'], ['category', 'Categoria'], ['supplier', 'Fornecedor'], ['strategy', 'Estratégia'], ['products', 'Escolher produtos'], ['margin_below', 'Margem abaixo de'], ['above_market', 'Acima do mercado']];
  const FIELDS = [['surchargePct', 'Acréscimo sobre a tabela %', s => s.mode === 'surcharge'], ['marketOffsetPct', 'Em relação ao mercado %', s => s.mode === 'market'], ['priceChangePct', 'Mexer no preço %', s => s.mode === 'current']];
  const EXTRA = [['listChangePct', 'Tabela do fornecedor muda %'], ['supplierDiscountPct', 'Desconto do fornecedor %'], ['discountPct', 'Desconto promocional %'], ['feePct', 'Taxa de pagamento %'], ['taxPct', 'Imposto %'], ['otherPerUnit', 'Outro custo por unidade R$'], ['minMarginPct', 'Margem mínima %']];
  const sel = (id, opts, v, go, label) => `<select id="${id}" class="fk-in" aria-label="${esc(label)}" onchange="${go}">${opts.map(([k, l]) => `<option value="${esc(k)}" ${String(k) === String(v ?? '') ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const box = (i, k, l, v) => `<label class="iq-f">${l}<input class="fk-in" inputmode="decimal" id="iqS${i}${k}" value="${esc(v ?? '')}" oninput="FruviIntel.sc(${i},'${k}',this.value)"></label>`;
  function simulator() {
    const p = need('presets', '/strategies/presets');
    if (!p) return wait('presets');
    const S = I.sim;
    if (!S.sc) S.sc = p.presets.map(x => ({ ...x }));
    const opts = S.kind === 'category' ? p.categories.map(c => [c, typeof CATEGORIES !== 'undefined' && CATEGORIES.find?.(x => x.id === c)?.name || c.replace(/-/g, ' ').replace(/^./, m => m.toUpperCase())]) : S.kind === 'supplier' ? p.suppliers.map(x => [x, x]) : S.kind === 'strategy' ? p.strategies.map(x => [x.key, x.label]) : null;
    if (opts && !opts.some(o => o[0] === S.value)) S.value = opts[0]?.[0] || '';
    return `${msg('É uma simulação. Nada muda na loja: preço novo só passa pela Caixa de aprovação.')}
      <div class="iq-card iq-pad"><div class="iq-form" style="max-width:620px"><label class="iq-f">O que simular${sel('iqKind', SCOPE, S.kind, "FruviIntel.scope('kind',this.value)", 'O que simular')}</label>
        ${opts ? `<label class="iq-f">Qual${sel('iqVal', opts, S.value, "FruviIntel.scope('value',this.value)", 'Qual')}</label>` : ''}${S.kind === 'margin_below' ? `<label class="iq-f">Margem %<input id="iqLimit" class="fk-in" inputmode="decimal" value="${esc(S.limit)}" oninput="FruviIntel.scope('limit',this.value,1)"></label>` : ''}
        ${S.kind === 'products' ? `<div class="iq-f">Produtos${btn(S.ids.size ? `${S.ids.size} escolhido${S.ids.size > 1 ? 's' : ''}` : 'Escolher…', 'FruviIntel.choose()', 'lg-btn-glass iq-wide')}</div>` : ''}</div></div>
      <div class="iq-scs">${S.sc.map((s, i) => `<section class="iq-card iq-pad iq-sc"><label class="iq-f">Cenário ${'ABCDEF'[i]}<input class="fk-in" id="iqS${i}name" maxlength="60" value="${esc(s.name)}" oninput="FruviIntel.sc(${i},'name',this.value)"></label>
        <label class="iq-f">Como formar o preço${sel(`iqS${i}mode`, MODES, s.mode, `FruviIntel.sc(${i},'mode',this.value,1)`, 'Como formar o preço')}</label>
        ${FIELDS.filter(f => f[2](s)).map(([k, l]) => box(i, k, l, s[k])).join('')}
        <details ${S.extra === i ? 'open' : ''} ontoggle="FruviIntel.extra(${i},this.open)"><summary>Mais ajustes${EXTRA.some(([k]) => s[k] != null && s[k] !== '') || s.rounding ? ' ·&nbsp;<b>em uso</b>' : ''}</summary><div class="iq-ex">${EXTRA.map(([k, l]) => box(i, k, l, s[k])).join('')}<label class="iq-f">Arredondamento${sel(`iqS${i}r`, ROUND, s.rounding || '', `FruviIntel.sc(${i},'rounding',this.value)`, 'Arredondamento')}</label></div></details>
        <label class="iq-ck"><input type="checkbox" class="fk-switch" ${s.protect ? 'checked' : ''} onchange="FruviIntel.sc(${i},'protect',this.checked)">Respeitar o preço mínimo</label></section>`).join('')}</div>
      <div class="iq-row" style="justify-content:space-between"><span class="mut">${p.missing.length ? `Falta informar: ${p.missing.map(esc).join(', ')}.` : `Contas com taxa de ${pct(p.variable.feePct)}, imposto de ${pct(p.variable.taxPct)} e embalagem de ${pct(p.variable.packagingPct)}.`}</span><div class="iq-row">${btn('Voltar ao início', 'FruviIntel.resetSim()', 'lg-btn-glass')}${btn(S.busy ? 'Simulando…' : 'Simular', 'FruviIntel.run()', 'lg-btn-primary', S.busy ? 'disabled' : '')}</div></div>
      ${S.err ? msg(S.err, 1) : ''}<div id="iqResult">${S.result ? result(S.result) : ''}</div>`;
  }
  function result(d) {
    const S = I.sim, best = d.results.reduce((a, r, i) => r.impact != null && r.impact > (d.results[a]?.impact ?? 0) ? i : a, -1), cur = d.results[S.now] || d.results[0];
    const rows = [['Preço médio', x => brl(x.after.averagePrice), brl(cur.before.averagePrice)], ['Margem média', x => pct(x.after.averageMarginPct), pct(cur.before.averageMarginPct)], ['Venda no período', x => brl(x.after.revenue), brl(cur.before.revenue)], ['Sobra no período', x => brl(x.after.contribution), brl(cur.before.contribution)],
      ['Diferença', x => `<b style="color:${x.impact > 0 ? G : x.impact < 0 ? R : '#fff'}">${money(x.impact)}</b>`, '—'], ['Abaixo do mínimo', x => `<span style="${x.after.belowMinimum ? `color:${R}` : ''}">${x.after.belowMinimum}</span>`, cur.before.belowMinimum], ['No preço do mercado ou abaixo', x => x.after.withMarket ? `${x.after.competitive} de ${x.after.withMarket}` : 'sem pesquisa', cur.before.withMarket ? `${cur.before.competitive} de ${cur.before.withMarket}` : '—'],
      ['Sobem · descem · ficam', x => `${x.up} · ${x.down} · ${x.same}`, '—'], ['Venda com custo conhecido', x => pct(x.coveragePct), '—']];
    const list = cur.rows.filter(r => (S.show === 'all' || (S.show === 'below' ? r.belowMinimum : r.before !== r.after || r.costBefore !== r.costAfter)) && hit(r.name)).sort((a, b) => Math.abs((b.totalAfter ?? 0) - (b.totalBefore ?? 0)) - Math.abs((a.totalAfter ?? 0) - (a.totalBefore ?? 0)));
    return `<div class="iq-card iq-tw"><table class="iq-t"><caption>${d.products} produtos · ${esc(d.period.label)}</caption><thead><tr><th scope="col">Lado a lado</th><th scope="col">Hoje</th>${d.results.map((r, i) => `<th scope="col" class="${i === S.now ? 'on' : ''}"><button type="button" onclick="FruviIntel.pickSc(${i})" aria-pressed="${i === S.now}">${esc(r.name)}${i === best ? `<small style="color:${G}">maior sobra na conta</small>` : ''}</button></th>`).join('')}</tr></thead>
      <tbody>${rows.map(([l, f, b]) => `<tr><th scope="row">${l}</th><td>${b}</td>${d.results.map((r, i) => `<td class="${i === S.now ? 'on' : ''}">${f(r)}</td>`).join('')}</tr>`).join('')}</tbody></table></div>
      <details class="iq-card iq-pad"><summary>O que esta conta supõe</summary><ul>${d.assumptions.map(a => `<li>${esc(a)}</li>`).join('')}</ul></details>
      <div class="iq-row">${pill('Só o que muda', null, S.show === 'changed', "FruviIntel.showRows('changed')")}${pill('Abaixo do mínimo', null, S.show === 'below', "FruviIntel.showRows('below')")}${pill('Todos', null, S.show === 'all', "FruviIntel.showRows('all')")}</div>${searchBox()}
      ${list.length ? `<div class="iq-card iq-tw"><table class="iq-t prod"><caption>${esc(cur.name)}</caption><thead><tr><th scope="col">Produto</th><th scope="col">Hoje</th><th scope="col">Simulado</th><th scope="col">Mínimo</th><th scope="col">Margem</th><th scope="col">Sobra por unidade</th><th scope="col">Efeito no período</th><th scope="col">Contra o mercado</th></tr></thead><tbody>${list.slice(0, size('sim')).map(r => { const e = r.totalAfter != null && r.totalBefore != null ? r.totalAfter - r.totalBefore : null; return `<tr><th scope="row">${esc(r.name)}${r.belowMinimum ? `<small style="color:${R}">abaixo do mínimo</small>` : ''}${r.note ? `<small>${esc(r.note)}</small>` : ''}</th><td>${brl(r.before)}</td><td><b style="color:${r.after > r.before ? G : r.after < r.before ? B : '#fff'}">${r.after > r.before ? '↑ ' : r.after < r.before ? '↓ ' : ''}${brl(r.after)}</b></td><td>${brl(r.minimum)}</td><td>${r.marginBefore == null && r.marginAfter == null ? '—' : `${pct(r.marginBefore)} → ${pct(r.marginAfter)}`}</td><td>${r.unitBefore == null && r.unitAfter == null ? '—' : `${brl(r.unitBefore)} → ${brl(r.unitAfter)}`}</td><td style="${e < 0 ? `color:${R}` : ''}">${money(e)}</td><td>${sign(r.vsMarketPct)}</td></tr>`; }).join('')}</tbody></table></div>${more('sim', list.length, size('sim'))}` : empty('Nenhum produto', 'Nenhum produto neste filtro.')}`;
  }
  async function run() {
    const S = I.sim, n = v => v === '' || v == null ? null : num(v);
    if (S.kind === 'products' && !S.ids.size) { S.err = 'Escolha pelo menos um produto.'; return redraw(); }
    const scenarios = S.sc.map(s => ({ name: s.name, mode: s.mode, protect: !!s.protect, rounding: s.rounding || null, ...Object.fromEntries([...FIELDS.filter(f => f[2](s)), ...EXTRA].map(([k]) => [k, n(s[k])])) }));
    S.busy = true; S.err = ''; redraw();
    try { S.result = await api('/strategies/simulate', 'POST', { scope: { kind: S.kind, value: S.value || null, ids: [...S.ids], marginBelowPct: n(S.limit) }, scenarios, details: true }); S.now = Math.min(S.now, S.result.results.length - 1); I.more.sim = 40; }
    catch (e) { S.err = e.message; S.result = null; }
    S.busy = false; redraw();
    if (S.result) requestAnimationFrame(() => document.getElementById('iqResult')?.scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion:reduce)').matches ? 'auto' : 'smooth', block: 'start' }));
  }
  function choose() {
    const all = (typeof PRODUCTS !== 'undefined' ? PRODUCTS : I.d.market?.data.rows || []).filter(p => p.active !== false);
    pop('Escolher produtos', `<input class="fk-in" id="iqPq" placeholder="Buscar…" aria-label="Buscar produto" oninput="FruviIntel.pickFind(this.value)"><div class="iq-picks">${all.map(p => `<label data-n="${esc(plain(p.name))}"><input type="checkbox" ${I.sim.ids.has(p.id) ? 'checked' : ''} onchange="FruviIntel.pick(${arg(p.id)},this.checked)">${photo(p.id)}<span>${esc(p.name)}</span></label>`).join('')}</div>`, btn('Limpar', 'FruviIntel.clearPicks()', 'lg-btn-glass') + btn('Pronto', 'FruviIntel.close(1)', 'lg-btn-primary'));
  }

  /* ---------- curva ABC ---------- */
  const CRIT = [['contribution', 'Sobra'], ['revenue', 'Venda'], ['orders', 'Pedidos'], ['quantity', 'Quantidade'], ['capital', 'Dinheiro na compra']];
  const CLS = { A: ['A', G, 'sustentam a operação'], B: ['B', Y, 'ajudam no resultado'], C: ['C', Z, 'pesam pouco'], negative: ['−', R, 'dão prejuízo'], none: ['0', Z, 'sem venda no período'] };
  const CELL = { high_high: ['Muita gente pede, sobra bem', 'Proteger preço e entrega', G], high_low: ['Muita gente pede, sobra pouco', 'Rever preço ou custo', O], low_high: ['Pouca gente pede, sobra bem', 'Mostrar mais na loja', B], low_low: ['Pouca gente pede, sobra pouco', 'Observar antes de manter', Z] };
  function abc() {
    const view = I.filter.abcView || 'curve', seg = `<div class="lg-seg">${[['curve', 'Curva'], ['roles', 'Papel de cada produto']].map(([k, l]) => `<button type="button" class="lg-seg-btn ${view === k ? 'active' : ''}" onclick="FruviIntel.setFilter('abcView','${k}')">${l}</button>`).join('')}</div>`;
    return `<div class="iq-row" style="justify-content:space-between">${seg}${rangeBar()}</div>${view === 'roles' ? roles() : curve()}`;
  }
  function curve() {
    const d = need('abc', `/abc?${range()}&criterion=${I.criterion}`);
    const crit = `<div class="iq-row iq-side">${CRIT.map(([k, l]) => pill(l, null, I.criterion === k, `FruviIntel.setCriterion('${k}')`)).join('')}</div>`;
    if (!d) return crit + wait('abc');
    if (!d.orders) return crit + empty('Nenhuma venda no período', 'Escolha um período maior. A curva aparece sozinha quando houver pedidos.');
    const fmt = v => I.criterion === 'orders' || I.criterion === 'quantity' ? nf(v) : brl(v);
    return crit + few(d) + d.curves.map(c => {
      const n = k => c.rows.filter(r => r.class === k), rows = c.rows.filter(r => (I.cls === 'all' || r.class === I.cls) && hit(r.name)), top = Math.max(...c.rows.map(r => Math.abs(r.value || 0)), 1);
      return `${c.group ? `<h2 class="iq-h">${esc(c.group)}</h2>` : ''}<div class="iq-kpis">${['A', 'B', 'C', 'negative', 'none'].filter(k => n(k).length).map(k => kpi(n(k).length, `${k.length === 1 ? 'classe ' + k + ': ' : ''}${CLS[k][2]}`, CLS[k][1], `FruviIntel.setCls('${I.cls === k ? 'all' : k}')`, I.cls === k)).join('')}${kpi(fmt(c.total), 'total no período')}</div>
        <div class="iq-card iq-list">${rows.slice(0, size('abc')).map(r => `<button type="button" class="iq-abc" onclick="FruviIntel.orders(${arg(r.productId)})"><span class="iq-g" style="--c:${(CLS[r.class] || CLS.none)[1]}">${(CLS[r.class] || CLS.none)[0]}</span><span class="n">${esc(r.name)}</span><span class="bar"><i style="width:${Math.max(.6, 100 * Math.abs(r.value || 0) / top)}%;background:${(CLS[r.class] || CLS.none)[1]}"></i></span><b>${fmt(r.value)}</b><small>${pct(r.sharePct)} · soma ${pct(r.cumulativePct)}</small></button>`).join('') || '<div class="iq-empty"><p>Nada neste filtro.</p></div>'}</div>${more('abc', rows.length, size('abc'))}${c.outside ? msg(`${c.outside} produto(s) ficaram de fora porque falta o custo de alguma venda.`) : ''}`;
    }).join('') + (d.matrix ? `<h2 class="iq-h">Popular e lucrativo</h2><div class="iq-mx">${Object.entries(CELL).map(([k, [t, a, c]]) => { const l = d.matrix.cells.filter(x => x.quadrant === k), all = I.cell === k; return `<section class="iq-card iq-pad" style="--c:${c}"><h3>${t}<span>${l.length}</span></h3><small>${a}</small><p>${(all ? l : l.slice(0, 8)).map(x => `<button type="button" onclick="FruviIntel.orders(${arg(x.productId)})">${esc(x.name)}</button>`).join('')}${l.length > 8 ? `<button type="button" class="m" onclick="FruviIntel.setCell('${all ? '' : k}')">${all ? 'menos' : `+${l.length - 8}`}</button>` : ''}</p></section>`; }).join('')}</div>
      <p class="mut">Corte: ${nf(d.matrix.ordersCut)} pedidos e ${brl(d.matrix.contributionCut)} de sobra (o produto do meio do catálogo).${d.matrix.outside?.length ? ` Sem custo completo: ${d.matrix.outside.map(esc).join(', ')}.` : ''}</p>` : '');
  }
  function roles() {
    const d = need('roles', '/strategies?' + range());
    if (!d) return wait('roles');
    const rows = d.rows.filter(r => hit(r.name)).sort((a, b) => (b.reading.tags.length - a.reading.tags.length));
    return msg('São sugestões. A estratégia real só muda em Regras, por você.') + few(d) + searchBox() + `<div class="iq-cards">${rows.slice(0, size('roles')).map(r => `<article class="iq-card iq-op"><header>${photo(r.id)}<div><b>${esc(r.name)}</b><small>Hoje: ${esc(r.currentLabel)}${r.setByTeam ? ' (definida pela equipe)' : ''}</small></div>${r.reading.suggested ? chip(r.suggestedLabel || 'Manter', G) : chip('Sem sugestão', Z)}</header>
      <p>${esc(r.reading.reason)}</p>${r.reading.tags.length ? `<div class="iq-row">${r.reading.tags.map(t => `<span class="iq-tag" title="${esc(`${t.reason} ${t.limit || ''}`)}">${esc(t.label)}</span>`).join('')}</div>` : ''}
      <details><summary>Em que se baseia</summary><ul>${r.reading.tags.map(t => `<li><b>${esc(t.label)}:</b> ${esc(t.reason)} (${esc(t.data)}, confiança ${CONF[t.confidence]?.[0] || '—'}) ${esc(t.limit || '')}</li>`).join('')}${r.reading.missing.length ? `<li>Falta: ${r.reading.missing.map(esc).join(', ')}.</li>` : ''}</ul></details>
      <footer>${conf(r.reading.confidence)}${r.suggestedPrice != null ? `<span class="mut">preço na sugestão ${brl(r.suggestedPrice)}${r.monthlyImpact != null ? ` · ${money(r.monthlyImpact)} em 30 dias*` : ''}</span>` : ''}</footer></article>`).join('')}</div>${more('roles', rows.length, size('roles'))}`;
  }
  async function orders(id) {
    const name = nameOf(id);
    pop(name, '<p class="mut">Buscando pedidos…</p>');
    try { const d = await api(`/abc/orders?productId=${encodeURIComponent(id)}&${range()}`);
      pop(name, `<p class="mut">${d.total} pedido${d.total === 1 ? '' : 's'} no período${d.orders.length < d.total ? `, mostrando ${d.orders.length}` : ''}.</p>${d.orders.map(o => `<button type="button" class="iq-line iq-lb" onclick="FruviIntel.order(${arg(o.orderId)})"><div class="grow"><b>${day(o.day)}</b><small>${nf(o.quantity, 3)} ${esc(o.measure)} · pedido ${esc(String(o.orderId).slice(-6))}</small></div><div style="text-align:right"><b>${brl(o.revenue)}</b><small style="${o.contribution < 0 ? `color:${R}` : ''}">sobra ${brl(o.contribution)}</small></div></button>`).join('') || '<p>Nenhum pedido.</p>'}`, btn('Simular preço', `FruviIntel.product(${arg(id)})`, 'lg-btn-primary'));
    } catch (e) { popError(e); }
  }

  /* ---------- sacola ---------- */
  const EV = { strong: ['Sinal forte', G], moderate: ['Sinal médio', Y], medium: ['Sinal médio', Y], weak: ['Sinal fraco', Z] };
  function basket() {
    const d = need('basket', '/basket?' + range());
    if (!d) return rangeBar() + wait('basket');
    if (!d.orders) return rangeBar() + empty('Nenhuma venda no período', 'Quando houver pedidos com mais de um produto, os pares aparecem aqui.');
    const pairs = d.pairs.filter(p => hit(p.nameA) || hit(p.nameB)), items = [...d.items].filter(i => hit(i.name)).sort((a, b) => b.averageTicketWith - b.averageTicketWithout - (a.averageTicketWith - a.averageTicketWithout));
    return `${rangeBar()}<div class="iq-kpis">${kpi(nf(d.orders, 0), 'pedidos no período')}${kpi(pct(100 * d.multiItem / d.orders), 'levam mais de um produto')}${kpi(d.pairs.length, 'pares que saem juntos mais que o normal')}</div>${few(d)}${msg(d.note)}${searchBox()}
      <h2 class="iq-h">Saem juntos</h2>${pairs.length ? `<div class="iq-cards">${pairs.slice(0, size('basket')).map(p => { const [l, c] = EV[p.evidence] || EV.weak; return `<article class="iq-card iq-op"><header>${photo(p.a)}${photo(p.b)}<div><b>${esc(p.nameA)} + ${esc(p.nameB)}</b><small>${p.orders} pedidos</small></div>${chip(l, c)}</header><p>De cada 100 que levam ${esc(p.nameA)}, <b>${nf(p.confidencePct, 0)}</b> levam ${esc(p.nameB)}: ${nf(p.lift)} vezes o normal.</p><footer><span class="mut">sobra média do par ${brl(p.contribution)}</span></footer></article>`; }).join('')}</div>${more('basket', pairs.length, size('basket'))}` : empty('Nenhum par claro', 'Nenhum par de produtos sai junto mais do que o acaso explicaria neste período.')}
      <h2 class="iq-h">Compra média com e sem o produto</h2><div class="iq-card iq-tw"><table class="iq-t prod"><thead><tr><th scope="col">Produto</th><th scope="col">Pedidos</th><th scope="col">Com ele</th><th scope="col">Sem ele</th><th scope="col">Diferença</th></tr></thead><tbody>${items.slice(0, 15).map(i => `<tr><th scope="row">${esc(i.name)}</th><td>${nf(i.orders, 0)}</td><td>${brl(i.averageTicketWith)}</td><td>${brl(i.averageTicketWithout)}</td><td>${money(i.averageTicketWith - i.averageTicketWithout)}</td></tr>`).join('')}</tbody></table></div>`;
  }

  /* ---------- pop-ups ---------- */
  const nameOf = id => (typeof getProd === 'function' && getProd(id)?.name) || id;
  let back = null;
  function root() { let el = document.getElementById('iqModal'); if (!el) { el = document.createElement('div'); el.id = 'iqModal'; document.body.appendChild(el); } return el; }
  function close(draw) { root().innerHTML = ''; I.modal = null; if (draw) redraw(); back?.focus?.(); back = null; }
  document.addEventListener('keydown', e => {
    const box = document.querySelector('#iqModal [role=dialog]'); if (!box || document.querySelector('.fk-menu')) return;
    if (e.key === 'Escape') return close();
    if (e.key !== 'Tab') return;
    const f = [...box.querySelectorAll('button,input,select,a,summary')].filter(x => !x.disabled && x.tabIndex >= 0 && x.offsetParent), first = f[0], last = f[f.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); } else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  });
  function pop(title, main, foot = '', small) {
    if (!root().innerHTML) back = document.activeElement;
    root().innerHTML = `<div class="fixed inset-0 z-[90] flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-label="${esc(title)}"><div class="anim-fade absolute inset-0 bg-black/75 backdrop-blur-md" onclick="FruviIntel.close()"></div>
      <div class="anim-pop os-glass fk-pop iq iq-pop ${small ? 'sm' : ''}"><header><h3>${esc(title)}</h3><button type="button" class="iq-x" aria-label="Fechar" onclick="FruviIntel.close()"><svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg></button></header><main>${main}</main>${foot ? `<footer>${foot}</footer>` : ''}</div></div>`;
    root().querySelector('.iq-x').focus();
  }
  const popError = e => { const m = root().querySelector('main'); if (!m) return; m.querySelector('.iq-msg.bad')?.remove(); m.insertAdjacentHTML('afterbegin', msg(e.message || e, 1)); m.scrollTop = 0; };
  const LV = [['Conservador', -5], ['Moderado', -10], ['Agressivo', -20]];
  async function product(id) {
    pop(nameOf(id), '<p class="mut">Calculando…</p>');
    try {
      const d = await api(`/price-response/${encodeURIComponent(id)}?days=90`); I.modal = { d };
      const o = d.observed, W = 640, H = 150, pts = d.points || [], pr = pts.map(p => p.price), qs = pts.map(p => p.quantityPerDay), a = Math.min(...pr, d.price), b = Math.max(...pr, d.price), q = Math.max(...qs, .001);
      const x = v => b === a ? W / 2 : 34 + (W - 68) * (v - a) / (b - a), y = v => H - 16 - (H - 34) * v / q;
      pop(d.name, `<div class="iq-kpis">${kpi(brl(d.price), 'preço hoje')}${kpi(brl(d.cost), 'custo')}${kpi(brl(d.minimum), 'preço mínimo', d.price < d.minimum ? R : '#fff')}${kpi(pct(d.maxDiscountPct), 'maior desconto possível')}${kpi(nf(d.sold30), 'vendidos em 30 dias')}</div>
        ${d.missing.length ? msg(`Falta informar: ${d.missing.join(', ')}. A conta fica incompleta.`) : ''}
        <h4>Se o preço mudar <em>conta exata</em></h4><div class="iq-tw"><table class="iq-t"><thead><tr><th scope="col">Mudança</th><th scope="col">Preço</th><th scope="col">Sobra por unidade</th><th scope="col">Margem</th><th scope="col">Venda para empatar</th></tr></thead><tbody>${d.steps.map(s => stepRow(s)).join('')}</tbody></table></div>
        <div class="iq-form"><label class="iq-f">Testar outro preço R$<input id="iqTry" class="fk-in" inputmode="decimal" placeholder="Ex.: ${nf(d.price * .93, 2)}" oninput="FruviIntel.try(this.value)"></label><div id="iqTryOut" class="iq-try" aria-live="polite"></div></div>
        <h4>O que já aconteceu <em>medida do passado</em></h4><p>${esc(o.text)}${o.elasticity != null ? ` Quando o preço sobe 1%, a venda muda cerca de ${nf(o.elasticity, 2)}%.` : ''}</p>${pts.length > 1 && b > a ? `<svg viewBox="0 0 ${W} ${H}" class="iq-svg" role="img" aria-label="Preço e venda por dia, por semana">${pts.map(p => `<circle cx="${x(p.price)}" cy="${y(p.quantityPerDay)}" r="6" fill="${p.special ? 'none' : G}" stroke="${G}" stroke-width="2"><title>${brl(p.price)}: ${nf(p.quantityPerDay)} por dia</title></circle>`).join('')}<text x="34" y="${H - 1}">${brl(a)}</text><text x="${W - 34}" y="${H - 1}" text-anchor="end">${brl(b)}</text><text x="4" y="12">venda por dia (até ${nf(q)})</text></svg>` : ''}
        <div class="iq-row">${conf(o.confidence)}</div>${o.missing?.length ? `<p class="mut">Para medir de verdade, falta: ${o.missing.map(esc).join(', ')}.</p>` : ''}<details><summary>Limites desta medida</summary><ul>${d.limits.map(l => `<li>${esc(l)}</li>`).join('')}</ul></details>`, btn('Abrir produto', `FruviIntel.openProduct(${arg(id)})`, 'lg-btn-glass') + btn('Fechar', 'FruviIntel.close()', 'lg-btn-primary'));
    } catch (e) { popError(e); }
  }
  const stepRow = s => { const l = LV.find(z => z[1] === s.pct); return `<tr><th scope="row">${sign(s.pct)}${l ? `<small>${l[0]}</small>` : ''}</th><td>${brl(s.price)}${s.belowMinimum ? `<small style="color:${R}">abaixo do mínimo</small>` : ''}</td><td style="${s.contribution < 0 ? `color:${R}` : ''}">${brl(s.contribution)}</td><td>${pct(s.marginPct)}</td><td>${s.need != null ? `${nf(s.need)} <small>${s.changePct != null ? sign(s.changePct) : ''}</small>` : `<small>${esc(s.text)}</small>`}</td></tr>`; };
  let trying;
  function tryPrice(v) {
    const d = I.modal?.d, n = num(v), out = document.getElementById('iqTryOut'); clearTimeout(trying);
    if (!d || !out) return; if (!n || n <= 0) { out.textContent = ''; return; }
    // a conta é do servidor: a mesma simulação de catálogo, com um produto só
    trying = setTimeout(async () => { try { const r = (await api('/strategies/simulate', 'POST', { scope: { kind: 'products', ids: [d.id] }, details: true, scenarios: [{ name: 'teste', mode: 'current', protect: false, rounding: 'exact', priceChangePct: (n / d.price - 1) * 100 }] })).results[0].rows[0]; if (document.getElementById('iqTry')?.value !== v) return;
      out.innerHTML = `<b>${brl(r.after)}</b> sobra <b style="${r.unitAfter < 0 ? `color:${R}` : ''}">${brl(r.unitAfter)}</b> por unidade, margem ${pct(r.marginAfter)}.${r.belowMinimum ? ` <span style="color:${R}">Fica abaixo do mínimo.</span>` : ''}`; } catch (e) { out.textContent = e.message; } }, 350);
  }
  const GLOSS = [['Custo', 'Quanto a Fruvi paga pelo produto, já com o desconto do fornecedor.', 'Tabela de R$ 10,00 com 10% de desconto: custo de R$ 9,00.'], ['Tabela', 'O preço da lista do fornecedor, antes do desconto.', 'A lista diz R$ 10,00.'], ['Acréscimo', 'Quanto somamos em cima da tabela para formar o preço.', 'Tabela de R$ 10,00 com 35% de acréscimo: R$ 13,50.'], ['Markup', 'Quanto somamos em cima do custo. Parece com o acréscimo, mas a base é o custo.', 'Custo de R$ 9,00 e preço de R$ 13,50: markup de 50%.'],
    ['Margem bruta', 'Do preço de venda, a parte que sobra depois de pagar só a mercadoria.', 'Vende por R$ 13,50, paga R$ 9,00: sobram R$ 4,50, ou 33%.'], ['Margem de contribuição', 'A parte que sobra depois da mercadoria, da taxa do pagamento, do imposto e da embalagem. É o que ajuda a pagar as contas fixas.', 'Dos R$ 4,50, saem R$ 1,50 de taxas e embalagem: sobram R$ 3,00.'], ['Preço mínimo', 'O menor preço que ainda deixa a margem mínima que você definiu.', 'Abaixo dele o sistema avisa e não sugere.'], ['Mediana', 'O preço do meio. Metade das lojas cobra mais, metade cobra menos. Uma loja muito cara não puxa o número.', 'R$ 5, R$ 6 e R$ 20: a mediana é R$ 6.'],
    ['Curva ABC', 'Separa os produtos por peso no resultado. A é o grupo que faz 80%, B os 15% seguintes e C os 5% finais.', 'Poucos produtos costumam estar no A.'], ['Elasticidade', 'Quanto a venda muda quando o preço muda. Só dá para medir com preços diferentes no passado.', '−1,5: preço 10% menor, venda cerca de 15% maior.'], ['Ticket médio', 'Quanto cada pedido vale, em média.', '10 pedidos somando R$ 800: ticket de R$ 80.'], ['Rentabilidade', 'Quanto um produto ou pedido deixa de resultado depois dos custos.', 'Vender muito não é o mesmo que ser rentável.'], ['Confiança', 'O quanto os dados sustentam a resposta. Não diz se a ideia é boa, diz se a base é firme.', 'Uma loja pesquisada: baixa. Quatro iguais: alta.'], ['Cobertura', 'Que parte da venda tem custo conhecido.', '90%: de cada R$ 100 vendidos, sabemos o custo de R$ 90.']];
  const glossary = () => pop('O que cada palavra quer dizer', `<dl class="iq-dl">${GLOSS.map(([t, d, e]) => `<div><dt>${t}</dt><dd>${d}<small>${e}</small></dd></div>`).join('')}</dl><p class="mut">Os exemplos são inventados.</p>`);

  async function questions() {
    pop('Perguntas prontas', '<p class="mut">Carregando…</p>');
    try { const l = I.index = I.index || await api('/answers/index'); pop('Perguntas prontas', `<p class="mut">O sistema responde com os dados da casa. Não é inteligência artificial.</p><div class="iq-qs">${l.map(q => `<button type="button" onclick="FruviIntel.answer(${arg(q.id)})">${esc(q.question)}</button>`).join('')}</div>`); } catch (e) { popError(e); }
  }
  const FIELD = { title: 'O que é', product: 'Produto', name: 'Produto', a: 'Produto', b: 'Sai junto com', supplier: 'Fornecedor', situation: 'Situação', diagnosis: 'Diagnóstico', actionLabel: 'O que fazer', products: 'Produtos', names: 'Exemplos', paying: 'Pagamos', target: 'Pedir', savingInPeriod: 'Economia no período', marginNowPct: 'Margem hoje', marginAfterPct: 'Margem depois',
    price: 'Preço', promo: 'Na promoção', upTo: 'Dá para ir até', median: 'Mercado', minimum: 'Mínimo', cost: 'Custo', costBefore: 'Custo antes', costAfter: 'Custo depois', before: 'Custo antes', after: 'Custo depois', changePct: 'Mudança', differencePct: 'Diferença', maxDiscountPct: 'Desconto máximo', marginBefore: 'Margem antes', marginAfter: 'Margem depois', marginPct: 'Margem', wanted: 'Margem mínima',
    averagePct: 'Aumento médio', orders: 'Pedidos', confidencePct: 'Levam juntos', lift: 'Vezes o normal', sold30: 'Vende em 30 dias', need: 'Precisa vender', sellMorePct: 'A mais', sharePct: 'Parte do total', contribution: 'Sobra', impact: 'Diferença', belowMinimum: 'Abaixo do mínimo', stores: 'Lojas', label: 'Situação', market: 'No mercado', why: 'Por quê', data: 'Base', monthlyImpact: 'Efeito em 30 dias', priority: 'Prioridade', confidence: 'Confiança' };
  function cell(k, v) {
    if (v == null) return '—'; if (Array.isArray(v)) return esc(v.slice(0, 6).join(', ')); if (typeof v === 'boolean') return v ? 'sim' : 'não'; if (typeof v === 'object') return '…';
    if (/confidence$|priority$/i.test(k)) return ({ high: 'alta', medium: 'média', low: 'baixa', none: 'sem base' })[v] || esc(v);
    if (typeof v !== 'number') return /^\d{4}-\d\d-\d\d/.test(v) ? day(v) : esc(v);
    return /pct$|^margin|^wanted$/i.test(k) ? pct(v) : /^(orders|products|sold|stores|lift|need|quantity|up|down|same|days|total|counted|sold30|belowMinimum)$/i.test(k) ? nf(v) : brl(v);
  }
  async function answer(id) {
    const q = I.index?.find(x => x.id === id); pop(q?.question || 'Resposta', '<p class="mut">Calculando…</p>');
    try {
      const a = (await api('/answers?id=' + encodeURIComponent(id)))[0], keys = [...new Set(a.items.flatMap(i => Object.keys(i)))].filter(k => FIELD[k]).slice(0, 8), words = k => a.items.some(i => (Array.isArray(i[k]) ? i[k].join(', ') : typeof i[k] === 'string' && !/confidence$|priority$/i.test(k) ? i[k] : '').length > 12);
      const stat = { ok: ['Respondida', G], answered: ['Respondida', G], partial: ['Resposta parcial', Y], insufficient: ['Faltam dados', Z], denied: ['Sem acesso', Z], forbidden: ['Sem acesso', Z] }[a.status] || [a.status, Z];
      pop(a.question, `<div class="iq-row">${chip(stat[0], stat[1])}${conf(a.confidence)}<span class="mut">${esc(a.period || '')}</span></div><p>${esc(a.criteria)}</p>${a.coverage ? `<p class="mut">Cobertura: ${a.coverage.covered} de ${a.coverage.total} (${pct(a.coverage.pct)}).</p>` : ''}
        ${a.items.length ? `<div class="iq-tw"><table class="iq-t prod"><thead><tr>${keys.map(k => `<th scope="col" class="${words(k) ? 'tx' : ''}">${id === 'melhor_estrategia' && k === 'name' ? 'Cenário' : FIELD[k]}</th>`).join('')}</tr></thead><tbody>${a.items.slice(0, 30).map(i => `<tr>${keys.map((k, n) => n ? `<td class="${words(k) ? 'tx' : ''}">${cell(k, i[k])}</td>` : `<th scope="row">${cell(k, i[k])}</th>`).join('')}</tr>`).join('')}</tbody></table></div>` : '<p>Nada para mostrar agora.</p>'}
        ${a.missing?.length ? `<p class="mut">Falta para responder melhor: ${a.missing.map(esc).join(', ')}.</p>` : ''}<p class="mut">Origem: ${esc(a.source)}.</p>`, btn('Outras perguntas', 'FruviIntel.questions()', 'lg-btn-glass') + btn('Fechar', 'FruviIntel.close()', 'lg-btn-primary'));
    } catch (e) { popError(e); }
  }
  async function settings() {
    pop('Faixas e limites', '<p class="mut">Carregando…</p>', '', 1);
    try { const s = await api('/settings'); I.modal = { s }; const b = s.bands, c = (s.abcCuts || '80,95').split(',');
      const f = (id, l, v) => `<label class="iq-f">${l}<input id="${id}" class="fk-in" inputmode="decimal" value="${esc(String(v ?? '').replace('.', ','))}"></label>`;
      pop('Faixas e limites', `<div class="fk-sec"><div class="fk-title">Posição no mercado</div><div class="fk-help">Em % do preço do meio. Negativo = Fruvi mais barata.</div><div class="iq-form" style="margin-top:12px">${f('iqB0', 'Muito abaixo até', b[0])}${f('iqB1', 'Competitivo até', b[1])}${f('iqB2', 'Alinhado até', b[2])}${f('iqB3', 'Acima até', b[3])}${f('iqMs', 'Mínimo de lojas', s.marketMinStores ?? 2)}</div></div>
        <div class="fk-sec"><div class="fk-title">Curva ABC</div><div class="iq-form" style="margin-top:12px">${f('iqC0', 'Classe A até %', c[0])}${f('iqC1', 'Classe B até %', c[1])}${f('iqMo', 'Mínimo de pedidos', s.analyticsMinOrders ?? 100)}</div></div>`, btn('Voltar', 'FruviIntel.close()', 'lg-btn-glass') + btn('Guardar', 'FruviIntel.saveSettings()', 'lg-btn-primary'), 1); } catch (e) { popError(e); }
  }
  async function saveSettings() {
    const v = id => num(document.getElementById(id).value), j = (...a) => a.map(v).join(',');
    try { await api('/settings', 'PATCH', { version: I.modal.s.version, marketBands: j('iqB0', 'iqB1', 'iqB2', 'iqB3'), marketMinStores: v('iqMs'), abcCuts: j('iqC0', 'iqC1'), analyticsMinOrders: v('iqMo') }); I.d = {}; close(1); } catch (e) { popError(e); }
  }

  /* ---------- aparência ---------- */
  const CSS = `
  .iq{display:grid;grid-template-columns:minmax(0,1fr);gap:14px;color:#d4d4d8;font-size:13px}.iq b{color:#fff;font-weight:600}.iq small{display:block;font-size:11.5px;color:#a1a1aa;line-height:1.4;font-weight:400}.iq .mut{color:#a1a1aa;font-size:12.5px;line-height:1.5}.iq p{line-height:1.5;margin:0}
  .iq ul{margin:8px 0 0;padding-left:17px;display:grid;gap:5px;list-style:disc;color:#b8b8c0;font-size:12.5px;line-height:1.45}.iq summary{cursor:pointer;list-style:none}.iq summary:not(.lg-btn-glass){font-size:12.5px;color:#b8b8c0;border-radius:8px}.iq summary::-webkit-details-marker{display:none}.iq details:not(.iq-cols)>summary::after{content:'';display:inline-block;width:6px;height:6px;margin:0 0 3px 9px;border:solid currentColor;border-width:0 1.8px 1.8px 0;transform:rotate(45deg)}.iq details[open]:not(.iq-cols)>summary::after{transform:rotate(225deg);margin-bottom:-1px}
  .iq :is(button,summary,a,input):focus-visible{outline:2px solid #ee8a85;outline-offset:2px}
  .iq-sr{position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%)}
  .iq-card{border:1.5px solid rgba(255,255,255,.11);border-radius:22px;background:linear-gradient(165deg,rgba(255,255,255,.055),rgba(255,255,255,.02));box-shadow:inset 0 1px 0 rgba(255,255,255,.07)}.iq-pad{padding:16px 18px}
  .iq-row{display:flex;flex-wrap:wrap;align-items:center;gap:7px}.iq-row.nowrap{flex-wrap:nowrap}.iq-find{flex:1;min-width:0;display:block;position:relative}.iq-find .fk-in{height:38px;border-radius:99px}
  .iq-bar .iq-find{flex:1 1 180px}.iq-kind{width:270px;max-width:100%}.iq-kind .fk-selbtn{height:38px!important;border-radius:99px!important}
  .iq-date{width:150px;height:34px}
  .iq-chip{display:inline-flex;align-items:center;height:22px;padding:0 9px;border-radius:99px;font-size:11px;font-weight:600;white-space:nowrap;color:var(--c);background:color-mix(in srgb,var(--c) 15%,transparent)}
  .iq-conf{display:inline-flex;align-items:center;gap:3px;font-size:11.5px;color:#a1a1aa;white-space:nowrap}.iq-conf i{width:5px;height:11px;border-radius:3px;background:var(--c)}.iq-conf i.off{background:rgba(255,255,255,.16)}.iq-conf i:last-of-type{margin-right:4px}
  .iq-kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(118px,1fr));gap:10px}.iq-kpi{text-align:left;display:flex;flex-direction:column;justify-content:flex-start;padding:13px 15px;border-radius:18px;border:1.5px solid rgba(255,255,255,.1);background:rgba(255,255,255,.03)}.iq-kpi b{display:block;font-size:20px;line-height:1.15;letter-spacing:-.02em;font-variant-numeric:tabular-nums}.iq-kpi span{display:block;font-size:11.5px;color:#a1a1aa;margin-top:5px;line-height:1.35}button.iq-kpi{cursor:pointer}button.iq-kpi:hover{border-color:rgba(255,255,255,.26)}.iq-kpi.on{border-color:rgba(255,255,255,.55);background:rgba(255,255,255,.08)}
  .iq-ph{width:38px;height:38px;border-radius:11px;object-fit:cover;background:rgba(255,255,255,.06);flex:none;display:block}
  .iq-empty{padding:40px 20px;text-align:center;display:grid;gap:8px;justify-items:center}.iq-empty p{max-width:430px;color:#a1a1aa}.iq-empty b{font-size:15px}
  .iq-msg{padding:10px 16px;border-radius:15px;font-size:12.5px;line-height:1.45;background:rgba(255,255,255,.05);border:1.5px solid rgba(255,255,255,.09);color:#d4d4d8}.iq-msg.bad{color:#f0b3b0;border-color:rgba(238,138,133,.35)}
  .iq-cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,340px),1fr));gap:12px}.iq-op{padding:15px 17px;display:flex;flex-direction:column;gap:11px;min-width:0}.iq-op header{display:flex;align-items:center;gap:10px}.iq-op header>div{flex:1;min-width:0}.iq-op header b{font-size:14px;display:block}.iq-op footer{margin-top:auto;display:flex;flex-wrap:wrap;gap:9px;align-items:center;justify-content:space-between}
  .iq-duo{display:grid;grid-template-columns:repeat(auto-fit,minmax(84px,1fr));gap:8px;padding:10px 13px;border-radius:15px;background:rgba(0,0,0,.24)}.iq-duo span{font-size:11px;color:#a1a1aa;display:block}.iq-duo b{font-size:15px;font-variant-numeric:tabular-nums}
  .iq-tag{padding:3px 10px;border-radius:99px;font-size:11.5px;border:1.5px solid rgba(255,255,255,.16);color:#d4d4d8}
  .iq-list{overflow:hidden}.iq-list>*+*{border-top:1.5px solid rgba(255,255,255,.065)}
  .iq-item.on{background:rgba(255,255,255,.025)}
  .iq-mrow{display:grid;grid-template-columns:minmax(180px,1fr) minmax(0,3.4fr);gap:14px;width:100%;text-align:left;align-items:center;padding:12px 17px;cursor:pointer}.iq-mrow:hover{background:rgba(255,255,255,.03)}.iq-mrow .who{display:flex;gap:11px;align-items:center;min-width:0}.iq-mrow .who b{display:block;margin-bottom:4px;font-size:13.5px}
  .iq-mrow .cells{display:grid;grid-template-columns:repeat(var(--n),minmax(0,1fr));gap:12px;align-items:start;font-variant-numeric:tabular-nums}.iq-mrow em{font-style:normal;display:block;font-size:11px;color:#8f8f99;margin-bottom:2px}.iq-mrow .iq-conf{white-space:normal}
  .iq-ruler{position:relative;height:18px;min-width:80px}.iq-ruler::before{content:'';position:absolute;inset:8px 0;border-radius:9px;background:rgba(255,255,255,.08)}.iq-ruler i{position:absolute}.iq-ruler .band{top:7px;bottom:7px;border-radius:9px;background:rgba(255,255,255,.34)}.iq-ruler .mid{width:2px;top:3px;bottom:3px;background:#fff;margin-left:-1px}.iq-ruler .us{width:12px;height:12px;top:3px;margin-left:-6px;border-radius:50%;background:#DE231C;border:2px solid #fff}
  .iq-more{padding:4px 17px 17px;display:grid;gap:11px}
  .iq-line{display:flex;align-items:center;gap:11px;padding:10px 0;border-top:1.5px solid rgba(255,255,255,.065);width:100%;text-align:left}.iq-list>.iq-line{padding:11px 17px}.iq-line .grow{flex:1;min-width:0}.iq-line>b{white-space:nowrap}.iq-lb{cursor:pointer}.iq-lb:hover{background:rgba(255,255,255,.03)}
  .iq-g{width:26px;height:26px;border-radius:50%;display:grid;place-items:center;font-size:12px;font-weight:700;color:var(--c);border:2px solid var(--c);flex:none}
  .iq-cols{position:relative}.iq-cols>div{position:absolute;right:0;z-index:20;margin-top:8px;width:230px;padding:15px;display:grid;gap:10px}.iq-cols label{display:flex;gap:10px;align-items:center;font-size:12.5px;cursor:pointer}
  .iq-sup{padding:14px 18px}.iq-sup summary b{font-size:13.5px}.iq-sup summary small{display:inline;margin-left:8px}
  .iq-form{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,150px),1fr));gap:12px;align-items:end}.iq-f{display:block;font-size:12px;color:#a1a1aa;min-width:0}.iq-f>:is(input,.fk-sel,select,button){margin-top:6px}.iq-wide{width:100%;height:42px;justify-content:center}
  .iq-scs{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,235px),1fr));gap:12px}.iq-sc{display:grid;gap:12px;align-content:start}.iq-ex{display:grid;gap:11px;margin-top:12px}.iq-ck{display:flex;align-items:center;gap:10px;font-size:12.5px;cursor:pointer}
  .iq-tw{overflow:auto hidden;scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.2) transparent;min-width:0}.iq-t{width:100%;border-collapse:collapse;font-size:12.5px;font-variant-numeric:tabular-nums}.iq-t caption{text-align:left;padding:13px 17px 4px;font-size:12px;color:#a1a1aa}.iq-t :is(th,td){padding:10px 14px;text-align:right;white-space:nowrap;font-weight:400;vertical-align:middle}.iq-t :is(th,td):first-child{text-align:left;padding-left:17px;white-space:normal;min-width:120px}.iq-t .tx{text-align:left;white-space:normal;min-width:130px;line-height:1.4}.iq-t thead th{color:#a1a1aa;font-size:11.5px;vertical-align:bottom;white-space:normal}.iq-t tbody tr{border-top:1.5px solid rgba(255,255,255,.065)}.iq-t tbody th{color:#fff}.iq-t .on{background:rgba(255,255,255,.055)}.iq-t thead button{cursor:pointer;color:#fff;font-weight:600;text-align:right;min-height:32px}.iq-t thead button:hover{text-decoration:underline}
  .iq-h{font-size:15px;font-weight:600;color:#fff;margin-top:8px}
  .iq-abc{display:grid;grid-template-columns:26px minmax(120px,190px) minmax(60px,1fr) 108px 150px;gap:13px;align-items:center;width:100%;padding:9px 17px;text-align:left;cursor:pointer;font-variant-numeric:tabular-nums}.iq-abc:hover{background:rgba(255,255,255,.035)}.iq-abc .n{color:#fff;font-weight:500}.iq-abc .bar{height:9px;border-radius:9px;background:rgba(255,255,255,.05)}.iq-abc .bar i{display:block;height:100%;border-radius:9px;opacity:.85}.iq-abc>b,.iq-abc>small{text-align:right}
  .iq-mx{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,380px),1fr));gap:12px}.iq-mx h3{display:flex;justify-content:space-between;gap:10px;font-size:14px;font-weight:600;color:#fff}.iq-mx h3 span{color:var(--c)}.iq-mx p{display:flex;flex-wrap:wrap;gap:6px;margin-top:11px}.iq-mx p button{font-size:12px;padding:5px 11px;border-radius:99px;background:rgba(255,255,255,.06);color:#e4e4e7;cursor:pointer}.iq-mx p button:hover{background:rgba(255,255,255,.13)}.iq-mx p .m{color:#a1a1aa}
  .iq-pop{width:760px;max-width:100%;max-height:92dvh;display:flex!important;flex-direction:column;gap:0!important;overflow:hidden;position:relative}.iq-pop.sm{width:520px}.iq-pop>header{display:flex;align-items:center;justify-content:space-between;gap:14px;padding:18px 24px;border-bottom:1.5px solid rgba(255,255,255,.08)}.iq-pop h3{font-size:17px;font-weight:600;color:#fff;letter-spacing:-.015em}.iq-pop h4{font-size:14px;font-weight:600;color:#fff;margin-top:6px}.iq-pop h4 em{font-style:normal;font-weight:500;font-size:11px;color:#a1a1aa;border:1.5px solid rgba(255,255,255,.15);border-radius:99px;padding:2px 9px;margin-left:7px}
  .iq-pop>main{grid-auto-rows:max-content;flex:1;min-height:0;overflow:hidden auto;padding:20px 24px;display:grid;grid-template-columns:minmax(0,1fr);gap:14px;align-content:start;scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.2) transparent}.iq-pop>footer{padding:15px 24px;border-top:1.5px solid rgba(255,255,255,.08);display:flex;flex-wrap:wrap;gap:9px;justify-content:flex-end}.iq-x{width:36px;height:36px;border-radius:50%;background:rgba(255,255,255,.08);cursor:pointer;flex:none;display:grid;place-items:center}.iq-x:hover{background:rgba(255,255,255,.16)}
  .iq-opts{display:grid;grid-template-columns:1fr 1fr;gap:9px}.iq-opts button{padding:12px 14px;border-radius:16px;border:1.5px solid rgba(255,255,255,.13);text-align:left;cursor:pointer}.iq-opts button:hover{border-color:rgba(255,255,255,.3)}.iq-opts [aria-checked=true]{border-color:#ee6b66;background:rgba(222,35,28,.1)}
  .iq-qs{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,290px),1fr));gap:8px}.iq-qs button{padding:12px 15px;border-radius:15px;text-align:left;border:1.5px solid rgba(255,255,255,.1);background:rgba(255,255,255,.03);color:#e4e4e7;cursor:pointer;line-height:1.35}.iq-qs button:hover{border-color:rgba(255,255,255,.3)}
  .iq-dl{display:grid;gap:0}.iq-dl>div{display:grid;grid-template-columns:150px minmax(0,1fr);gap:16px;padding:12px 0;border-top:1.5px solid rgba(255,255,255,.065)}.iq-dl>div:first-child{border:0;padding-top:0}.iq-dl dt{color:#fff;font-weight:600}.iq-dl dd{line-height:1.5}.iq-dl small{margin-top:3px}
  .iq-picks{display:grid;grid-template-columns:repeat(auto-fill,minmax(200px,1fr));gap:4px 12px}.iq-picks label{display:flex;gap:10px;align-items:center;padding:5px 0;cursor:pointer}
  .iq-try{font-size:13px;line-height:1.5;min-height:42px;display:flex;align-items:center;flex-wrap:wrap;gap:4px;grid-column:span 2}.iq-svg{width:100%;height:auto;border-radius:15px;background:rgba(0,0,0,.24)}.iq-svg text{fill:#a1a1aa;font-size:12px}
  @container (max-width:860px){.iq-mrow{grid-template-columns:minmax(0,1fr)}.iq-mrow .cells{grid-template-columns:repeat(auto-fit,minmax(104px,1fr));gap:11px}.iq-mrow [data-k=ruler]{grid-column:1/-1}.iq-abc{grid-template-columns:26px minmax(0,1fr) auto;gap:5px 11px}.iq-abc .bar{grid-column:2/-1;grid-row:2}.iq-abc>small{grid-column:2/-1;text-align:left}}
  @media (max-width:640px){.iq-side{flex-wrap:nowrap;overflow:auto hidden;scrollbar-width:none;margin:0 -18px;padding:2px 18px;max-width:calc(100% + 36px)}.iq-side>*{flex:none}.iq-pop>header,.iq-pop>main,.iq-pop>footer{padding-left:18px;padding-right:18px}.iq-pop>footer>*{flex:1;justify-content:center;min-height:42px}.iq-opts{grid-template-columns:1fr}.iq-dl>div{grid-template-columns:1fr;gap:3px}.iq .lg-btn-sm,.iq summary{min-height:34px}.iq-try{grid-column:auto}.iq-line{flex-wrap:wrap}.iq-op footer>.iq-row{width:100%}.iq-op footer>.iq-row>*{flex:1 1 auto;justify-content:center;padding-inline:10px}}`;
  const style = document.createElement('style'); style.id = 'iqCss'; style.textContent = CSS; document.head.appendChild(style);

  const VIEWS = { radar, comparacao: market, compra: buying, simulador: simulator, abc, sacola: basket };
  const foot = v => v === 'radar' || v === 'abc' ? '<p class="mut">* Supõe que a venda continue igual à dos últimos 30 dias. Não é previsão.</p>' : '';
  const set = (k, v) => { I[k] = v; I.more = {}; redraw(); };
  window.FruviIntel = {
    html: v => `<div class="iq">${VIEWS[v]()}${foot(v)}</div>`,
    decide, saveDecision, run, choose, orders, product, glossary, questions, answer, settings, saveSettings, close, try: tryPrice,
    reload(k) { delete I.err[k]; delete I.d[k]; redraw(); },
    async reopen(id) { const x = I.d.radar.data.decided.find(z => z.id === id); try { await api('/radar/decide', 'POST', { key: x.key, fingerprint: x.fingerprint, action: 'reopen', reason: '' }); need('radar', '/radar?all=true', true); } catch (e) { pop('Não deu para reabrir', msg(e.message, 1), '', 1); } },
    act(a) { I.modal.action = a; root().querySelectorAll('[data-a]').forEach(b => b.setAttribute('aria-checked', b.dataset.a === a)); document.getElementById('iqDias').style.display = a === 'postpone' ? '' : 'none'; },
    search(q) { I.q = q; I.more = {}; clearTimeout(I.t); I.t = setTimeout(() => { redraw(); const el = document.getElementById('iqBusca'); if (el) { el.focus(); el.setSelectionRange(q.length, q.length); } }, 220); },
    setFilter(k, v) { I.filter[k] = v; I.more = {}; redraw(); }, setRange: r => { if (r === 'custom' && !I.to) { const d = new Date(); I.to = d.toISOString().slice(0, 10); d.setDate(d.getDate() - 44); I.from = d.toISOString().slice(0, 10); } set('range', r); }, setDate: (k, v) => set(k, v),
    setCriterion: c => { I.cls = 'all'; set('criterion', c); }, setCls: c => set('cls', c), setCell: c => { I.cell = c; redraw(); },
    toggle(k) { I.open[k] = !I.open[k]; redraw(); }, more(k) { I.more[k] = size(k) + 40; redraw(); },
    colsOpen(o) { I.colsOpen = o; }, col(k, on) { const s = new Set(cols().map(c => c[0])); on ? s.add(k) : s.delete(k); mcols = [...s]; try { localStorage.setItem('fruvi_iq_cols', JSON.stringify(mcols)); } catch {} I.colsOpen = true; redraw(); },
    sc(i, k, v, draw) { I.sim.sc[i][k] = v; if (draw) redraw(); }, extra(i, o) { if (o) I.sim.extra = i; else if (I.sim.extra === i) I.sim.extra = null; },
    scope(k, v, quiet) { I.sim[k] = v; if (k === 'kind') I.sim.value = ''; if (!quiet) redraw(); }, resetSim() { Object.assign(I.sim, { sc: null, result: null, err: '', kind: 'all', value: '', ids: new Set(), now: 0 }); redraw(); },
    pickSc(i) { I.sim.now = i; redraw(); }, showRows(v) { I.sim.show = v; I.more.sim = 40; redraw(); },
    pick(id, on) { on ? I.sim.ids.add(id) : I.sim.ids.delete(id); }, clearPicks() { I.sim.ids.clear(); root().querySelectorAll('.iq-picks input').forEach(i => { i.checked = false; }); }, pickFind(q) { root().querySelectorAll('.iq-picks label').forEach(l => { l.style.display = l.dataset.n.includes(plain(q)) ? '' : 'none'; }); },
    openProduct(id) { close(); FruviPrecos.openProduct(id); }, buy(id) { I.q = nameOf(id); I.open['b' + id] = true; I.filter.buying = 'all'; FruviPrecos.setTab('compra'); },
    research(id) { close(); FruviPrecos.newResearch(id); }, box() { close(); if (typeof setOsTab === 'function') setOsTab('inbox'); else { state.osTab = 'inbox'; renderDashboard(); } },
    order(id) { close(); if (typeof osOpenOrderDrawer === 'function') osOpenOrderDrawer(id); else if (typeof openOsOrder === 'function') openOsOrder(id); }
  };
})();
