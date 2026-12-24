/* Fruvi OS · Vitrines da loja e calendário de entrega.
   Carregado só pelo painel. As contas e as regras ficam no servidor: aqui só mostra e envia. */
(function () {
  const L = { shop: null, cal: null, denied: {}, error: {}, loading: {}, at: {}, d: null, rule: null, modal: null, busy: false };
  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const btn = (label, call, cls = 'lg-btn-glass lg-btn-sm', extra = '') => `<button type="button" class="${cls}" onclick="${call}" ${extra}>${esc(label)}</button>`;
  const field = (label, html) => `<label class="block min-w-0"><span class="text-[12px] text-zinc-400 block mb-1.5">${esc(label)}</span>${html}</label>`;
  const select = (call, options, value, label) => `<select class="fk-in" aria-label="${esc(label)}" onchange="${call}">${options.map(([v, l]) => `<option value="${v}" ${String(value) === String(v) ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const plural = (n, one, many) => `${Number(n).toLocaleString('pt-BR')} ${n === 1 ? one : many}`;
  const chip = (text, color) => `<span class="inline-flex items-center h-[22px] px-2.5 rounded-full text-[11px] font-semibold whitespace-nowrap" style="background:${color}22;color:${color}">${esc(text)}</span>`;
  const OK = '#A1CC29', WARN = '#FBBE24', OFF = '#A1A1AA';
  const WEEK = ['domingo', 'segunda', 'terça', 'quarta', 'quinta', 'sexta', 'sábado'], WK = ['Dom', 'Seg', 'Ter', 'Qua', 'Qui', 'Sex', 'Sáb'];
  const at = iso => new Date(iso + 'T12:00'), br = iso => `${iso.slice(8, 10)}/${iso.slice(5, 7)}`;
  const longDay = iso => `${WEEK[at(iso).getDay()]}, ${br(iso)}`;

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
  const redraw = () => { if (state.osTab === 'vitrines' || (state.osTab === 'orders' && state.osOrdersSubTab === 'calendario')) renderDashboard(); };
  function load(key, path, force) {
    if (L.loading[key] || L.denied[key] || (!force && L[key] && Date.now() - L.at[key] < 30000)) return;
    L.loading[key] = true;
    api(path).then(d => { L[key] = d; L.error[key] = ''; if (key === 'shop' && !L.dirty) L.d = null; })
      .catch(e => { if (e.status === 403) L.denied[key] = true; else L.error[key] = e.message; })
      .finally(() => { L.loading[key] = false; L.at[key] = Date.now(); redraw(); });
  }
  const wait = key => `<div class="os-glass rounded-[22px] p-8 text-center text-[13px] text-zinc-400">${L.denied[key] ? 'Seu acesso não inclui esta parte.' : L.error[key] ? esc(L.error[key]) : 'Carregando…'}</div>`;

  /* ---------- pop-up central ---------- */
  function root() { let el = document.getElementById('fcModal'); if (!el) { el = document.createElement('div'); el.id = 'fcModal'; document.body.appendChild(el); } return el; }
  function close() { if (!L.modal) return; L.modal = null; root().innerHTML = ''; }
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && L.modal && !document.querySelector('.fk-menu')) close(); });
  function pop(title, main, foot, small) {
    style();
    const keep = root().querySelector('.lj-pop > main')?.scrollTop || 0;
    root().innerHTML = `<div class="fixed inset-0 z-[90] flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-label="${esc(title)}">
      <div class="absolute inset-0 bg-black/75 backdrop-blur-md" onclick="FruviLoja.close()"></div>
      <div class="os-glass fk-pop lj-pop ${small ? 'sm' : ''}"><header><h3>${esc(title)}</h3><button type="button" class="lj-x" aria-label="Fechar" onclick="FruviLoja.close()"><svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg></button></header>
      <main>${main}</main><footer>${foot}</footer></div></div>`;
    root().querySelector('.lj-pop > main').scrollTop = keep;
  }
  const popError = text => { const m = root().querySelector('main'); if (!m) return showOsToast(text); m.querySelector('.lj-bad')?.remove(); m.insertAdjacentHTML('afterbegin', `<div class="lj-bad" role="alert">${esc(text)}</div>`); m.scrollTop = 0; };
  function style() {
    if (document.getElementById('ljCss')) return;
    const s = document.createElement('style'); s.id = 'ljCss';
    s.textContent = `
    .lj-pop{width:640px;max-width:100%;max-height:92dvh;display:flex;flex-direction:column;overflow:hidden;color:#d4d4d8;position:relative}.lj-pop.sm{width:480px}
    .lj-pop h3{font-size:17px;font-weight:600;color:#fff;letter-spacing:-.015em}
    .lj-pop>header{display:flex;align-items:center;justify-content:space-between;gap:14px;padding:18px 24px;border-bottom:1.5px solid rgba(255,255,255,.08)}
    .lj-pop>main{flex:1;min-height:0;overflow:hidden auto;padding:20px 24px;display:grid;gap:15px;align-content:start;scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.2) transparent}
    .lj-pop>footer{padding:15px 24px;border-top:1.5px solid rgba(255,255,255,.08);display:flex;flex-wrap:wrap;gap:9px;justify-content:flex-end}
    .lj-pop>footer button{min-height:40px;padding-left:18px;padding-right:18px}
    .lj-x{width:36px;height:36px;border-radius:50%;background:rgba(255,255,255,.08);cursor:pointer;flex:none;display:grid;place-items:center;color:#d4d4d8}.lj-x:hover{background:rgba(255,255,255,.16)}
    .lj-bad{padding:12px 15px;border-radius:16px;border:1.5px solid rgba(251,190,36,.4);background:rgba(251,190,36,.09);color:#fcd34d;font-size:13px}
    .lj-row{display:flex;align-items:center;gap:11px;min-height:52px;padding:7px 10px;border-radius:16px}.lj-row:nth-child(odd){background:rgba(255,255,255,.028)}
    .lj-row img,.lj-noimg{width:38px;height:38px;border-radius:12px;object-fit:cover;flex:none;background:rgba(255,255,255,.06)}
    .lj-row b{display:block;font-size:13px;font-weight:600;color:#fff;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.lj-row small{font-size:11.5px;color:#a1a1aa}
    .lj-ic{width:32px;height:32px;border-radius:50%;display:grid;place-items:center;flex:none;background:rgba(255,255,255,.07);color:#d4d4d8;cursor:pointer}.lj-ic:hover{background:rgba(255,255,255,.15)}.lj-ic:disabled{opacity:.25;cursor:default}
    .lj-days{display:grid;grid-template-columns:repeat(7,minmax(0,1fr));gap:6px}.lj-day em i{font-style:normal}.lj-days>i{font-style:normal;font-size:11px;font-weight:600;color:#8b8b94;text-align:center;padding-bottom:3px}
    .lj-day{min-height:78px;padding:9px 10px;border-radius:16px;border:1.5px solid rgba(255,255,255,.1);background:rgba(255,255,255,.035);text-align:left;cursor:pointer;display:flex;flex-direction:column;gap:3px;min-width:0;color:#fff;transition:border-color .16s}
    .lj-day:hover{border-color:rgba(255,255,255,.32)}.lj-day.off{background:transparent;border-style:dashed;color:#71717a}.lj-day.sp{border-color:rgba(251,190,36,.55)}.lj-day.now{border-color:rgba(222,73,68,.8)}
    .lj-day b{font-size:15px;font-weight:600;line-height:1.15}.lj-day span{font-size:11px;line-height:1.25;color:#a1a1aa;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.lj-day em{font-style:normal;font-size:11px;font-weight:600;color:${OK};margin-top:auto;white-space:nowrap}
    .lj-wk{display:flex;flex-wrap:wrap;gap:7px}.lj-wk button{height:40px;min-width:50px;padding:0 12px;border-radius:14px;border:1.5px solid rgba(255,255,255,.14);background:rgba(255,255,255,.04);color:#a1a1aa;font-size:13px;font-weight:600;cursor:pointer}.lj-wk button[aria-pressed=true]{background:rgba(222,35,28,.2);border-color:rgba(222,73,68,.75);color:#fff}
    .lj-opt{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:8px}.lj-opt button{min-height:46px;padding:8px;border-radius:16px;border:1.5px solid rgba(255,255,255,.14);background:rgba(255,255,255,.04);color:#d4d4d8;font-size:13px;font-weight:600;cursor:pointer}.lj-opt button[aria-pressed=true]{background:rgba(222,35,28,.2);border-color:rgba(222,73,68,.75);color:#fff}
    .lj-slot{display:grid;grid-template-columns:auto minmax(0,1fr) 92px;gap:12px;align-items:center;padding:9px 12px;border-radius:16px;background:rgba(255,255,255,.03)}
    @media(max-width:640px){.lj-pop>header,.lj-pop>main,.lj-pop>footer{padding-left:18px;padding-right:18px}.lj-pop>footer>*{flex:1;justify-content:center;min-height:42px}
      .lj-days{gap:4px}.lj-day{min-height:62px;padding:7px 5px;border-radius:12px;align-items:center;text-align:center}.lj-day b{font-size:14px}.lj-slot{grid-template-columns:auto minmax(0,1fr) 72px;gap:9px;padding:9px 10px}.lj-slot .fk-in{padding:0 4px 0 11px!important;appearance:textfield;-moz-appearance:textfield}.lj-slot .fk-in::-webkit-inner-spin-button{display:none}.lj-opt{gap:6px}.lj-opt button{padding:6px 3px;font-size:12px}.lj-day{align-items:center}.lj-day span{display:none}.lj-day em{font-size:12px}.lj-day em i{display:none}}.lj-leg{display:none;font-size:12px;color:#a1a1aa;margin-top:10px}@media(max-width:640px){.lj-leg{display:block}}`;
    document.head.appendChild(s);
  }

  /* ---------- vitrines ---------- */
  const RANKS = [['orders', 'Em quantos pedidos apareceu'], ['kg', 'Peso (só o que vende a quilo)'], ['units', 'Quantidade (só unidade e embalagem)']];
  const draft = () => L.d || (L.d = JSON.parse(JSON.stringify(L.shop.settings)));
  const touch = () => { L.dirty = true; redraw(); };
  const prod = id => L.shop.products.find(p => p.id === id);
  const photo = p => { const src = p && (state.products.find(x => x.id === p.id)?.img); return src ? `<img src="${esc(src)}" alt="" loading="lazy">` : '<span class="lj-noimg"></span>'; };
  const up = '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M6 15l6-6 6 6"/></svg>';
  const down = '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M6 9l6 6 6-6"/></svg>';
  const cross = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg>';
  const picks = (key, title, help) => {
    const ids = draft()[key];
    return `<section class="os-glass rounded-[22px] p-5"><div class="flex flex-wrap items-start justify-between gap-3 mb-3"><div class="flex-1 min-w-[150px]"><div class="text-[15px] font-semibold text-white">${title}</div><div class="text-[12px] text-zinc-400 mt-0.5">${help}</div></div>${btn('Escolher produtos', `FruviLoja.pick('${key}')`)}</div>
      ${ids.length ? ids.map((id, i) => { const p = prod(id); return `<div class="lj-row">${photo(p)}<div class="min-w-0 flex-1"><b>${esc(p?.name || id)}</b><small>${!p ? 'Não existe mais no catálogo' : p.active ? esc(p.unit) : 'Fora da loja agora: não aparece'}</small></div>
        <button type="button" class="lj-ic" aria-label="Subir" ${i ? '' : 'disabled'} onclick="FruviLoja.move('${key}',${i},-1)">${up}</button><button type="button" class="lj-ic" aria-label="Descer" ${i < ids.length - 1 ? '' : 'disabled'} onclick="FruviLoja.move('${key}',${i},1)">${down}</button><button type="button" class="lj-ic" aria-label="Tirar" onclick="FruviLoja.drop('${key}',${i})">${cross}</button></div>`; }).join('')
        : '<div class="text-[12.5px] text-zinc-500 py-3">Nenhum produto escolhido: a fileira não aparece.</div>'}</section>`;
  };
  function shelves() {
    style(); load('shop', '/api/storefront');
    const head = `<div class="flex flex-wrap items-center justify-between gap-3"><h1 class="text-[22px] font-semibold tracking-[-0.02em] leading-tight text-white">Vitrines da loja</h1>${L.shop && L.dirty ? `<div class="flex gap-2">${btn('Desfazer', 'FruviLoja.undo()')}${btn(L.busy ? 'Salvando…' : 'Salvar vitrines', 'FruviLoja.saveShop()', 'lg-btn-primary')}</div>` : ''}</div>`;
    if (!L.shop) return `<div class="space-y-5 max-w-[1100px] mx-auto">${head}${wait('shop')}</div>`;
    const d = draft(), b = L.shop.best, auto = d.bestMode === 'auto', real = auto && b.real;
    const offers = L.shop.offers.filter(o => o.active).flatMap(o => o.products.filter(p => p.works).map(p => ({ ...p, o })));
    return `<div class="space-y-5 anim-enter max-w-[1100px] mx-auto pb-8">${head}
      <section class="os-glass rounded-[22px] p-5 space-y-4">
        <div class="flex flex-wrap items-center justify-between gap-3"><div class="flex flex-wrap items-center gap-2"><span class="text-[15px] font-semibold text-white">Mais vendidos</span>${chip(real ? 'Pelas vendas' : 'Mostrando a Seleção da Fruvi', real ? OK : WARN)}</div>
          <div class="lg-seg">${[['auto', 'Pelas vendas'], ['editorial', 'Escolha da equipe']].map(([k, l]) => `<button type="button" onclick="FruviLoja.set('bestMode','${k}')" class="lg-seg-btn ${d.bestMode === k ? 'active-red' : ''}">${l}</button>`).join('')}</div></div>
        ${auto ? `<div class="text-[13px] text-zinc-300">${b.real ? `${plural(b.orders, 'pedido', 'pedidos')} em ${L.shop.settings.bestDays} dias.` : `${plural(b.orders, 'pedido', 'pedidos')} em ${L.shop.settings.bestDays} dias. Com ${L.shop.settings.bestMinOrders} a loja passa a mostrar os mais vendidos de verdade; até lá mostra a Seleção da Fruvi.`}</div>
        <div class="grid grid-cols-1 @2xl:grid-cols-4 gap-3">
          ${field('Período', select("FruviLoja.set('bestDays', Number(this.value))", [7, 15, 30, 60, 90, 180].map(n => [n, `Últimos ${n} dias`]), d.bestDays, 'Período'))}
          ${field('Ordenar por', select("FruviLoja.set('bestRank', this.value)", RANKS, d.bestRank, 'Ordenar por'))}
          ${field('Mínimo de pedidos', `<input type="number" class="fk-in" min="5" max="1000" value="${d.bestMinOrders}" onchange="FruviLoja.set('bestMinOrders', Number(this.value))">`)}
          ${field('Quantos produtos mostrar', `<input type="number" class="fk-in" min="4" max="20" value="${d.bestLimit}" onchange="FruviLoja.set('bestLimit', Number(this.value))">`)}
        </div>
        ${b.rows.length ? `<div><div class="text-[12px] text-zinc-400 mb-1">Mais vendidos do período, sem cancelados e devolvidos</div>${b.rows.slice(0, 10).map((r, i) => `<div class="lj-row"><span class="w-5 text-center text-[13px] font-semibold text-zinc-400 tabular-nums">${i + 1}</span>${photo({ id: r.productId })}<div class="min-w-0 flex-1"><b>${esc(r.name)}</b><small>${plural(r.orders, 'pedido', 'pedidos')} · ${Number(r.quantity).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} ${esc(r.measure.toLowerCase())}</small></div>${r.inStore ? '' : chip('Fora da loja', OFF)}</div>`).join('')}</div>` : ''}` : ''}
      </section>
      <div class="grid grid-cols-1 @4xl:grid-cols-2 gap-5 items-start">
        ${picks('editorial', 'Seleção da Fruvi', auto ? 'Aparece enquanto não há pedidos suficientes.' : 'Aparece na loja com este nome.')}
        ${picks('premium', 'Linha premium', 'A ordem daqui é a ordem da loja.')}
      </div>
      <section class="os-glass rounded-[22px] p-5"><div class="flex flex-wrap items-start justify-between gap-3 mb-3"><div class="flex-1 min-w-[150px]"><div class="text-[15px] font-semibold text-white">Ofertas da semana</div><div class="text-[12px] text-zinc-400 mt-0.5">${offers.length ? 'Produtos com campanha valendo agora.' : 'Nenhuma campanha com desconto valendo: a faixa não aparece na loja.'}</div></div>${btn('Abrir campanhas', "setOsTab('campaigns')")}</div>
        ${offers.map(x => `<div class="lj-row">${photo(x)}<div class="min-w-0 flex-1"><b>${esc(x.name)}</b><small>${esc(x.o.title)}${x.o.firstOrderOnly ? ' · só primeira compra' : ''}</small></div>${chip(`até ${Number(x.o.discountPct).toLocaleString('pt-BR')}%`, OK)}</div>`).join('')}</section>
    </div>`;
  }
  function pick(key, q = '') {
    L.modal = { pick: key, q };
    const chosen = draft()[key], plain = v => v.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const list = L.shop.products.filter(p => !q || plain(p.name).includes(plain(q)));
    const rows = `<div id="ljPick">${list.map(p => `<label class="lj-row cursor-pointer">${photo(p)}<div class="min-w-0 flex-1"><b>${esc(p.name)}</b><small>${p.active ? esc(p.unit) : 'Fora da loja agora'}</small></div><input type="checkbox" aria-label="${esc(p.name)}" ${chosen.includes(p.id) ? 'checked' : ''} onchange="FruviLoja.toggle('${key}','${esc(p.id)}',this.checked)"></label>`).join('') || '<div class="fk-none">Nada encontrado.</div>'}</div>`;
    const old = document.getElementById('ljPick');
    if (old) { old.outerHTML = rows; return; }
    pop(key === 'premium' ? 'Linha premium' : 'Seleção da Fruvi', `<input class="fk-in" placeholder="Buscar produto…" aria-label="Buscar produto" oninput="FruviLoja.pick('${key}', this.value)">${rows}`, btn('Pronto', 'FruviLoja.close()', 'lg-btn-primary'));
  }
  async function saveShop() {
    if (L.busy) return;
    L.busy = true; redraw();
    const d = draft();
    try {
      await api('/api/storefront', 'PUT', { version: L.shop.settings.version, bestMode: d.bestMode, bestRank: d.bestRank, bestDays: d.bestDays, bestMinOrders: d.bestMinOrders, bestLimit: d.bestLimit, editorial: d.editorial, premium: d.premium });
      L.dirty = false; L.d = null; showOsToast('Vitrines salvas'); load('shop', '/api/storefront', true); window.FruviApi?.bootstrap?.();
    } catch (e) { showOsToast(e.message); if (e.status === 409) { L.dirty = false; load('shop', '/api/storefront', true); } }
    L.busy = false; redraw();
  }

  /* ---------- calendário ---------- */
  const BASE = '/api/delivery/calendar';
  const WHY = { closed_day: 'dia sem entrega', closed_slot: 'horário fechado', over_capacity: 'mais pedidos do que vagas' };
  // grava; se algum pedido combinado ficar de fora, mostra quais e só segue com o sim da pessoa
  async function send(path, method, body, done) {
    if (L.busy) return;
    L.busy = true;
    try {
      await api(path, method, body);
      L.modal = L.modal || {}; close(); L.rule = null; showOsToast(done);
      load('cal', BASE, true); window.FruviApi?.loadAvailability?.();
    } catch (e) {
      if (e.data?.needsConfirm) {
        L.modal = { retry: () => send(method === 'DELETE' || path.includes('/slots') ? path + (path.includes('?') ? '&' : '?') + 'confirm=true' : path, method, body ? { ...body, confirm: true } : undefined, done) };
        pop(e.message, `<div class="text-[13.5px] text-zinc-300">Os pedidos continuam valendo e nada muda neles. Combine com cada cliente antes de seguir.</div>${conflictRows(e.data.affected)}`,
          btn('Voltar sem mudar', 'FruviLoja.close()') + btn('Salvar e manter os pedidos', 'FruviLoja.retry()', 'lg-btn-primary'), 1);
      } else { if (L.modal) popError(e.message); else showOsToast(e.message); if (e.status === 409) load('cal', BASE, true); }
    } finally { L.busy = false; }
  }
  const conflictRows = list => list.map(c => `<div class="fk-sec" style="padding:13px 15px"><div class="text-[13px] font-semibold text-white">${longDay(c.date)} · ${esc(c.slot)}</div><div class="text-[12px] text-zinc-400 mb-1">${WHY[c.reason]}${c.reason === 'over_capacity' ? ` (${plural(c.capacity, 'vaga', 'vagas')})` : ''}</div>${c.orders.map(o => `<div class="text-[12.5px] text-zinc-200 py-0.5">${esc(o.id)} · ${esc(o.customer)}</div>`).join('')}</div>`).join('');

  function calendar() {
    style(); load('cal', BASE);
    if (!L.cal) return wait('cal');
    const K = L.cal, r = L.rule || (L.rule = { weekdays: [...K.calendar.weekdays], daysAhead: K.calendar.daysAhead, minLeadDays: K.calendar.minLeadDays, orderUntil: K.calendar.orderUntil });
    const changed = JSON.stringify([r.weekdays, r.daysAhead, r.minLeadDays, r.orderUntil]) !== JSON.stringify([K.calendar.weekdays, K.calendar.daysAhead, K.calendar.minLeadDays, K.calendar.orderUntil]);
    const open = K.holidays.filter(h => !h.decided), blanks = (K.days[0].weekday + 6) % 7;
    return `<div class="space-y-5">
      ${K.conflicts.length ? `<section class="os-glass rounded-[22px] p-5 space-y-3" style="border-color:rgba(251,190,36,.4)"><div class="text-[15px] font-semibold text-white">Pedidos combinados fora do calendário</div>${conflictRows(K.conflicts)}</section>` : ''}
      ${open.length ? `<section class="os-glass rounded-[22px] p-5"><div class="text-[15px] font-semibold text-white mb-2">Feriados para decidir</div>
        ${open.map(h => `<div class="lj-row flex-wrap"><div class="min-w-[170px] flex-1"><b>${esc(h.name)}</b><small>${longDay(h.date)} · ${h.open ? 'aberto na loja agora' : 'sem entrega pela regra da semana'}${h.orders ? ` · ${plural(h.orders, 'pedido', 'pedidos')}` : ''}</small></div><div class="flex gap-2">${btn('Vamos entregar', `FruviLoja.decide('${h.date}','open','${esc(h.name)}')`)}${btn('Não entregamos', `FruviLoja.decide('${h.date}','closed','${esc(h.name)}')`)}</div></div>`).join('')}</section>` : ''}
      <section class="os-glass rounded-[22px] p-5"><div class="flex flex-wrap items-center justify-between gap-2 mb-3"><div class="text-[15px] font-semibold text-white">Próximas seis semanas</div><div class="flex items-center gap-3"><span class="text-[12px] text-zinc-400">Toque num dia para mudar</span>${btn('Outra data', 'FruviLoja.other()')}</div></div>
        <div class="lj-days">${[1, 2, 3, 4, 5, 6, 0].map(d => `<i>${WK[d]}</i>`).join('')}${'<span></span>'.repeat(blanks)}${K.days.map(d => `<button type="button" class="lj-day ${d.open ? '' : 'off'} ${d.special ? 'sp' : ''} ${d.date === K.today ? 'now' : ''}" onclick="FruviLoja.day('${d.date}')" aria-label="${longDay(d.date)}, ${d.open ? plural(d.slots.length, 'horário', 'horários') : 'fechado'}, ${plural(d.orders, 'pedido', 'pedidos')}">
          <b>${Number(d.date.slice(8))}${d.date.endsWith('-01') ? `/${d.date.slice(5, 7)}` : ''}</b><span>${d.special?.name ? esc(d.special.name) : d.open ? plural(d.slots.length, 'horário', 'horários') : 'Fechado'}</span>${d.orders ? `<em>${d.orders}<i> ${d.orders === 1 ? 'pedido' : 'pedidos'}</i></em>` : ''}</button>`).join('')}</div><div class="lj-leg">Verde: pedidos do dia. Tracejado: sem entrega. Amarelo: dia especial.</div>
        ${K.later.length ? `<div class="flex flex-wrap items-center gap-2 mt-3"><span class="text-[12px] text-zinc-400">Mais para frente</span>${K.later.map(e => btn(`${br(e.date)} · ${e.special.name || (e.special.kind === 'open' ? 'entrega especial' : 'fechado')}`, `FruviLoja.day('${e.date}')`)).join('')}</div>` : ''}</section>
      <div class="grid grid-cols-1 @4xl:grid-cols-2 gap-5 items-start">
        <section class="os-glass rounded-[22px] p-5 space-y-4"><div class="text-[15px] font-semibold text-white">Regra da semana</div>
          <div class="lj-wk">${[1, 2, 3, 4, 5, 6, 0].map(d => `<button type="button" aria-pressed="${r.weekdays.includes(d)}" onclick="FruviLoja.week(${d})">${WK[d]}</button>`).join('')}</div>
          <div class="grid grid-cols-1 @lg:grid-cols-3 gap-3">
            ${field('Pedir com antecedência', select("FruviLoja.rule('minLeadDays', Number(this.value))", [[1, '1 dia antes'], [2, '2 dias antes'], [3, '3 dias antes'], [4, '4 dias antes'], [5, '5 dias antes'], [7, '7 dias antes']], r.minLeadDays, 'Antecedência'))}
            ${field('Até que horas', `<input type="time" class="fk-in" style="color-scheme:dark" value="${esc(r.orderUntil)}" onchange="FruviLoja.rule('orderUntil', this.value)">`)}
            ${field('Dias para escolher', `<input type="number" class="fk-in" min="1" max="30" value="${r.daysAhead}" onchange="FruviLoja.rule('daysAhead', Number(this.value))">`)}
          </div>
          <div class="text-[12px] text-zinc-400">${r.orderUntil ? `Quem quer receber num dia pede até ${esc(r.orderUntil)}, ${r.minLeadDays === 1 ? 'no dia anterior' : `${r.minLeadDays} dias antes`}.` : 'Sem hora limite: vale o corte de cada horário.'}</div>
          ${changed ? `<div class="flex justify-end gap-2">${btn('Desfazer', 'FruviLoja.ruleUndo()')}${btn('Salvar regra', 'FruviLoja.ruleSave()', 'lg-btn-primary')}</div>` : ''}</section>
        <section class="os-glass rounded-[22px] p-5"><div class="flex items-center justify-between gap-3 mb-2"><div class="text-[15px] font-semibold text-white">Horários</div>${btn('Novo horário', "FruviLoja.slot('')")}</div>
          ${K.slots.map(s => `<div class="lj-row"><div class="min-w-0 flex-1"><b>${esc(s.name || s.label)} · ${esc(s.label)}</b><small>${plural(s.capacity, 'vaga', 'vagas')} por dia · fecha ${s.cutoffMinutes ? `${s.cutoffMinutes % 60 ? s.cutoffMinutes + ' min' : s.cutoffMinutes / 60 + ' h'} antes` : 'na hora'}</small></div>${s.active ? '' : chip('Desligado', OFF)}${btn('Mudar', `FruviLoja.slot('${esc(s.id)}')`)}</div>`).join('')}</section>
      </div></div>`;
  }
  // dia fora das seis semanas: só existe se já tiver uma exceção
  const dayOf = date => L.cal.days.find(x => x.date === date) || L.cal.later.find(x => x.date === date) || { date, orders: 0, slots: [] };
  function other() {
    L.modal = { other: 1 };
    pop('Outra data', field('Qual dia?', `<input type="date" id="ljDate" class="fk-in" min="${L.cal.today}">`), btn('Voltar', 'FruviLoja.close()') + btn('Continuar', "document.getElementById('ljDate').value ? FruviLoja.day(document.getElementById('ljDate').value) : 0", 'lg-btn-primary'), 1);
  }
  function day(date) {
    const d = dayOf(date), s = d.special, all = L.cal.slots;
    const mine = new Map((s?.slots || []).map(x => [x.id, x.capacity]));
    L.modal = { day: date, version: s?.version || 0, kind: s ? s.kind : 'normal', name: s?.name || L.cal.holidays.find(h => h.date === date)?.name || '', until: s?.orderUntil || '',
      slots: all.map(x => ({ id: x.id, label: `${x.name || ''} ${x.label}`.trim(), on: mine.size ? mine.has(x.id) : x.active, capacity: mine.get(x.id) ?? x.capacity, used: d.slots.find(y => y.id === x.id)?.used || 0 })) };
    drawDay();
  }
  function drawDay() {
    const m = L.modal, d = dayOf(m.day), past = m.day === L.cal.today;
    const normal = L.cal.calendar.weekdays.includes(at(m.day).getDay());
    const title = longDay(m.day);
    pop(title[0].toUpperCase() + title.slice(1), `
      ${d.orders ? `<div class="text-[13px] text-zinc-300">${plural(d.orders, 'pedido combinado', 'pedidos combinados')} para este dia.</div>` : ''}
      <div class="lj-opt">${[['normal', normal ? 'Dia normal' : 'Folga normal'], ['open', 'Entrega especial'], ['closed', 'Não entregamos']].map(([k, l]) => `<button type="button" aria-pressed="${m.kind === k}" onclick="FruviLoja.dayset('kind','${k}')">${l}</button>`).join('')}</div>
      ${m.kind === 'normal' ? `<div class="fk-help">${normal ? 'Segue a regra da semana.' : 'Pela regra da semana não há entrega.'}</div>` : field('Motivo (aparece para o cliente se ele tentar este dia)', `<input class="fk-in" maxlength="60" value="${esc(m.name)}" placeholder="Ex.: Natal" oninput="FruviLoja.dayset('name', this.value, true)">`)}
      ${m.kind === 'open' ? `<div class="grid gap-2"><div class="text-[12px] text-zinc-400">Horários e vagas deste dia</div>${m.slots.map((s, i) => `<div class="lj-slot"><input type="checkbox" class="fk-switch" aria-label="${esc(s.label)}" ${s.on ? 'checked' : ''} onchange="FruviLoja.dayslot(${i},'on',this.checked)"><div class="min-w-0"><div class="text-[13px] font-semibold text-white leading-snug">${esc(s.label)}</div>${s.used ? `<div class="text-[11.5px] text-zinc-400">${plural(s.used, 'pedido', 'pedidos')}</div>` : ''}</div><input type="number" class="fk-in" min="0" max="500" aria-label="Vagas ${esc(s.label)}" value="${s.capacity}" ${s.on ? '' : 'disabled'} oninput="FruviLoja.dayslot(${i},'capacity',Number(this.value),true)"></div>`).join('')}</div>
      ${field('Aceitar pedidos até (se vazio, vale a regra da semana)', `<input type="datetime-local" class="fk-in" style="color-scheme:dark" value="${esc(m.until)}" onchange="FruviLoja.dayset('until', this.value, true)">`)}` : ''}`,
      btn('Voltar', 'FruviLoja.close()') + btn('Salvar dia', 'FruviLoja.daysave()', 'lg-btn-primary', past ? 'disabled' : ''));
  }
  function daysave() {
    const m = L.modal;
    if (m.kind === 'normal') return m.version ? send(`${BASE}/days/${m.day}`, 'DELETE', undefined, 'Dia voltou à regra normal') : close();
    const on = m.slots.filter(s => s.on);
    if (m.kind === 'open' && !on.length) return popError('Deixe pelo menos um horário ligado, ou escolha “Não entregamos”.');
    send(`${BASE}/days`, 'PUT', { date: m.day, kind: m.kind, name: m.name, version: m.version, orderUntil: m.kind === 'open' ? m.until : '', slots: m.kind === 'open' ? on.map(s => ({ id: s.id, capacity: s.capacity })) : [] }, 'Calendário salvo');
  }
  function slot(id) {
    const s = L.cal.slots.find(x => x.id === id) || { id: '', label: '', name: '', startHour: 9, capacity: 10, cutoffMinutes: 60, active: true };
    L.modal = { slot: { ...s } };
    pop(id ? `Horário ${s.label}` : 'Novo horário', `<div class="grid grid-cols-1 @lg:grid-cols-2 gap-3">
      ${field('Nome', `<input id="ljName" class="fk-in" maxlength="40" value="${esc(s.name)}" placeholder="Ex.: Manhã">`)}${field('Horário que o cliente vê', `<input id="ljLabel" class="fk-in" maxlength="30" value="${esc(s.label)}" placeholder="Ex.: 07h–09h">`)}
      ${field('Começa às (hora)', `<input id="ljStart" type="number" min="0" max="23" class="fk-in" value="${s.startHour}">`)}${field('Vagas por dia', `<input id="ljCap" type="number" min="0" max="500" class="fk-in" value="${s.capacity}">`)}
      ${field('Fecha quantos minutos antes', `<input id="ljCut" type="number" min="0" max="1440" step="15" class="fk-in" value="${s.cutoffMinutes}">`)}</div>
      <label class="flex items-center gap-3 text-[13px] text-zinc-200 cursor-pointer"><input id="ljOn" type="checkbox" class="fk-switch" ${s.active ? 'checked' : ''}>Ligado nos dias normais</label>`,
      btn('Voltar', 'FruviLoja.close()') + btn('Salvar horário', 'FruviLoja.slotsave()', 'lg-btn-primary'));
  }
  function slotsave() {
    const v = id => document.getElementById(id).value.trim(), label = v('ljLabel');
    const id = L.modal.slot.id || label.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
    if (!L.modal.slot.id && L.cal.slots.some(s => s.id === id)) return popError('Já existe um horário igual a esse.');
    send('/api/delivery/slots', 'POST', { id, label, name: v('ljName'), startHour: Number(v('ljStart')), capacity: Number(v('ljCap')), cutoffMinutes: Number(v('ljCut')), active: document.getElementById('ljOn').checked }, 'Horário salvo');
  }

  window.FruviLoja = {
    shelves, calendar, close, pick, saveShop, day, other, daysave, slot, slotsave,
    retry() { L.modal?.retry?.(); },
    set(k, v) { draft()[k] = v; touch(); },
    move(key, i, by) { const a = draft()[key]; [a[i], a[i + by]] = [a[i + by], a[i]]; touch(); },
    drop(key, i) { draft()[key].splice(i, 1); touch(); },
    toggle(key, id, on) { const a = draft()[key], i = a.indexOf(id); if (on && i < 0) a.push(id); if (!on && i >= 0) a.splice(i, 1); touch(); },
    undo() { L.d = null; L.dirty = false; redraw(); },
    week(d) { const w = L.rule.weekdays, i = w.indexOf(d); if (i < 0) w.push(d); else w.splice(i, 1); w.sort(); redraw(); },
    rule(k, v) { L.rule[k] = v; redraw(); },
    ruleUndo() { L.rule = null; redraw(); },
    ruleSave() { send(BASE, 'PUT', { version: L.cal.calendar.version, ...L.rule }, 'Regra salva'); },
    decide(date, kind, name) { const s = dayOf(date).special; send(`${BASE}/days`, 'PUT', { date, kind, name, version: s?.version || 0, slots: [] }, kind === 'open' ? 'Dia aberto para entrega' : 'Dia fechado para entrega'); },
    dayset(k, v, quiet) { L.modal[k] = v; if (!quiet) drawDay(); },
    dayslot(i, k, v, quiet) { L.modal.slots[i][k] = v; if (!quiet) drawDay(); }
  };
})();
