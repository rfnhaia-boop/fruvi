/* Fruvi OS · Disponibilidade dos produtos e abastecimento do dia (o que pedir, listas, faltas e trocas).
   Carregado só pelo painel. As contas e as regras ficam no servidor: aqui só mostra e envia. */
(function () {
  const A = { stock: null, days: null, demand: null, late: null, day: '', slot: '', view: 'produto', filter: 'all', q: '', sel: new Set(), modal: null, busy: false, at: {}, loading: {}, denied: {}, error: {} };
  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const js = v => esc(String(v ?? '').replace(/\\/g, '\\\\').replace(/'/g, "\\'"));
  const num = v => Number(v || 0).toLocaleString('pt-BR', { maximumFractionDigits: 3 });
  const brl = v => v == null ? '—' : Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  const plural = (n, one, many) => `${num(n)} ${Number(n) === 1 ? one : many}`;
  const plain = v => String(v).normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  const when = v => v ? new Date(/Z|[+-]\d\d:\d\d$/.test(v) ? v : v + 'Z').toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', timeZone: 'America/Sao_Paulo' }) : '';
  const btn = (label, call, cls = 'lg-btn-glass lg-btn-sm', extra = '') => `<button type="button" class="${cls}" onclick="${call}" ${extra}>${esc(label)}</button>`;
  const field = (label, html) => `<label class="block min-w-0"><span class="text-[12px] text-zinc-400 block mb-1.5">${esc(label)}</span>${html}</label>`;
  const select = (id, options, value, label, call = '') => `<select id="${id}" class="fk-in" aria-label="${esc(label)}" ${call ? `onchange="${call}"` : ''}>${options.map(([v, l]) => `<option value="${esc(v)}" ${String(value) === String(v) ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const chip = (text, color) => `<span class="ab-chip" style="background:${color}22;color:${color}"><i style="background:${color}"></i>${esc(text)}</span>`;
  const OK = '#A1CC29', WAIT = '#FBBE24', FEW = '#FB923C', BAD = '#EE6B66', OFF = '#A1A1AA';
  const STATE = { available: ['Disponível', OK], consult: ['Sob consulta', WAIT], limited: ['Quantidade limitada', FEW], unavailable: ['Indisponível', BAD], paused: ['Pausado', OFF] };
  const MODE = { own: 'Estoque próprio', on_demand: 'Sob demanda' };
  const LINE = { 'Entregue': OK, 'Separado': OK, 'Confirmado': '#93C5FD', 'Em separação': '#93C5FD', 'A confirmar': OFF, 'Substituição solicitada': WAIT, 'Parcialmente atendido': FEW, 'Em falta': BAD, 'Problema de qualidade': BAD, 'Saiu do pedido': OFF, 'Não foi': OFF };
  const WAITS = { pix: 'Pix esperando pagamento', card: 'Cartão em análise', cash: 'Paga na entrega, falta aceitar' };
  const WK = ['Dom', 'Seg', 'Ter', 'Qua', 'Qui', 'Sex', 'Sáb'];
  const at = iso => new Date(iso + 'T12:00'), br = iso => `${iso.slice(8, 10)}/${iso.slice(5, 7)}`;
  // a mesma escrita da lista que o fornecedor recebe
  const amount = (n, m) => m === 'kg' ? `${num(n)} kg` : m === '1 un' ? `${num(n)} un` : `${num(n)} × ${m.replace(/^1 /, '')}`;
  const photo = id => { const src = state.products.find(x => x.id === id)?.img; return src ? `<img src="${esc(src)}" alt="" loading="lazy">` : '<span class="ab-noimg"></span>'; };
  const val = id => (document.getElementById(id)?.value ?? '').trim();

  async function api(path, method = 'GET', body, raw) {
    let token = window.FruviApi?.token || '';
    try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
    const res = await fetch((window.FRUVI_API_BASE || '') + path, {
      method, cache: 'no-store', body: body ? JSON.stringify(body) : undefined,
      headers: { Authorization: 'Bearer ' + token, ...(body ? { 'Content-Type': 'application/json' } : {}) }
    });
    if (raw && res.ok) return res.blob();
    const data = res.status === 204 ? {} : await res.json().catch(() => ({}));
    if (!res.ok) throw Object.assign(new Error(data.error || (res.status === 403 ? 'Seu acesso não permite fazer isso.' : 'Erro ' + res.status)), { status: res.status, data });
    return data;
  }
  const showing = () => (state.osTab === 'products' && state.osProdView === 'disponibilidade') || (state.osTab === 'orders' && state.osOrdersSubTab === 'abastecimento');
  const redraw = () => { if (showing()) renderDashboard(); };
  function load(key, path, force) {
    if (A.loading[key] || A.denied[key] || (!force && A.at[key] && Date.now() - A.at[key] < 20000)) return Promise.resolve();
    A.loading[key] = true;
    const asked = A.day;
    return api(path).then(d => { if (key !== 'demand' || asked === A.day) A[key] = d; A.error[key] = ''; })
      .catch(e => { if (e.status === 403) A.denied[key] = true; else A.error[key] = e.message; })
      .finally(() => { A.loading[key] = false; A.at[key] = Date.now(); redraw(); });
  }
  const wait = key => `<div class="os-glass rounded-[22px] p-8 text-center text-[13px] text-zinc-400">${A.denied[key] ? 'Seu acesso não inclui esta parte.' : A.error[key] ? esc(A.error[key]) : 'Carregando…'}</div>`;

  /* ---------- pop-up central ---------- */
  function root() { let el = document.getElementById('fcModal'); if (!el) { el = document.createElement('div'); el.id = 'fcModal'; document.body.appendChild(el); } return el; }
  function close() { if (!A.modal) return; A.modal = null; root().innerHTML = ''; }
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && A.modal && !document.querySelector('.fk-menu')) close(); });
  function pop(title, main, foot, small) {
    style();
    A.modal = A.modal || {};
    const same = A.modal.title === title, keep = same ? root().querySelector('.ab-pop > main')?.scrollTop || 0 : 0;
    A.modal.title = title;
    root().innerHTML = `<div class="fixed inset-0 z-[90] flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-label="${esc(title)}">
      <div class="absolute inset-0 bg-black/75 backdrop-blur-md" onclick="FruviAbast.close()"></div>
      <div class="os-glass fk-pop ab-pop ${small ? 'sm' : ''}"><header><h3>${esc(title)}</h3><button type="button" class="ab-x" aria-label="Fechar" onclick="FruviAbast.close()"><svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg></button></header>
      <main>${main}</main>${foot ? `<footer>${foot}</footer>` : ''}</div></div>`;
    root().querySelector('.ab-pop > main').scrollTop = keep;
  }
  const popError = text => { const m = root().querySelector('.ab-pop > main'); if (!m) return showOsToast(text); m.querySelector('.ab-bad')?.remove(); m.insertAdjacentHTML('afterbegin', `<div class="ab-bad" role="alert">${esc(text)}</div>`); m.scrollTop = 0; };
  /** Envia uma vez só, mostra o erro no próprio pop-up e recarrega o que mudou. */
  async function send(path, method, body, done, after) {
    if (A.busy) return;
    A.busy = true;
    root().querySelectorAll('.ab-pop footer button').forEach(b => { b.disabled = true; });
    try {
      const r = await api(path, method, body);
      if (done) showOsToast(done);
      A.busy = false;
      if (after) after(r); else close();
      reload();
    } catch (e) { A.busy = false; root().querySelectorAll('.ab-pop footer button').forEach(b => { b.disabled = false; }); A.modal ? popError(e.message) : showOsToast(e.message); }
  }
  function reload() {
    if (A.stock) load('stock', '/api/supply', true).then(() => window.FruviApi?.bootstrap?.());
    if (A.day) { load('demand', '/api/demand?day=' + A.day, true); load('days', '/api/demand/days', true); load('late', '/api/orders/late-payments', true); }
  }

  function style() {
    if (document.getElementById('abCss')) return;
    const s = document.createElement('style'); s.id = 'abCss';
    s.textContent = `
    .ab-pop{width:660px;max-width:100%;max-height:92dvh;display:flex;flex-direction:column;overflow:hidden;color:#d4d4d8;position:relative}.ab-pop.sm{width:490px}
    .ab-pop h3{font-size:17px;font-weight:600;color:#fff;letter-spacing:-.015em}
    .ab-pop>header{display:flex;align-items:center;justify-content:space-between;gap:14px;padding:18px 24px;border-bottom:1.5px solid rgba(255,255,255,.08)}
    .ab-pop>main{flex:1;min-height:0;overflow:hidden auto;padding:20px 24px;display:grid;grid-template-columns:minmax(0,1fr);gap:15px;align-content:start;scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.2) transparent}
    .ab-pop>footer{padding:15px 24px;border-top:1.5px solid rgba(255,255,255,.08);display:flex;flex-wrap:wrap;gap:9px;justify-content:flex-end}
    .ab-pop>footer button{min-height:40px;padding-left:18px;padding-right:18px}.ab-pop button:disabled{opacity:.45;cursor:default}
    .ab-x{width:36px;height:36px;border-radius:50%;background:rgba(255,255,255,.08);cursor:pointer;flex:none;display:grid;place-items:center;color:#d4d4d8}.ab-x:hover{background:rgba(255,255,255,.16)}
    .ab-bad{padding:12px 15px;border-radius:16px;border:1.5px solid rgba(251,190,36,.4);background:rgba(251,190,36,.09);color:#fcd34d;font-size:13px}
    .ab-chip{display:inline-flex;align-items:center;gap:6px;min-height:23px;padding:2px 10px;border-radius:99px;font-size:11.5px;font-weight:600;white-space:nowrap}.ab-chip i{width:7px;height:7px;border-radius:50%;flex:none}
    .ab-row{display:flex;align-items:center;gap:12px;min-height:58px;padding:8px 12px;border-radius:16px;width:100%;text-align:left}.ab-row:nth-child(odd){background:rgba(255,255,255,.028)}button.ab-row,.ab-row.tap{cursor:pointer}button.ab-row:hover,.ab-row.tap:hover{background:rgba(255,255,255,.07)}
    .ab-row img,.ab-noimg{width:42px;height:42px;border-radius:13px;object-fit:cover;flex:none;background:rgba(255,255,255,.06)}
    .ab-row b{display:block;font-size:13.5px;font-weight:600;color:#fff;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.ab-row small{display:block;font-size:12px;color:#a1a1aa;line-height:1.4}
    .ab-n{font-size:15px;font-weight:600;color:#fff;text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}
    .ab-bar{height:6px;border-radius:99px;background:rgba(255,255,255,.09);overflow:hidden;display:flex;margin-top:6px}.ab-bar i{display:block;height:100%}
    .ab-days{display:flex;gap:8px;overflow-x:auto;padding:2px;scrollbar-width:none}.ab-days button{flex:none;min-width:86px;padding:9px 13px;border-radius:16px;border:1.5px solid rgba(255,255,255,.12);background:rgba(255,255,255,.035);text-align:left;cursor:pointer}
    .ab-days button:hover{border-color:rgba(255,255,255,.32)}.ab-days button[aria-pressed=true]{background:#fff;border-color:#fff}.ab-days b{display:block;font-size:14px;font-weight:600;color:#fff}.ab-days span{font-size:11.5px;color:#a1a1aa}.ab-days [aria-pressed=true] b{color:#111}.ab-days [aria-pressed=true] span{color:#52525b}
    .ab-kpi{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:18px}.ab-kpi span{display:block;font-size:12px;color:#a1a1aa}.ab-kpi b{display:block;font-size:24px;font-weight:700;letter-spacing:-.02em;color:#fff;line-height:1.2;margin-top:3px;font-variant-numeric:tabular-nums}.ab-kpi small{font-size:12px;color:#a1a1aa}
    .ab-opt{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}.ab-opt button{min-height:48px;padding:9px 14px;border-radius:16px;border:1.5px solid rgba(255,255,255,.14);background:rgba(255,255,255,.04);color:#d4d4d8;font-size:13px;font-weight:500;cursor:pointer;display:flex;align-items:center;gap:9px;text-align:left}
    .ab-opt button:hover{border-color:rgba(255,255,255,.34)}.ab-opt button[aria-pressed=true]{border-color:#fff;background:rgba(255,255,255,.12);color:#fff}.ab-opt i{width:9px;height:9px;border-radius:50%;flex:none}
    .ab-dl{display:grid;grid-template-columns:repeat(auto-fit,minmax(128px,1fr));gap:12px}.ab-dl span{display:block;font-size:11.5px;color:#a1a1aa}.ab-dl b{font-size:15px;font-weight:600;color:#fff;font-variant-numeric:tabular-nums}
    .ab-msg{white-space:pre-wrap;font-size:13px;line-height:1.55;color:#e4e4e7;padding:15px 17px;border-radius:18px;background:rgba(161,204,41,.07);border:1.5px solid rgba(161,204,41,.22);overflow-wrap:anywhere}
    .ab-wrap{flex-wrap:wrap}.ab-wrap>.ab-act{display:flex;flex-wrap:wrap;gap:8px;margin-left:auto}
    @media(max-width:640px){.ab-pop>header,.ab-pop>main,.ab-pop>footer{padding-left:18px;padding-right:18px}.ab-pop>footer>*{flex:1 1 auto;justify-content:center;min-height:44px}.ab-row{padding:9px 8px;gap:10px}.ab-wrap>.ab-act{width:100%;margin-left:0}.ab-wrap>.ab-act>*{flex:1;justify-content:center;min-height:42px}.ab-hide{display:none}}`;
    document.head.appendChild(s);
  }

  /* ---------- disponibilidade ---------- */
  const stateOf = p => p.active ? p.state : 'paused';
  const FILTERS = [['all', 'Todos'], ['available', 'Disponível'], ['consult', 'Sob consulta'], ['limited', 'Limitado'], ['unavailable', 'Indisponível'], ['paused', 'Pausado']];
  const CHECKS = { missing_table: 'Não veio na tabela nova', supplier_out: 'O fornecedor avisou que acabou', expired: 'O aviso venceu e voltou a vender' };
  function detail(p) {
    const parts = [p.unit];
    if (p.state === 'limited') parts.push(`restam ${num(p.left)} ${p.saleMode === 'kg' ? 'kg' : 'un'}`);
    if (p.until) parts.push('até ' + when(p.until));
    if (p.note) parts.push(p.note);
    if (!p.onDemand && p.counted != null) parts.push(p.counted > 0 ? `contagem ${num(p.counted)}` : 'contagem zerada');
    return parts.join(' · ');
  }
  function stock(toggle) {
    style(); load('stock', '/api/supply');
    const head = `<div class="flex flex-wrap items-center justify-between gap-3"><div class="flex items-center gap-3"><h1 class="text-[22px] font-semibold tracking-[-0.02em] leading-tight text-white">Disponibilidade</h1>${A.stock ? `<span class="h-[24px] px-2.5 rounded-full text-[11.5px] font-medium lg-chip text-zinc-300 tabular-nums">${A.stock.products.length} produtos</span>` : ''}</div><div class="flex flex-wrap items-center gap-2.5 max-w-full">${toggle}</div></div>`;
    if (!A.stock) return `<div class="max-w-[1060px] mx-auto space-y-4">${head}${wait('stock')}</div>`;
    const S = A.stock, q = plain(A.q), all = S.products;
    const count = k => k === 'all' ? all.length : all.filter(p => stateOf(p) === k).length;
    const rows = all.filter(p => (A.filter === 'all' || stateOf(p) === A.filter) && (!q || plain(p.name).includes(q)));
    A.sel.forEach(id => { if (!all.some(p => p.id === id)) A.sel.delete(id); });
    const hidden = all.filter(p => p.active && !p.inStore).length;
    return `<div class="max-w-[1060px] mx-auto space-y-4 anim-enter pb-8">${head}
      <section class="os-glass rounded-[22px] p-5"><div class="flex flex-wrap items-center justify-between gap-4"><div class="min-w-0 flex-1" style="min-width:220px"><div class="text-[15px] font-semibold text-white">Como a loja vende</div>
          <div class="text-[12.5px] text-zinc-400 mt-1">${S.mode === 'on_demand' ? 'O fornecedor separa conforme os pedidos. Contagem zerada não tira produto da loja.' : 'Produto com contagem zerada sai da loja.'}${hidden ? ` ${plural(hidden, 'produto fora da loja agora', 'produtos fora da loja agora')}.` : ''}</div></div>
        <div class="lg-seg">${Object.entries(MODE).map(([k, l]) => `<button type="button" class="lg-seg-btn ${S.mode === k ? 'active-red' : ''}" onclick="FruviAbast.mode('${k}')">${l}</button>`).join('')}</div></div></section>
      ${S.checks.length ? `<section class="os-glass rounded-[22px] p-5"><div class="text-[15px] font-semibold text-white mb-2">Para conferir <span class="text-zinc-400 font-medium">${S.checks.length}</span></div>
        ${S.checks.map(c => `<div class="ab-row ab-wrap">${photo(c.productId)}<div class="min-w-0 flex-1" style="min-width:170px"><b>${esc(c.name)}</b><small>${CHECKS[c.kind] || ''}${c.note && c.kind !== 'missing_table' ? ' · ' + esc(c.note) : c.note ? ' · ' + esc(c.note.replace('Não veio na tabela de', 'tabela de').replace(/\.$/, '')) : ''}</small></div>
          <div class="ab-act">${c.id ? btn('Continua à venda', `FruviAbast.check(${c.id},'keep')`) + btn('Está em falta', `FruviAbast.check(${c.id},'unavailable')`) : btn('Rever situação', `FruviAbast.edit(['${js(c.productId)}'])`)}</div></div>`).join('')}</section>` : ''}
      <section class="os-glass rounded-[22px] p-5 space-y-3">
        <div class="flex flex-wrap items-center gap-2"><input id="abFind" class="fk-in" style="flex:1 1 200px;height:38px;border-radius:99px" placeholder="Buscar produto…" aria-label="Buscar produto" value="${esc(A.q)}" oninput="FruviAbast.find(this.value)">
          ${A.sel.size ? btn(`Mudar situação (${A.sel.size})`, 'FruviAbast.edit()', 'lg-btn-primary') + btn('Limpar', 'FruviAbast.pick()') : btn('Marcar todos', 'FruviAbast.pick(1)')}</div>
        <div class="flex gap-2 overflow-x-auto no-scrollbar">${FILTERS.map(([k, l]) => `<button type="button" class="lg-btn-glass shrink-0 ${A.filter === k ? 'active' : ''}" onclick="FruviAbast.only('${k}')"><span>${l}</span><span class="${A.filter === k ? 'text-zinc-600' : 'text-zinc-400'} tabular-nums">${count(k)}</span></button>`).join('')}</div>
        <div>${rows.map(p => { const [label, color] = STATE[stateOf(p)]; return `<div class="ab-row tap" onclick="FruviAbast.edit(['${js(p.id)}'])"><input type="checkbox" aria-label="Marcar ${esc(p.name)}" ${A.sel.has(p.id) ? 'checked' : ''} onclick="event.stopPropagation();FruviAbast.toggle('${js(p.id)}')">${photo(p.id)}
          <div class="min-w-0 flex-1"><b>${esc(p.name)}</b><small>${esc(detail(p))}</small></div>${p.exception ? `<span class="ab-hide text-[12px] text-zinc-400">${MODE[p.exception]}</span>` : ''}${chip(label, color)}</div>`; }).join('') || '<div class="text-[13px] text-zinc-400 py-6 text-center">Nenhum produto aqui.</div>'}</div></section></div>`;
  }
  async function mode(m) {
    if (m === A.stock.mode) return;
    let p; try { p = await api('/api/supply/mode/preview?mode=' + m); } catch (e) { return showOsToast(e.message); }
    A.modal = {};
    const back = p.changes.filter(c => /^(Volta a vender|Some)/.test(c.effect)), rest = p.changes.filter(c => !back.includes(c));
    const list = l => l.map(c => `<div class="ab-row">${photo(c.id)}<div class="min-w-0 flex-1"><b>${esc(c.name)}</b><small>${esc(c.effect)}</small></div></div>`).join('');
    pop(m === 'on_demand' ? 'Vender sob demanda' : 'Voltar para estoque próprio', `<div class="text-[13.5px] text-zinc-300 leading-relaxed">${m === 'on_demand' ? 'A loja vende sem olhar a contagem, porque o fornecedor separa depois do pedido. As contagens ficam guardadas e dá para voltar quando quiser.' : 'A loja volta a respeitar as contagens guardadas.'} Preços e pedidos já feitos não mudam.</div>
      <div class="ab-dl"><div><span>Produtos que mudam</span><b>${p.changes.length} de ${p.total}</b></div><div><span>${m === 'on_demand' ? 'Voltam para a loja' : 'Saem da loja'}</span><b>${back.length}</b></div><div><span>Com regra própria</span><b>${p.exceptions}</b></div></div>
      ${back.length ? `<div>${list(back)}</div>` : ''}${rest.length ? `<details><summary class="text-[13px] text-zinc-300 cursor-pointer py-1">Ver os outros ${rest.length}</summary><div class="mt-2">${list(rest)}</div></details>` : ''}`,
      btn('Voltar', 'FruviAbast.close()') + btn(m === 'on_demand' ? 'Ligar sob demanda' : 'Usar as contagens', `FruviAbast.modeSave('${m}')`, 'lg-btn-primary'));
  }
  function edit(ids) {
    const list = ids || [...A.sel], one = list.length === 1 ? A.stock.products.find(p => p.id === list[0]) : null;
    if (!list.length) return;
    A.modal = { ids: list, one, state: one ? one.state : 'unavailable', quantity: one?.left ?? '', until: '', reason: one?.note || '', mode: one ? one.exception : null };
    drawEdit();
  }
  function drawEdit() {
    const m = A.modal, p = m.one;
    pop(p ? p.name : `${m.ids.length} produtos`, `${p && !p.active ? `<div class="ab-bad">Este produto está pausado no cadastro: não aparece na loja em nenhuma situação.</div>` : ''}
      <div class="ab-opt">${['available', 'consult', 'limited', 'unavailable'].map(k => `<button type="button" aria-pressed="${m.state === k}" onclick="FruviAbast.set('state','${k}')"><i style="background:${STATE[k][1]}"></i>${STATE[k][0]}</button>`).join('')}</div>
      <div class="fk-help">${{ available: 'Vende normalmente.', consult: 'Aparece na loja com “Perguntar”. O cliente pergunta pelo chat e só compra depois que você mudar para disponível.', limited: 'Vende até acabar a quantidade informada, sem passar dela.', unavailable: 'Ninguém consegue comprar. Quem já tem na sacola vê que acabou.' }[m.state]}</div>
      ${m.state === 'available' ? '' : `<div class="grid grid-cols-1 @lg:grid-cols-2 gap-3">${m.state === 'limited' ? field(p ? `Quanto tem (${p.saleMode === 'kg' ? 'kg' : 'unidades de venda'})` : 'Quanto tem de cada um (kg ou unidade)', `<input class="fk-in" inputmode="decimal" value="${esc(m.quantity)}" oninput="FruviAbast.set('quantity',this.value,1)">`) : ''}
        ${field('Vale até (vazio = até eu mudar)', `<input type="datetime-local" class="fk-in" value="${esc(m.until)}" onchange="FruviAbast.set('until',this.value,1)">`)}</div>
        ${field('Motivo (só a equipe vê)', `<input class="fk-in" maxlength="200" value="${esc(m.reason)}" placeholder="Ex.: chuva na colheita" oninput="FruviAbast.set('reason',this.value,1)">`)}`}
      <div class="fk-sec">${field('Como este produto vende', select('abMode', [...(m.mode === null ? [['keep', 'Não mudar']] : []), ['', `Segue a loja (${MODE[A.stock.mode].toLowerCase()})`], ['on_demand', 'Sempre sob demanda'], ['own', 'Sempre pela contagem própria']], m.mode ?? 'keep', 'Como vende', "FruviAbast.set('mode',this.value,1)"))}</div>
      ${p ? `<details ontoggle="if(this.open)FruviAbast.history('${js(p.id)}')"><summary class="text-[13px] text-zinc-300 cursor-pointer py-1">Histórico</summary><div id="abHist" class="mt-2 text-[12.5px] text-zinc-400">Carregando…</div></details>` : ''}`,
      btn('Voltar', 'FruviAbast.close()') + btn('Salvar', 'FruviAbast.save()', 'lg-btn-primary'));
  }
  async function history(id) {
    const el = () => document.getElementById('abHist');
    try {
      const list = await api(`/api/supply/products/${encodeURIComponent(id)}/history`);
      const word = h => h.after.availability !== undefined ? (STATE[h.after.availability || 'available'] || [''])[0] : h.after.supplyMode !== undefined ? 'Modo: ' + (MODE[h.after.supplyMode] || 'segue a loja') : 'Quantidade ou validade';
      if (el()) el().innerHTML = list.map(h => `<div class="ab-row"><div class="min-w-0 flex-1"><b>${esc(word(h))}</b><small>${esc([h.reason, h.by, when(h.at)].filter(Boolean).join(' · '))}</small></div></div>`).join('') || 'Nenhuma mudança ainda.';
    } catch (e) { if (el()) el().textContent = e.message; }
  }
  async function save() {
    const m = A.modal, p = m.one, changedMode = m.mode !== null && m.mode !== 'keep' && m.mode !== (p?.exception ?? null);
    const quantity = Number(String(m.quantity).replace(',', '.'));
    const same = p && m.state === p.state && m.state === 'available';
    if (m.state === 'limited' && !(quantity >= 0 && String(m.quantity).trim())) return popError('Informe quanto tem.');
    if (m.state !== 'available' && !m.reason.trim()) return popError('Escreva o motivo.');
    if (A.busy) return;
    if (changedMode) {
      try { await api('/api/supply/products/mode', 'POST', { ids: m.ids, mode: m.mode, reason: m.reason.trim() || 'mudança no painel' }); }
      catch (e) { return popError(e.message); }
    }
    const finish = () => { A.sel.clear(); close(); };
    if (same) { if (changedMode) showOsToast('Salvo'); finish(); return reload(); }
    send('/api/supply/products/availability', 'POST', { ids: m.ids, state: m.state, quantity: m.state === 'limited' ? quantity : null, untilUtc: m.state !== 'available' && m.until ? new Date(m.until + ':00-03:00').toISOString() : null, reason: m.reason.trim() }, 'Situação salva', finish);
  }

  /* ---------- abastecimento do dia ---------- */
  const today = () => new Date(Date.now() - 3 * 3600e3).toISOString().slice(0, 10);
  const dayName = iso => iso === today() ? 'Hoje' : iso === new Date(Date.now() + 21 * 3600e3).toISOString().slice(0, 10) ? 'Amanhã' : WK[at(iso).getDay()];
  const bar = g => { const t = g.confirmed || 1, w = n => Math.min(100, n / t * 100); const d = w(g.delivered), s = Math.max(0, w(g.separated) - d); return `<div class="ab-bar" role="img" aria-label="${num(g.separated)} de ${num(g.confirmed)} separados"><i style="width:${d}%;background:${OK}"></i><i style="width:${s}%;background:#93C5FD"></i></div>`; };
  const inSlot = o => !A.slot || o.slotId === A.slot;
  function demand() {
    style(); load('days', '/api/demand/days'); load('late', '/api/orders/late-payments');
    if (!A.days) return wait('days');
    if (!A.day) A.day = (A.days.find(d => d.day >= today()) || A.days[A.days.length - 1])?.day || today();
    load('demand', '/api/demand?day=' + A.day);
    const days = A.days.some(d => d.day === A.day) ? A.days : [{ day: A.day, orders: 0, waiting: 0 }, ...A.days];
    const strip = `<div class="ab-days">${days.map(d => `<button type="button" aria-pressed="${d.day === A.day}" onclick="FruviAbast.go('${d.day}')"><b>${dayName(d.day)}</b><span>${br(d.day)} · ${plural(d.orders, 'pedido', 'pedidos')}</span></button>`).join('')}</div>`;
    const late = A.late?.length ? `<section class="os-glass rounded-[22px] p-5"><div class="text-[15px] font-semibold text-white mb-2">Pagou depois do prazo</div>${A.late.map(l => `<div class="ab-row ab-wrap"><div class="min-w-0 flex-1" style="min-width:180px"><b>${esc(l.customer)} · ${brl(l.amount)}</b><small>${esc(l.orderId)} · entrega era ${esc(l.window)} · pago ${when(l.paidAtUtc)}</small></div><div class="ab-act">${l.canReopen ? btn('Refazer o pedido', `FruviAbast.reopen('${js(l.orderId)}')`) : ''}${btn('Devolver', "location.href='/financeiro/'")}</div></div>`).join('')}</section>` : '';
    const D = A.demand;
    if (!D || D.day !== A.day) return `<div class="space-y-4">${strip}${late}${wait('demand')}</div>`;
    const t = D.totals, waiting = t.waitingPix + t.waitingCard + t.waitingCash, slots = [...new Map(D.orders.map(o => [o.slotId, o.slot])).entries()].sort((a, b) => a[1].localeCompare(b[1]));
    const asks = D.suppliers.filter(s => s.id || s.toAdd);
    const names = new Map(D.suppliers.map(s => [s.id, s.name]));
    const orders = D.orders.filter(inSlot), ids = new Set(orders.map(o => o.id));
    const groups = D.groups.filter(g => g.orders.some(o => ids.has(o.id)));
    return `<div class="space-y-4">${strip}${late}
      <section class="os-glass rounded-[22px] p-5 ab-kpi">
        <div><span>Pedidos confirmados</span><b>${t.confirmedOrders}</b><small>${t.delivered ? plural(t.delivered, 'entregue', 'entregues') : 'nenhum entregue ainda'}</small></div>
        <div><span>Ainda não contam</span><b>${waiting}</b><small>${[t.waitingPix && `${t.waitingPix} no Pix`, t.waitingCard && `${t.waitingCard} no cartão`, t.waitingCash && `${t.waitingCash} para aceitar`].filter(Boolean).join(', ') || 'nada esperando'}</small></div>
        <div><span>Produtos para pedir</span><b>${t.toAsk}</b><small>de ${plural(t.products, 'produto', 'produtos')}</small></div>
        <div><span>Problemas abertos</span><b style="${t.problems ? 'color:' + BAD : ''}">${t.problems}</b><small>faltas e trocas</small></div>
        ${t.money ? `<div><span>Custo previsto</span><b>${brl(t.money.expected)}</b><small>${t.money.unknown ? plural(t.money.unknown, 'item sem custo', 'itens sem custo') : 'pela tabela do dia da venda'}</small></div>
        <div><span>Custo conferido</span><b>${brl(t.money.confirmed)}</b><small>${t.money.waiting ? plural(t.money.waiting, 'item a conferir', 'itens a conferir') : t.money.impact ? `${t.money.impact > 0 ? 'sobrou' : 'custou a mais'} ${brl(Math.abs(t.money.impact))}` : 'tudo conferido'}</small></div>
        <div><span>Sobra dos produtos</span><b>${brl(t.money.margin)}</b><small>antes de taxa, embalagem e entrega</small></div>` : ''}</section>
      ${asks.length || D.lists.length ? `<section class="os-glass rounded-[22px] p-5"><div class="text-[15px] font-semibold text-white mb-2">Pedir ao fornecedor</div>${asks.map(s => `<div class="ab-row ab-wrap"><div class="min-w-0 flex-1" style="min-width:180px"><b>${esc(s.name)}</b><small>${s.id === 0 ? 'Escolha o fornecedor na ficha dos produtos.' : s.inApp && !s.toAdd ? `${plural(s.orders, 'pedido', 'pedidos')} já no aplicativo dele` : s.toAdd || s.toRemove ? [s.toAdd && plural(s.toAdd, 'item novo', 'itens novos'), s.toRemove && `${plural(s.toRemove, 'item', 'itens')} para tirar`].filter(Boolean).join(' e ') : s.orders ? 'Tudo já foi pedido' : 'Nada para pedir'}</small></div>
          <div class="ab-act">${s.id && (s.toAdd || s.toRemove) ? btn(D.lists.some(l => l.supplierId === s.id && l.status !== 'void') ? 'Lista com a diferença' : 'Montar lista', `FruviAbast.make(${s.id})`, 'lg-btn-primary') : ''}</div></div>`).join('')}
        ${D.lists.map(l => `<button type="button" class="ab-row" onclick="FruviAbast.list(${l.id})"><div class="min-w-0 flex-1"><b>Lista ${l.number}${D.suppliers.length > 1 ? ' · ' + esc(l.supplier) : ''}</b><small>${[l.items && plural(l.items, 'item', 'itens'), l.removals && `${l.removals} para não separar`].filter(Boolean).join(' · ')} · ${esc(l.createdBy)} · ${when(l.createdAtUtc)}</small></div>${chip(...({ open: ['Falta enviar', WAIT], sent: ['Enviada', OK], void: ['Anulada', OFF] }[l.status]))}</button>`).join('')}</section>` : ''}
      <section class="os-glass rounded-[22px] p-5"><div class="flex flex-wrap items-center justify-between gap-3 mb-3"><div class="lg-seg">${[['produto', 'Por produto'], ['pedido', 'Por pedido']].map(([k, l]) => `<button type="button" class="lg-seg-btn ${A.view === k ? 'active-red' : ''}" onclick="FruviAbast.see('${k}')">${l}</button>`).join('')}</div>
        ${slots.length > 1 ? `<div style="width:190px">${select('abSlot', [['', 'Todos os horários'], ...slots], A.slot, 'Horário', 'FruviAbast.bySlot(this.value)')}</div>` : ''}</div>
        ${A.view === 'produto' ? groups.map(g => { const i = D.groups.indexOf(g), extra = [g.variety, g.caliber, g.presentation].filter(Boolean).join(' · ');
          return `<button type="button" class="ab-row" onclick="FruviAbast.group(${i})">${photo(g.productId)}<div class="min-w-0 flex-1"><b>${esc(g.name)}</b><small>${esc([extra, D.suppliers.length > 1 ? names.get(g.supplierId) : '', g.confirmed ? (g.missing > 0 ? `falta pedir ${amount(g.missing, g.measure)}` : g.delivered >= g.confirmed ? 'tudo entregue' : g.separated >= g.confirmed ? 'tudo separado' : 'já pedido') : 'esperando pagamento ou aceite'].filter(Boolean).join(' · '))}</small>${g.confirmed ? bar(g) : ''}</div>${g.problems ? chip(plural(g.problems, 'problema', 'problemas'), BAD) : ''}<span class="ab-n">${g.confirmed ? amount(g.confirmed, g.measure) : `<span style="color:${OFF}">${amount(g.forecast, g.measure)}</span>`}</span></button>`; }).join('') || none()
        : orders.map(o => { const bad = o.lines.filter(l => l.shortage || l.status === 'Substituição solicitada').length, done = o.lines.filter(l => ['Separado', 'Entregue', 'Saiu do pedido'].includes(l.status)).length;
          return `<button type="button" class="ab-row" onclick="FruviAbast.order('${js(o.id)}')"><div class="min-w-0 flex-1"><b>${esc(o.customer)}</b><small>${esc(o.slot)} · ${plural(o.lines.length, 'item', 'itens')} · ${o.wait ? WAITS[o.wait] : o.stage === 3 ? 'entregue' : `${done} de ${o.lines.length} separados`}</small></div>${bad ? chip(plural(bad, 'problema', 'problemas'), BAD) : ''}<span class="text-[12px] text-zinc-500 ab-hide">${esc(o.id)}</span></button>`; }).join('') || none()}</section></div>`;
  }
  const none = () => '<div class="text-[13px] text-zinc-400 py-8 text-center">Nenhum pedido neste dia.</div>';

  function group(i) {
    const g = A.demand.groups[i]; A.modal = {};
    const cell = (l, v) => `<div><span>${l}</span><b>${v}</b></div>`, u = n => amount(n, g.measure);
    pop(g.name, `<div class="ab-dl">${cell('Vendido e confirmado', u(g.confirmed))}${g.own ? cell('Do estoque próprio', u(g.own)) : ''}${cell('Já pedido', u(g.asked))}${cell('Falta pedir', u(g.missing))}${cell('Separado', u(g.separated))}${cell('Entregue', u(g.delivered))}${g.removed ? cell('Saiu por falta', u(g.removed)) : ''}</div>
      ${g.forecast ? `<div class="fk-sec"><div class="fk-title mb-2">Previsto, ainda não conta</div><div class="ab-dl">${g.waitingPix ? cell('Pix esperando', u(g.waitingPix)) : ''}${g.waitingCard ? cell('Cartão em análise', u(g.waitingCard)) : ''}${g.waitingCash ? cell('Falta aceitar', u(g.waitingCash)) : ''}</div></div>` : ''}
      ${g.pieces.length ? `<div class="text-[13px] text-zinc-300">Como foi vendido: ${esc(g.pieces.map(p => `${p.quantity} × ${p.label}`).join(', '))}</div>` : ''}
      ${g.money ? `<div class="fk-sec"><div class="ab-dl">${cell('Custo previsto', brl(g.money.expected))}${cell('Custo conferido', brl(g.money.confirmed))}${cell('Diferença do custo', g.money.impact ? brl(g.money.impact) : '—')}${cell('Vendas', brl(g.money.revenue))}${cell('Sobra do produto', brl(g.money.margin))}</div></div>` : ''}
      <div><div class="fk-title mb-1">Pedidos que compõem</div>${g.orders.map(o => `<button type="button" class="ab-row" onclick="FruviAbast.order('${js(o.id)}')"><div class="min-w-0 flex-1"><b>${esc(o.customer)} · ${o.quantity} × ${esc(o.label)}</b><small>${esc(o.id)}${o.wait ? ' · ' + WAITS[o.wait] : ''}</small></div>${chip(o.status, LINE[o.status] || OFF)}</button>`).join('')}</div>`);
  }
  const find = id => A.demand.orders.find(o => o.id === id);
  const editable = o => !o.wait && (o.stage === -1 || o.stage === 0);
  function order(id) {
    const o = find(id); if (!o) return close();
    A.modal = { order: id };
    const mine = A.demand.changes.filter(c => c.orderId === id);
    pop(o.customer, `<div class="text-[13px] text-zinc-400">${esc(o.id)} · ${esc(o.slot)}${o.wait ? ' · ' + WAITS[o.wait] : ''}${o.note ? `<br>${esc(o.note)}` : ''}</div>
      <div>${o.lines.map(l => { const c = mine.find(x => x.lineId === l.id && x.status === 'proposed');
        return `<div class="ab-row ab-wrap">${photo(l.productId)}<div class="min-w-0 flex-1" style="min-width:150px"><b>${l.quantity} × ${esc(l.name)}</b><small>${esc([l.label, l.note, l.was && `era ${l.was}`, l.shortage?.availableQuantity && `tem ${l.shortage.availableQuantity}`].filter(Boolean).join(' · '))}</small></div>${chip(l.status, LINE[l.status] || OFF)}
          ${c || l.shortage || (editable(o) && l.status !== 'Saiu do pedido') ? `<div class="ab-act">${c ? btn('Resposta do cliente', `FruviAbast.answer(${c.id})`, 'lg-btn-primary lg-btn-sm') : l.shortage ? btn('Resolver', `FruviAbast.solve('${js(id)}',${l.id})`, 'lg-btn-primary lg-btn-sm') : btn('Faltou', `FruviAbast.miss('${js(id)}',${l.id})`)}</div>` : ''}</div>`; }).join('')}</div>
      ${mine.length ? `<div><div class="fk-title mb-1">Mudanças neste pedido</div>${mine.map(c => `<div class="ab-row"><div class="min-w-0 flex-1"><b style="white-space:normal">${esc(changeText(c))}</b><small>${esc([{ proposed: 'esperando o cliente', applied: 'valendo', refused: 'cliente não quis', cancelled: 'proposta retirada' }[c.status], c.refund ? `volta ${brl(c.refund)}` : '', c.absorbed ? `Fruvi cobre ${brl(c.absorbed)}` : '', c.marginBefore != null && c.marginAfter != null ? `sobra ${brl(c.marginBefore)} → ${brl(c.marginAfter)}` : '', c.answeredBy && { app: 'respondeu na loja', whatsapp: 'respondeu no WhatsApp', phone: 'respondeu por telefone', team: c.answeredBy }[c.channel], c.answerNote].filter(Boolean).join(' · '))}</small>${c.marginAfter < 0 && ['proposed', 'applied'].includes(c.status) ? `<small style="color:#FCD34D">Com esta troca, o item dá prejuízo de ${brl(-c.marginAfter)}.</small>` : ''}</div></div>`).join('')}</div>` : ''}`);
  }
  const changeText = c => c.kind === 'reduce' ? `${c.from.name}: vão ${c.to.quantity} de ${c.from.quantity}` : `${c.from.quantity} × ${c.from.name} por ${c.to.quantity} × ${c.to.name} (${c.to.label})`;
  function miss(id, lineId) {
    const l = find(id).lines.find(x => x.id === lineId);
    A.modal = { order: id };
    pop('O que houve?', `<div class="text-[13.5px] text-zinc-300">${l.quantity} × ${esc(l.name)} · ${esc(l.label)}</div>
      ${field('Motivo', select('abWhy', [['Acabou', 'Acabou'], ...(l.quantity > 1 ? [['Tem menos que o pedido', 'Tem menos que o pedido']] : []), ['Não está bom', 'Problema de qualidade']], 'Acabou', 'Motivo', "document.getElementById('abHas').hidden=this.value!=='Tem menos que o pedido'"))}
      <div id="abHas" hidden>${field(`Quantos dá para mandar (de ${l.quantity})`, `<input id="abQty" type="number" min="1" max="${l.quantity - 1}" class="fk-in">`)}</div>`,
      btn('Voltar', `FruviAbast.order('${js(id)}')`) + btn('Registrar falta', `FruviAbast.missSave('${js(id)}',${lineId})`, 'lg-btn-primary'), 1);
  }
  const backTo = id => async () => { await load('demand', '/api/demand?day=' + A.day, true); if (A.modal) order(id); };
  function solve(id, lineId) {
    const l = find(id).lines.find(x => x.id === lineId), f = l.shortage;
    A.modal = { order: id, line: l, pick: null };
    pop('Resolver a falta', `<div class="text-[13.5px] text-zinc-300">${l.quantity} × ${esc(l.name)} · ${esc(f.reason)}${f.availableQuantity ? `, tem ${f.availableQuantity}` : ''}</div>
      ${l.quantity > 1 ? `<div class="fk-sec"><div class="fk-title mb-1">Mandar menos</div><div class="fk-help mb-3">O cliente recebe de volta a parte que não vai.</div><div class="flex gap-2"><input id="abLess" type="number" min="1" max="${l.quantity - 1}" class="fk-in" style="max-width:110px" aria-label="Quantos vão" value="${f.availableQuantity || l.quantity - 1}">${btn(`Mandar esta quantidade`, `FruviAbast.reduce(${f.id},'${js(id)}')`)}</div></div>` : ''}
      ${l.was ? '' : `<div class="fk-sec"><div class="fk-title mb-1">Trocar por outro</div><div class="fk-help mb-3">Só vale depois que o cliente aceitar. Se for mais caro, a Fruvi cobre a diferença.</div>${btn('Escolher o produto', `FruviAbast.swap('${js(id)}',${lineId})`)}</div>`}
      <div class="fk-sec"><div class="fk-title mb-1">Tirar do pedido</div><div class="fk-help mb-3">O valor pago pelo item volta para o cliente.</div>${btn('Tirar o item', `FruviAbast.drop(${f.id},'tirar','${js(id)}')`)}</div>`,
      btn('Achei, não falta mais', `FruviAbast.drop(${f.id},'manter','${js(id)}')`) + btn('Voltar', `FruviAbast.order('${js(id)}')`));
  }
  function swap(id, lineId) {
    const l = find(id).lines.find(x => x.id === lineId), cat = state.products.find(p => p.id === l.productId)?.cat;
    const list = state.products.filter(p => p.active && p.stock !== 0 && !p.consult && p.id !== l.productId).sort((a, b) => (b.cat === cat) - (a.cat === cat) || a.name.localeCompare(b.name, 'pt-BR'));
    A.modal = { order: id };
    pop('Trocar por outro', `<div class="text-[13.5px] text-zinc-300">No lugar de ${l.quantity} × ${esc(l.name)} · ${esc(l.label)}</div>
      ${field('Produto', select('abProd', [['', 'Escolher…'], ...list.map(p => [p.id, `${p.name} · ${formatBRL(p.price)}`])], '', 'Produto', 'FruviAbast.portions(this.value)'))}
      <div class="grid grid-cols-2 gap-3"><div id="abPortBox">${field('Porção', select('abPort', [['', 'Escolha o produto']], '', 'Porção'))}</div>${field('Quantidade', `<input id="abQty" type="number" min="1" max="99" value="${l.quantity}" class="fk-in">`)}</div>`,
      btn('Voltar', `FruviAbast.order('${js(id)}')`) + btn('Propor ao cliente', `FruviAbast.swapSave('${js(id)}',${lineId})`, 'lg-btn-primary'), 1);
  }
  function portions(pid) {
    const p = state.products.find(x => x.id === pid);
    document.getElementById('abPortBox').innerHTML = field('Porção', select('abPort', p ? getProductPortions(p).filter(x => x.id !== 'kg').map(x => [x.label, x.label]) : [['', 'Escolha o produto']], p?.unit || '', 'Porção'));
  }
  function answer(id) {
    const c = A.demand.changes.find(x => x.id === id);
    A.modal = { order: c.orderId };
    pop('Resposta do cliente', `<div class="text-[14px] text-white">${esc(changeText(c))}</div><div class="text-[13px] text-zinc-300">${c.refund ? `Volta ${brl(c.refund)} para o cliente.` : c.absorbed ? `Custa ${brl(c.absorbed)} a mais: a Fruvi cobre, o cliente não paga nada.` : 'O valor não muda.'} Ele também pode responder na própria loja, na tela do pedido.</div>
      ${field('Por onde ele respondeu', select('abCh', [['whatsapp', 'WhatsApp'], ['phone', 'Telefone']], 'whatsapp', 'Canal'))}${field('O que ele disse', '<input id="abNote" class="fk-in" maxlength="300" placeholder="Ex.: pode trocar">')}`,
      btn('Retirar a proposta', `FruviAbast.withdraw(${id},'${js(c.orderId)}')`) + btn('Não quis', `FruviAbast.answerSave(${id},false,'${js(c.orderId)}')`) + btn('Aceitou', `FruviAbast.answerSave(${id},true,'${js(c.orderId)}')`, 'lg-btn-primary'), 1);
  }

  /* ---------- lista do fornecedor ---------- */
  async function list(id) { try { sheet(await api('/api/demand/lists/' + id)); } catch (e) { showOsToast(e.message); } }
  function sheet(s) {
    A.modal = { sheet: s };
    const rows = (l, sign) => l.map(t => `<div class="ab-row"><div class="min-w-0 flex-1"><b>${esc(t.name)}</b><small>${esc(t.pieces)}</small></div><span class="ab-n">${sign}${esc(t.amount)}</span></div>`).join('');
    pop(`Lista ${s.number} · ${br(s.day)}`, `${s.number > 1 ? '<div class="text-[13px] text-zinc-300">Só o que mudou desde a lista anterior. O que já foi pedido não se repete.</div>' : ''}
      ${s.totals.length ? `<div>${rows(s.totals, '')}</div>` : ''}${s.remove.length ? `<div><div class="fk-title mb-1">Não separar mais</div>${rows(s.remove, '−')}</div>` : ''}
      <details><summary class="text-[13px] text-zinc-300 cursor-pointer py-1">Por pedido (${s.orders.length})</summary><div class="mt-2">${s.orders.map(o => `<div class="ab-row"><div class="min-w-0 flex-1"><b>${esc(o.customer)} · ${esc(o.slot)}</b><small>${esc(o.items.map(i => `${i.quantity} × ${i.name} ${i.label}`).join(', '))}</small></div></div>`).join('')}</div></details>
      <div><div class="fk-title mb-2">Mensagem para o WhatsApp</div><div class="ab-msg">${esc(s.message)}</div></div>`,
      `${s.status !== 'void' ? btn('Anular', `FruviAbast.voidList(${s.id})`) : ''}${btn('Planilha', `FruviAbast.csv(${s.id})`)}${btn('Imprimir', 'FruviAbast.print()')}${btn('Copiar mensagem', 'FruviAbast.copy()')}${s.status === 'open' ? btn('Já enviei', `FruviAbast.sent(${s.id})`, 'lg-btn-primary') : ''}`);
  }
  async function csv(id) {
    try {
      const a = document.createElement('a'), s = A.modal.sheet;
      a.href = URL.createObjectURL(await api(`/api/demand/lists/${id}/csv`, 'GET', null, true)); a.download = `fruvi-${s.day}-lista-${s.number}.csv`; a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 5000);
    } catch (e) { popError(e.message); }
  }
  function print() {
    const s = A.modal.sheet, w = window.open('', '_blank');
    if (!w) return popError('O navegador bloqueou a janela de impressão.');
    const table = (l, mark) => `<table>${l.map(t => `<tr><td>${mark}</td><td><b>${esc(t.name)}</b><br><small>${esc(t.pieces)}</small></td><td class="n">${esc(t.amount)}</td></tr>`).join('')}</table>`;
    w.document.write(`<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><title>Fruvi · lista ${s.number} · ${br(s.day)}</title><style>body{font:14px/1.45 Arial,sans-serif;color:#111;margin:28px;max-width:760px}h1{font-size:20px;margin:0}h2{font-size:15px;margin:24px 0 6px}table{width:100%;border-collapse:collapse}td{padding:8px 6px;border-bottom:1px solid #ccc;vertical-align:top}td:first-child{width:24px;font-size:18px}.n{text-align:right;white-space:nowrap;font-weight:700;font-size:16px}small{color:#555}.p{break-inside:avoid;border-bottom:1px solid #ccc;padding:8px 0}</style></head><body>
      <h1>Fruvi · entrega de ${br(s.day)}</h1><div>Lista ${s.number}${s.number > 1 ? ' · só o que mudou desde a anterior' : ''}</div>${s.totals.length ? `<h2>Separar</h2>${table(s.totals, '☐')}` : ''}${s.remove.length ? `<h2>Não separar mais</h2>${table(s.remove, '✕')}` : ''}
      ${s.orders.length ? `<h2>Por pedido</h2>${s.orders.map(o => `<div class="p"><b>${esc(o.customer)}</b> · ${esc(o.slot)} · ${esc(o.id)}<br>${o.items.map(i => `☐ ${i.quantity} × ${esc(i.name)} ${esc(i.label)}`).join('<br>')}</div>`).join('')}` : ''}</body></html>`);
    w.document.close(); w.focus(); setTimeout(() => w.print(), 250);
  }

  /* ---------- pago depois do prazo ---------- */
  function reopen(id, problems, coupon) {
    const l = A.late.find(x => x.orderId === id); A.modal = { late: id };
    const old = l.day < today();
    pop('Refazer o pedido', `${problems ? `<div class="ab-bad">${problems.map(esc).join('<br>')}</div>` : ''}<div class="text-[13.5px] text-zinc-300">${esc(l.customer)} pagou ${brl(l.amount)} depois do prazo. O pedido volta com os mesmos itens e o mesmo valor, se ainda houver vaga e produto. Combine o dia com o cliente antes.</div>
      <div class="grid grid-cols-2 gap-3">${field('Dia da entrega', `<input id="abDay" type="date" class="fk-in" value="${old ? '' : esc(l.day)}">`)}${field('Horário', select('abSl', (state.deliverySlots || []).length ? state.deliverySlots.map(s => [s.id, s.label]) : [[l.slotId, l.window.split('·').pop().trim()]], l.slotId, 'Horário'))}</div>`,
      btn('Voltar', 'FruviAbast.close()') + (coupon ? btn('Refazer mantendo o desconto', `FruviAbast.reopenSave('${js(id)}',true)`, 'lg-btn-primary') : btn('Refazer', `FruviAbast.reopenSave('${js(id)}',false)`, 'lg-btn-primary')), 1);
  }
  async function reopenSave(id, acceptCoupon) {
    if (A.busy) return; A.busy = true;
    const body = { day: val('abDay'), slot: val('abSl'), acceptCoupon };
    try { await api(`/api/orders/${encodeURIComponent(id)}/reopen`, 'POST', body); A.busy = false; close(); showOsToast('Pedido refeito'); reload(); }
    catch (e) { A.busy = false; if (e.data?.problems?.length) reopen(id, e.data.problems, e.data.code === 'coupon'); else popError(e.message); const d = document.getElementById('abDay'); if (d) d.value = body.day; }
  }

  window.FruviAbast = {
    stock, demand, close, mode, edit, history, save, group, order, miss, solve, swap, portions, answer, list, csv, print, reopen, reopenSave,
    set(k, v, quiet) { A.modal[k] = v; if (!quiet) drawEdit(); },
    modeSave: m => send('/api/supply/mode', 'PUT', { mode: m, confirm: true }, m === 'on_demand' ? 'Loja vendendo sob demanda' : 'Loja usando as contagens'),
    check: (id, decision) => send('/api/supply/checks/' + id, 'POST', { decision }, 'Conferido'),
    find(v) { A.q = v; redraw(); const el = document.getElementById('abFind'); if (el && document.activeElement !== el) { el.focus(); el.setSelectionRange(v.length, v.length); } },
    only(k) { A.filter = k; redraw(); },
    toggle(id) { A.sel.has(id) ? A.sel.delete(id) : A.sel.add(id); redraw(); },
    pick(all) { if (all) { const q = plain(A.q); A.stock.products.filter(p => (A.filter === 'all' || stateOf(p) === A.filter) && (!q || plain(p.name).includes(q))).forEach(p => A.sel.add(p.id)); } else A.sel.clear(); redraw(); },
    go(d) { A.day = d; A.slot = ''; A.at.demand = 0; redraw(); },
    see(v) { A.view = v; redraw(); }, bySlot(v) { A.slot = v; redraw(); },
    make: id => send('/api/demand/lists', 'POST', { day: A.day, supplierId: id }, 'Lista pronta', sheet),
    sent: id => send(`/api/demand/lists/${id}/status`, 'POST', { status: 'sent' }, 'Marcada como enviada'),
    voidList: id => send(`/api/demand/lists/${id}/status`, 'POST', { status: 'void' }, 'Lista anulada'),
    copy() { navigator.clipboard.writeText(A.modal.sheet.message).then(() => showOsToast('Mensagem copiada'), () => popError('Não deu para copiar. Selecione o texto e copie.')); },
    missSave: (id, lineId) => send(`/api/team/orders/${encodeURIComponent(id)}/shortages`, 'POST', { lineId, reason: val('abWhy'), available: val('abWhy') === 'Tem menos que o pedido' ? Number(val('abQty')) || null : null }, 'Falta registrada', backTo(id)),
    reduce: (f, id) => send(`/api/team/faltas/${f}/diminuir`, 'POST', { quantity: Number(val('abLess')) || 0 }, 'Quantidade ajustada', backTo(id)),
    drop: (f, acao, id) => send('/api/team/faltas/' + f, 'POST', { acao }, acao === 'tirar' ? 'Item tirado do pedido' : 'Falta desfeita', backTo(id)),
    swapSave(id, lineId) { if (!val('abProd')) return popError('Escolha o produto.'); send(`/api/team/orders/${encodeURIComponent(id)}/changes`, 'POST', { lineId, productId: val('abProd'), label: val('abPort'), quantity: Number(val('abQty')) || 0, reason: 'Em falta' }, 'Proposta criada', backTo(id)); },
    answerSave: (id, accept, orderId) => send(`/api/team/changes/${id}/answer`, 'POST', { accept, channel: val('abCh'), note: val('abNote') }, 'Resposta registrada', backTo(orderId)),
    withdraw: (id, orderId) => send(`/api/team/changes/${id}/withdraw`, 'POST', null, 'Proposta retirada', backTo(orderId))
  };
})();
