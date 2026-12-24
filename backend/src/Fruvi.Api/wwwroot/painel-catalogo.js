/* Fruvi OS · Catálogo: cadastro, completude, categorias, fotos e ficha do produto.
   Carregado só pelo painel. Nada daqui vai para a loja do cliente. */
(function () {
  const C = {
    rows: null, images: null, cats: null, searches: null, queries: null, unmatched: null, ficha: {}, open: {},
    tab: 'qualidade', filter: 'all', q: '', gfilter: 'todas', gq: '', view: 'fotos', loading: {}, at: {}, error: '', denied: false,
    draft: {}, modal: null
  };
  // o painel redesenha sozinho: o que foi digitado precisa sobreviver
  const remember = e => { const t = e.target; if (t.id && t.id.startsWith('fc')) C.draft[t.id] = t.type === 'checkbox' ? t.checked : t.value; };
  document.addEventListener('input', remember, true);
  document.addEventListener('change', remember, true);
  const val = id => (document.getElementById(id)?.value ?? C.draft[id] ?? '').trim();
  const forget = prefix => Object.keys(C.draft).filter(k => k.startsWith(prefix)).forEach(k => delete C.draft[k]);

  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const js = v => esc(String(v ?? '').replace(/\\/g, '\\\\').replace(/'/g, "\\'"));
  const brl = v => v == null ? '—' : Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  const when = v => v ? new Date(/Z|[+-]\d\d:\d\d$/.test(v) ? v : v + 'Z').toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' }) : '';
  const COLOR = { ok: '#A1CC29', warn: '#FBBE24', bad: '#DE5752', off: '#A1A1AA' };
  const STATE_COLOR = { active: COLOR.ok, unavailable: COLOR.warn, ready: COLOR.ok, review: COLOR.warn, waiting_image: COLOR.warn, draft: COLOR.off, paused: COLOR.off, archived: COLOR.off };
  const IMG_STATUS = { approved: ['Aprovada', COLOR.ok], pending: ['Sem aprovação', COLOR.warn], rejected: ['Rejeitada', COLOR.bad], missing: ['Sem foto', COLOR.bad] };
  const chip = (text, color) => `<span class="inline-flex items-center h-[21px] px-2 rounded-full text-[10.5px] font-semibold whitespace-nowrap" style="background:${color}22;color:${color};">${esc(text)}</span>`;
  const note = text => `<div class="text-[12px] text-zinc-500">${esc(text)}</div>`;
  const panel = html => `<div class="os-glass rounded-[22px] p-5 space-y-3">${html}</div>`;
  const input = (id, value, extra = '') => `<input id="${id}" value="${esc(C.draft[id] ?? value ?? '')}" ${extra} class="fk-in">`;
  const select = (id, options, value, extra = '') => `<select id="${id}" ${extra} class="fk-in">${options.map(([v, l]) => `<option value="${esc(v)}" ${String(C.draft[id] ?? value ?? '') === String(v) ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const field = (label, html) => `<label class="block min-w-0"><span class="text-[12px] text-zinc-400 block mb-1.5">${esc(label)}</span>${html}</label>`;
  const count24 = text => `<span class="h-[24px] px-2.5 rounded-full text-[11.5px] font-medium lg-chip text-zinc-300 tabular-nums">${text}</span>`;
  // busca e filtros no mesmo desenho da Tabela de preços
  const searchBox = (id, value, call, hint) => `<div class="relative flex-1 min-w-[200px]">
    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" class="absolute left-3.5 top-1/2 -translate-y-1/2 text-zinc-400 pointer-events-none"><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/></svg>
    <input id="${id}" value="${esc(value)}" oninput="${call}" placeholder="${hint}" class="w-full h-[34px] pl-9 pr-4 rounded-full lg-cost-box text-xs text-white placeholder-zinc-400 outline-none"></div>`;
  const filterBtn = (label, n, on, call) => `<button type="button" onclick="${call}" class="lg-btn-glass ${on ? 'active' : ''}"><span>${label}</span><span class="${on ? 'text-zinc-600' : 'text-zinc-400'} tabular-nums">${n}</span></button>`;
  const switcher = (id, on, label) => `<label class="inline-flex items-center gap-2 text-[12px] text-zinc-300 cursor-pointer"><input type="checkbox" class="fk-switch" id="${esc(id)}" ${on ? 'checked' : ''}>${label}</label>`;
  const btn = (label, onclick, cls = 'lg-btn-glass lg-btn-sm') => `<button type="button" class="${cls}" onclick="${onclick}">${esc(label)}</button>`;

  async function api(path, method = 'GET', body) {
    let token = window.FruviApi?.token || '';
    try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
    const res = await fetch((window.FRUVI_API_BASE || '') + path, {
      method, cache: 'no-store', body: body ? JSON.stringify(body) : undefined,
      headers: { Authorization: 'Bearer ' + token, ...(body ? { 'Content-Type': 'application/json' } : {}) }
    });
    const data = res.status === 204 ? {} : await res.json().catch(() => ({}));
    if (!res.ok) throw Object.assign(new Error(data.error || ('Erro ' + res.status)), { status: res.status });
    return data;
  }

  const redraw = () => {
    if (state.osTab === 'gallery' || (state.osTab === 'products' && state.osProdView === 'cadastro')) renderDashboard();
  };
  function fetchInto(key, path, force) {
    if (C.loading[key] || C.denied || (!force && C[key] && Date.now() - C.at[key] < 30000)) return;
    C.loading[key] = true;
    api(path).then(d => { C[key] = d; C.error = ''; })
      .catch(e => { if (e.status === 403) C.denied = true; else C.error = e.message; })
      .finally(() => { C.loading[key] = false; C.at[key] = Date.now(); redraw(); });
  }
  const stale = () => { C.at = {}; };

  // foto do app: o arquivo já está no painel; enviada: versão leve do servidor
  function src(key, width = 600) {
    const image = C.images?.images.find(i => i.key === key);
    if (image?.origin === 'upload') return `${window.FRUVI_API_BASE || ''}${image.url}?w=${width}`;
    return (typeof IMG !== 'undefined' && IMG[key]) || '';
  }
  const thumb = (key, cls, width = 240) => {
    const url = src(key, width);
    return url ? `<img src="${url}" loading="lazy" decoding="async" alt="" class="${cls}">`
      : `<div class="${cls} flex items-center justify-center text-[10px] text-zinc-500 border border-dashed border-white/15">sem foto</div>`;
  };

  // muda no servidor e recarrega o catálogo e a loja/painel
  async function change(run, done) {
    try {
      await run();
      if (done) showOsToast(done);
      stale();
      await window.FruviApi?.bootstrap?.();
      fetchInto('rows', '/api/catalog/products', true);
      fetchInto('images', '/api/catalog/images', true);
      if (state.osDrawer?.type === 'product' && state.osDrawer.id) loadFicha(state.osDrawer.id);
      redraw();
      return true;
    } catch (e) { showOsToast(e.message); return false; }
  }

  /* ---------- aba Cadastro ---------- */
  const TABS = [['qualidade', 'Completude'], ['rapido', 'Cadastro rápido'], ['categorias', 'Categorias'], ['buscas', 'Buscas sem resultado'], ['ilustrador', 'Fotos a fazer']];
  const FILTERS = [['all', 'Todos'], ['required', 'Falta obrigatório'],
    ['draft', 'Em preparação'], ['paused', 'Pausados'], ['archived', 'Arquivados']];
  const matches = (r, f) => f === 'all' ? r.state !== 'archived'
    : f === 'required' ? r.missingRequired > 0 && r.state !== 'archived'
    : ITEMS.some(i => i[0] === f) ? r.pending.some(p => p.key === f) && r.state !== 'archived'
    : f === 'draft' ? ['draft', 'waiting_image', 'review', 'ready'].includes(r.state) : r.state === f;

  // os 10 itens da completude (iguais aos do servidor, CatalogQuality.cs) em palavras simples
  const ITEMS = [
    ['name', 'Nome', 'Escreva o nome que o cliente vai ver.'],
    ['category', 'Categoria', 'Escolha em qual parte da loja ele aparece.'],
    ['unit', 'Unidade de venda', 'Diga se vende por kg, unidade, bandeja ou caixa.'],
    ['price', 'Preço', 'Sem preço o produto não pode ir para a loja.'],
    ['availability', 'Publicado', 'Ainda é rascunho. Confira e publique pela ficha.'],
    ['image', 'Foto aprovada', 'Abra a foto, veja se é mesmo este produto e toque em Aprovar.'],
    ['description', 'Descrição', 'Uma frase sobre sabor, uso ou ponto da fruta.'],
    ['presentation', 'Apresentação', ''],
    ['cost', 'Custo', 'Sem custo não dá para calcular quanto sobra.'],
    ['supplier', 'Fornecedor', 'Diga de quem a Fruvi compra.']];
  const howTo = (r, key) => key !== 'presentation' ? ITEMS.find(i => i[0] === key)[2]
    : /kg/i.test(r.unit) ? 'Diga como o quilo chega ao cliente. Ex.: “a granel, unidades soltas”.' : 'Diga como a unidade chega ao cliente. Ex.: “unidade inteira”, “maço”.';
  function checklist(r, inFicha) {
    const missing = new Map(r.pending.map(p => [p.key, p]));
    const hidden = (100 - r.percent) / 10 - r.pending.length;
    const rows = ITEMS.map(([key, label]) => {
      const p = missing.get(key);
      if (!p) return '';
      const action = key === 'image' ? (r.imageKey ? btn('Ver foto', `FruviCatalogo.view('${js(r.imageKey)}')`) : btn('Escolher foto', "setOsTab('gallery'); state.osGalleryView='conferencia'; renderDashboard()"))
        : inFicha ? '' : btn('Preencher', `FruviCatalogo.fill('${js(r.id)}')`);
      return `<div class="flex items-center gap-3 py-2 border-b border-white/[0.06]"><span class="min-w-0 flex-1"><span class="block text-[12.5px] font-semibold text-white">${p.required ? '' : '+10% · '}${label}${p.required ? ' <span class="text-amber-300">obrigatório</span>' : ''}</span>
        <span class="block text-[11.5px] text-zinc-400">${howTo(r, key)}</span></span>${action}</div>`;
    }).join('');
    const done = ITEMS.filter(([key]) => !missing.has(key)).map(i => i[1]);
    return `<div class="${inFicha ? 'fk-sec' : 'fk-sec mx-4 mb-4'}">
      <div class="fk-title mb-1">${r.percent === 100 ? 'Tudo preenchido.' : `Faltam ${(100 - r.percent) / 10} de 10 itens para chegar a 100%:`}</div>${rows}
      ${hidden > 0 ? '<div class="text-[11.5px] text-zinc-400 py-2">Falta informação de compra. Só quem pode ver custos preenche.</div>' : ''}
      ${hidden > 0 ? '' : `<div class="text-[11.5px] text-zinc-500 pt-2">Já está certo: ${done.join(', ').toLowerCase()}.</div>`}</div>`;
  }

  const bar = r => `<span class="block h-[6px] w-[92px] rounded-full bg-white/10 overflow-hidden"><span class="block h-full rounded-full" style="width:${r.percent}%;background:${r.percent >= 90 ? COLOR.ok : r.percent >= 60 ? COLOR.warn : COLOR.bad}"></span></span>`;
  const listHtml = () => {
    const q = C.q.trim().toLowerCase();
    const list = (C.rows || []).filter(r => matches(r, C.filter) && (!q || r.name.toLowerCase().includes(q)));
    if (!list.length) return `<div class="p-8 text-center text-[13px] text-zinc-500">Nenhum produto neste filtro.</div>`;
    return `<div class="hidden @3xl:grid grid-cols-[minmax(0,1.5fr)_minmax(0,.9fr)_minmax(0,1.3fr)_190px] gap-3 px-4 py-3 text-[11px] font-semibold uppercase tracking-[0.08em] text-zinc-400 bg-white/[0.025]"><span>Produto</span><span>Situação</span><span>O que falta</span><span>Pronto</span></div>`
      + list.slice(0, 150).map(r => `<div class="lg-row">
      <div class="grid grid-cols-[minmax(0,1fr)_auto] @3xl:grid-cols-[minmax(0,1.5fr)_minmax(0,.9fr)_minmax(0,1.3fr)_190px] gap-3 items-center px-4 py-[9px]">
        <button type="button" onclick="FruviCatalogo.openProduct('${js(r.id)}')" aria-label="Editar ${esc(r.name)}" class="flex items-center gap-3 min-w-0 text-left cursor-pointer">${thumb(r.imageKey, 'w-[42px] h-[42px] rounded-[12px] object-cover shrink-0 border border-white/10')}
          <div class="min-w-0"><div class="text-[14px] font-semibold text-white truncate">${esc(r.name)}</div><div class="text-[11.5px] text-zinc-400 mt-0.5">${esc(r.unit)}<span class="@3xl:hidden"> · ${esc(r.stateLabel)}</span></div></div></button>
        <div class="hidden @3xl:block">${chip(r.stateLabel, STATE_COLOR[r.state])}</div>
        <div class="hidden @3xl:block text-[12px] text-zinc-400 leading-snug">${r.pending.length ? r.pending.map(p => `<span class="${p.required ? 'text-amber-300' : ''}">${esc(p.label)}</span>`).join(', ') : r.percent === 100 ? 'Nada' : 'informação de compra'}</div>
        <div class="flex items-center justify-end @3xl:justify-between gap-2.5">
          <button type="button" onclick="FruviCatalogo.why('${js(r.id)}')" aria-expanded="${!!C.open['why:' + r.id]}" aria-label="O que falta em ${esc(r.name)}" class="cursor-pointer text-left"><span class="flex items-center gap-1.5 text-[13px] font-semibold tabular-nums text-white mb-1.5">${r.percent}%${r.percent < 100 ? `<span class="inline-flex items-center justify-center w-[19px] h-[19px] rounded-full text-[11px] ${C.open['why:' + r.id] ? 'lg-pill-red' : 'lg-chip text-zinc-200'}">?</span>` : ''}</span>${bar(r)}</button>
          <button type="button" onclick="FruviCatalogo.openProduct('${js(r.id)}')" class="lg-btn-glass lg-btn-sm max-sm:!hidden">Editar</button></div>
      </div>${C.open['why:' + r.id] ? checklist(r) : ''}</div>`).join('') + (list.length > 150 ? `<div class="p-4">${note(`Mostrando 150 de ${list.length}. Use a busca.`)}</div>` : '');
  };

  function explain(live) {
    const top = ITEMS.map(([key, label]) => [key, label, live.filter(r => r.pending.some(p => p.key === key)).length]).filter(x => x[2] > 0).sort((a, b) => b[2] - a[2]).slice(0, 3);
    const average = live.length ? Math.round(live.reduce((n, r) => n + r.percent, 0) / live.length) : 0;
    return `<div class="os-glass rounded-[22px] px-5 py-4 flex flex-wrap items-center justify-between gap-4">
      <div class="flex items-center gap-4 min-w-0 flex-1 basis-[320px]">
        <svg width="62" height="62" viewBox="0 0 36 36" class="shrink-0" role="img" aria-label="Cadastro ${average}% pronto"><circle cx="18" cy="18" r="15" fill="none" stroke="rgba(255,255,255,.1)" stroke-width="3.6"/><circle cx="18" cy="18" r="15" fill="none" stroke="${COLOR.ok}" stroke-width="3.6" stroke-linecap="round" stroke-dasharray="${average * .9425} 94.25" transform="rotate(-90 18 18)"/><text x="18" y="21" text-anchor="middle" font-size="8.6" font-weight="600" fill="#fff">${average}%</text></svg>
        <div class="min-w-0"><div class="text-[14px] font-semibold text-white">O que é essa porcentagem?</div>
          <div class="text-xs text-zinc-400 mt-0.5 leading-relaxed">É quanto do cadastro está pronto: 10 itens, 10% cada. Toque no <b class="text-white">?</b> para ver o que falta e resolver. Produto incompleto continua vendendo.</div></div></div>
      ${top.length ? `<div><div class="text-xs text-zinc-400 mb-2">O que mais falta</div><div class="flex flex-wrap gap-1.5">${top.map(([key, label, n]) => filterBtn(label, n, C.filter === key, `FruviCatalogo.set('filter','${C.filter === key ? 'all' : key}')`)).join('')}</div></div>` : ''}</div>`;
  }

  function quality() {
    fetchInto('rows', '/api/catalog/products');
    fetchInto('images', '/api/catalog/images');
    if (!C.rows) return panel(note('Carregando…'));
    const live = C.rows.filter(r => r.state !== 'archived');
    const shown = FILTERS.map(([k, l]) => [k, l, C.rows.filter(r => matches(r, k)).length]).filter(f => f[0] === 'all' || f[0] === C.filter || f[2] > 0);
    return `${explain(live)}
      <div class="flex flex-wrap items-center gap-2.5">${searchBox('fcBusca', C.q, 'FruviCatalogo.search(this.value)', 'Buscar produto...')}
        <div class="flex flex-wrap items-center gap-1.5">${shown.map(([k, l, n]) => filterBtn(l, n, C.filter === k, `FruviCatalogo.set('filter','${k}')`)).join('')}</div></div>
      <div id="fcLista" class="os-glass rounded-[22px] overflow-hidden">${listHtml()}</div>`;
  }

  function quick() {
    fetchInto('unmatched', '/api/catalog/unmatched');
    fetchInto('cats', '/api/catalog/categories');
    const cats = (C.cats || []).map(c => [c.key, c.name]);
    const lines = !C.unmatched ? note('Carregando…') : !C.unmatched.length ? note('Nenhuma linha de tabela esperando cadastro.')
      : C.unmatched.map(l => `<div class="fk-sec flex flex-wrap items-center justify-between gap-3" style="padding:13px 16px">
          <div class="min-w-0"><div class="text-[14px] font-semibold text-white">${esc(l.name)}</div>
          <div class="text-[11.5px] text-zinc-500">${esc(l.supplier)} · ${esc(l.unit)}${l.price != null ? ' · cotação ' + brl(l.price) : ''}</div></div>
          ${btn('Criar rascunho', `FruviCatalogo.draftLine(${l.listId},${l.lineId})`)}</div>`).join('');
    return panel(`<div class="fk-title">Da tabela do fornecedor</div>
        ${note('Nome, unidade, variedade e fornecedor já vêm preenchidos. O rascunho não aparece na loja até alguém publicar.')}${lines}`)
      + panel(`<div class="fk-title">Cadastro manual</div>
        <div class="grid grid-cols-1 @xl:grid-cols-3 gap-3.5">${field('Nome', input('fcNovoNome', '', 'placeholder="Ex.: Lichia"'))}${field('Unidade de venda', input('fcNovoUnidade', '1 kg'))}${field('Categoria', select('fcNovoCat', cats.length ? cats : [['outros', 'Outros']], 'outros'))}</div>
        ${btn('Criar rascunho', 'FruviCatalogo.draftManual()', 'lg-btn-primary')}`);
  }

  function categories() {
    fetchInto('cats', '/api/catalog/categories');
    fetchInto('images', '/api/catalog/images');
    if (!C.cats) return panel(note('Carregando…'));
    const keys = [['', 'Sem imagem'], ...(C.images?.images || []).map(i => [i.key, i.label.replace(/^cat(?=[A-Z])/, 'Capa: ')])];
    const parents = [['', 'Nenhuma (principal)'], ...C.cats.filter(c => !c.parentKey).map(c => [c.key, c.name])];
    return panel(`${note('Categoria oculta não aparece na loja; os produtos e vínculos continuam. A ordem menor aparece primeiro.')}
      ${C.cats.map(c => `<div class="fk-sec">
        <div class="flex flex-wrap items-center gap-3 mb-3.5">${thumb(c.imageKey, 'w-11 h-11 rounded-[12px] object-cover shrink-0 border border-white/10')}
          <div class="min-w-0 flex-1"><div class="fk-title truncate">${esc(c.name)}</div><div class="fk-help">${c.products} ${c.products === 1 ? 'produto' : 'produtos'}</div></div>
          <div class="flex flex-wrap items-center gap-4">${switcher('fcCatVis-' + c.key, C.draft['fcCatVis-' + c.key] ?? c.visible, 'Na loja')}${switcher('fcCatDest-' + c.key, C.draft['fcCatDest-' + c.key] ?? c.featured, 'Destaque')}${btn('Salvar', `FruviCatalogo.saveCategory('${js(c.key)}')`)}</div></div>
        <div class="grid grid-cols-2 @3xl:grid-cols-[1.4fr_90px_1.2fr_1.1fr] gap-3">
          ${field('Nome', input('fcCatNome-' + c.key, c.name))}${field('Ordem', input('fcCatOrdem-' + c.key, c.order, 'inputmode="numeric"'))}
          ${field('Imagem', select('fcCatImg-' + c.key, keys, c.imageKey))}${field('Dentro de', select('fcCatPai-' + c.key, parents.filter(p => p[0] !== c.key), c.parentKey))}</div></div>`).join('')}
      <div class="flex flex-wrap items-end gap-3 pt-2"><div class="flex-1 min-w-[200px]">${field('Nova categoria', input('fcCatNova', '', 'placeholder="Ex.: Castanhas"'))}</div>${btn('Adicionar', 'FruviCatalogo.newCategory()', 'lg-btn-primary')}</div>`);
  }

  function searches() {
    fetchInto('searches', '/api/catalog/searches');
    return panel(`${note('O que procuraram na loja e não acharam nos últimos 90 dias, só de quem autorizou a coleta. Se for outro nome de um produto, cadastre como apelido na ficha dele.')}
      ${!C.searches ? note('Carregando…') : !C.searches.length ? note('Nada registrado ainda.') : C.searches.map(s => `<div class="flex justify-between gap-2 py-1.5 border-b border-white/[0.06] text-[13px]"><span class="text-white">${esc(s.term)}</span><span class="text-zinc-500 tabular-nums">${s.count}× · ${when(s.lastAtUtc)}</span></div>`).join('')}`);
  }

  function illustrator() {
    fetchInto('queries', '/api/catalog/queries');
    if (!C.queries) return panel(note('Carregando…'));
    return panel(`<div class="flex flex-wrap items-center justify-between gap-2">${note('Lista de trabalho para quem produz as fotos. Nenhuma imagem é gerada automaticamente.')}${btn('Baixar inventário (CSV)', 'FruviCatalogo.csv()')}</div>
      ${C.queries.map(q => `<div class="fk-sec" style="padding:13px 16px">
        <button type="button" onclick="FruviCatalogo.toggle('${q.key}')" class="w-full flex items-center justify-between gap-2 cursor-pointer text-left"><span class="text-[13.5px] font-semibold text-white">${esc(q.question)}</span>${chip(String(q.items.length), q.items.length ? COLOR.warn : COLOR.ok)}</button>
        ${C.open[q.key] ? `<div class="pt-2 space-y-1">${q.items.slice(0, 80).map(i => `<div class="text-[12px] flex flex-wrap gap-x-2"><span class="text-zinc-200">${esc(i.name)}</span><span class="text-zinc-500">${esc(i.detail)}</span></div>`).join('') || note('Nada aqui.')}</div>` : ''}
      </div>`).join('')}`);
  }

  function central(toggle) {
    const body = C.denied ? panel(note('Seu acesso não inclui o catálogo.'))
      : ({ qualidade: quality, rapido: quick, categorias: categories, buscas: searches, ilustrador: illustrator })[C.tab]();
    return `<div class="space-y-4 anim-enter max-w-[1060px] mx-auto pb-8">
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex items-center gap-3"><h1 class="text-[22px] font-semibold tracking-[-0.02em] leading-tight text-white">Cadastro do catálogo</h1>${C.rows ? count24(`${C.rows.filter(r => r.state !== 'archived').length} produtos`) : ''}</div>
        <div class="flex flex-wrap items-center gap-2.5 max-w-full">${toggle}<button type="button" onclick="osOpenProdDrawer(null)" class="lg-btn-primary"><svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg><span>Produto</span></button></div></div>
      <div class="lg-seg max-w-full overflow-x-auto no-scrollbar">${TABS.map(([k, l]) => `<button type="button" onclick="FruviCatalogo.set('tab','${k}')" class="lg-seg-btn ${C.tab === k ? 'active' : ''}">${l}</button>`).join('')}</div>
      ${C.error ? `<div class="text-[12px]" style="color:#DE8582">${esc(C.error)}</div>` : ''}${body}</div>`;
  }

  /* ---------- galeria: conferência das fotos ---------- */
  const names = i => i.products.map(p => p.name);
  const presentationProblem = i => i.products.filter(p => p.main).length > 1;
  const GFILTERS = [
    ['todas', 'Todas', () => true], ['uso', 'Em uso', i => i.products.length > 0], ['livres', 'Sem vínculo', i => !i.products.length],
    ['pending', 'Sem aprovação', i => i.status === 'pending'], ['approved', 'Aprovadas', i => i.status === 'approved'],
    ['rejected', 'Rejeitadas', i => i.status === 'rejected'], ['dup', 'Duplicadas', i => i.duplicated], ['low', 'Baixa resolução', i => i.lowResolution],
    ['apres', 'Problemas de apresentação', presentationProblem], ['semfoto', 'Produtos sem imagem', () => false]
  ];
  const gridHtml = () => {
    if (C.gfilter === 'semfoto') {
      const awaited = C.images.awaited.map(a => `<div class="text-[12px]"><span class="text-zinc-200">${esc(a.label)}</span> <span class="text-zinc-500">foto esperada${a.note ? ' · ' + esc(a.note) : ''}</span></div>`).join('');
      return panel(`<div class="text-[13.5px] font-semibold text-white">Produtos sem imagem</div>
        ${C.images.withoutImage.map(p => `<div class="flex justify-between gap-2 py-1 text-[13px]"><span class="text-white">${esc(p.name)} <span class="text-zinc-500">${esc(p.unit)}</span></span>${btn('Abrir', `FruviCatalogo.openProduct('${js(p.id)}')`)}</div>`).join('') || note('Todos os produtos têm alguma imagem.')}
        <div class="text-[13.5px] font-semibold text-white pt-3">Fotos novas esperadas</div>${awaited || note('Todas as fotos esperadas já chegaram.')}`);
    }
    const rule = GFILTERS.find(f => f[0] === C.gfilter)[2];
    const q = C.gq.trim().toLowerCase();
    const list = C.images.images.filter(i => rule(i) && (!q || i.label.toLowerCase().includes(q) || names(i).some(n => n.toLowerCase().includes(q))));
    if (!list.length) return note('Nenhuma foto neste filtro.');
    return `<div class="grid grid-cols-2 @md:grid-cols-3 @3xl:grid-cols-4 @6xl:grid-cols-5 gap-4">${list.map(i => `<button type="button" onclick="FruviCatalogo.view('${js(i.key)}')" class="text-left min-w-0 cursor-pointer">
      <div class="relative aspect-square rounded-[18px] overflow-hidden ring-1 ring-white/10 bg-white/[0.03]">${thumb(i.key, 'absolute inset-0 w-full h-full object-cover', 600)}</div>
      <div class="mt-2 text-[13px] text-zinc-300 truncate">${esc(i.label)}</div>
      <div class="flex flex-wrap gap-1 mt-1">${chip(...IMG_STATUS[i.status])}${i.lowResolution ? chip('baixa resolução', COLOR.warn) : ''}${i.aiGenerated ? chip('feita por IA', COLOR.off) : ''}${i.duplicated ? chip('duplicada', COLOR.warn) : ''}</div>
      <div class="text-[11px] text-zinc-500 truncate">${i.products.length ? esc(names(i).join(', ')) : 'sem vínculo'}</div></button>`).join('')}</div>`;
  };

  function gallery() {
    fetchInto('images', '/api/catalog/images');
    if (C.denied) return panel(note('Seu acesso não inclui o catálogo.'));
    if (!C.images) return panel(note('Carregando…'));
    const all = C.images.images;
    const count = ([k, , rule]) => k === 'semfoto' ? C.images.withoutImage.length : all.filter(rule).length;
    const shown = GFILTERS.map(f => [...f, count(f)]).filter(f => f[0] === 'todas' || f[0] === C.gfilter || f[3] > 0);
    return `<div class="os-glass rounded-[22px] px-5 py-4 flex flex-wrap items-center justify-between gap-4">
        <div class="min-w-0"><div class="text-[14px] font-semibold text-white">Conferir as fotos</div><div class="text-xs text-zinc-400 mt-0.5">Abra a foto, veja se é o produto certo e aprove. A troca guarda a anterior.</div></div>
        <div class="flex flex-wrap items-center gap-3">${switcher('fcIA', C.draft.fcIA, 'Foto feita por IA')}${btn('Baixar lista', 'FruviCatalogo.csv()', 'lg-btn-glass')}
          <label class="lg-btn-primary cursor-pointer"><svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg><span>Foto</span><input type="file" accept="image/png,image/jpeg,image/webp" class="hidden" onchange="FruviCatalogo.upload(this)"></label></div></div>
      <div class="flex flex-wrap items-center gap-2.5">${searchBox('fcGaleriaBusca', C.gq, 'FruviCatalogo.gsearch(this.value)', 'Buscar por produto ou foto...')}
        <div class="flex flex-wrap items-center gap-1.5">${shown.map(f => filterBtn(f[1], f[3], C.gfilter === f[0], `FruviCatalogo.set('gfilter','${f[0]}')`)).join('')}</div></div>
      <div id="fcGrade">${gridHtml()}</div>`;
  }

  /* ---------- foto aberta ---------- */
  function modalRoot() {
    let el = document.getElementById('fcModal');
    if (!el) { el = document.createElement('div'); el.id = 'fcModal'; document.body.appendChild(el); }
    return el;
  }
  const closeModal = () => { C.modal = null; modalRoot().innerHTML = ''; };
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && C.modal) closeModal(); });

  const storeCard = (key, product) => `<div class="rounded-[18px] p-2 bg-black/60 border border-white/10 w-[150px]">
    ${thumb(key, 'w-full aspect-square rounded-[14px] object-cover', 600)}
    <div class="text-[13px] font-semibold text-white mt-2 truncate">${esc(product?.name || 'Nome do produto')}</div>
    <div class="text-[11px] text-zinc-500">${esc(product?.unit || '')}</div>
    <div class="text-[14px] font-bold text-white tabular-nums">${product ? brl(product.price) : ''}</div></div>`;

  function paintModal() {
    const m = C.modal;
    if (!m) return;
    const i = C.images.images.find(x => x.key === m.key);
    if (!i) return closeModal();
    const target = C.rows?.find(r => r.id === m.productId);
    const options = [['', 'Escolha o produto…'], ...(C.rows || []).filter(r => r.state !== 'archived').map(r => [r.id, `${r.name} · ${r.unit}`])];
    modalRoot().innerHTML = `<div class="fixed inset-0 z-[90] flex items-center justify-center p-4" role="dialog" aria-modal="true">
      <div class="anim-fade absolute inset-0 bg-black/75 backdrop-blur-md" onclick="FruviCatalogo.close()"></div>
      <div class="anim-pop relative os-glass fk-pop w-[880px] max-w-full max-h-[92vh] flex flex-col overflow-hidden text-zinc-300">
        <div class="px-6 py-4 border-b border-white/[0.08] flex items-center justify-between gap-3 shrink-0"><div class="min-w-0">
          <div class="text-xs font-semibold uppercase tracking-[0.14em]" style="color:#DE5752;">Conferir foto</div>
          <h3 class="text-[17px] font-semibold tracking-tight text-white truncate mt-0.5">${esc(i.products[0]?.name || i.label)}</h3></div>
          <button type="button" aria-label="Fechar" onclick="FruviCatalogo.close()" class="w-9 h-9 rounded-full bg-white/[0.08] hover:bg-white/15 cursor-pointer shrink-0">×</button></div>
        <div class="flex-1 min-h-0 overflow-y-auto thin-scroll p-4 sm:p-6 grid grid-cols-1 md:grid-cols-2 gap-4 items-start">
          <div class="space-y-3">
            <button type="button" onclick="FruviCatalogo.zoom()" class="block w-full overflow-auto rounded-[22px] bg-black/50 border border-white/12 ${m.zoom ? 'max-h-[60vh] cursor-zoom-out' : 'cursor-zoom-in'}">
              <img src="${src(i.key, 1200)}" alt="${esc(i.label)}" class="${m.zoom ? 'max-w-none w-[200%]' : 'w-full aspect-square object-contain'}"></button>
            <div class="flex flex-wrap items-center gap-1.5">${chip(...IMG_STATUS[i.status])}${i.lowResolution ? chip('baixa resolução', COLOR.warn) : ''}${i.duplicated ? chip('duplicada', COLOR.warn) : ''}</div>
            <div class="fk-help">${i.width ? `${i.width}×${i.height} · ` : ''}${Math.round(i.bytes / 1024)} KB · ${i.origin === 'app' ? 'vem com o app' : 'enviada pela equipe'}${i.createdAtUtc ? ' · ' + when(i.createdAtUtc) : ''}${i.decidedBy ? `<br>Conferida por ${esc(i.decidedBy)} em ${when(i.decidedAtUtc)}` : ''}</div>
            ${i.status === 'rejected' ? `<div class="text-[12px]" style="color:#DE8582">Motivo: ${esc(i.rejectReason)}</div>` : ''}
            ${i.products.length ? `<div class="fk-sec space-y-2.5"><div class="fk-title">Usada em</div>${i.products.map(p => `<div class="flex items-center justify-between gap-2 text-[12.5px]"><span class="truncate">${esc(p.name)} · ${esc(p.unit)}${p.main ? '' : ' (secundária)'}</span>${p.main ? btn('Ver trocas', `FruviCatalogo.openProduct('${js(p.id)}')`) : btn('Tirar', `FruviCatalogo.unlink('${js(p.id)}')`)}</div>`).join('')}</div>` : ''}
          </div>
          <div class="space-y-4 min-w-0">
            <div class="fk-sec space-y-3.5"><div class="fk-title">A foto está certa?</div>
              ${field('Feita por inteligência artificial?', select('fcModalIA', [['', 'Não informado'], ['sim', 'Sim'], ['nao', 'Não']], i.aiGenerated == null ? '' : i.aiGenerated ? 'sim' : 'nao'))}
              ${field('Se reprovar, diga o motivo', input('fcMotivo', '', 'placeholder="Ex.: não é esta variedade"'))}
              <div class="flex gap-2">${btn('Aprovar foto', "FruviCatalogo.review('approved')", 'lg-btn-primary flex-1')}${btn('Reprovar', "FruviCatalogo.review('rejected')", 'lg-btn-glass')}</div></div>
            <div class="fk-sec space-y-3.5"><div class="fk-title">Usar em um produto</div>
              ${field('Produto', select('fcDestino', options, m.productId, 'onchange="FruviCatalogo.target(this.value)"'))}
              ${target ? `<div class="flex flex-wrap items-start gap-3"><div><div class="fk-help mb-1.5">Hoje na loja</div>${storeCard(target.imageKey, target)}</div>
                <div><div class="fk-help mb-1.5">Com esta foto</div>${storeCard(i.key, target)}</div></div>
                <div class="flex flex-wrap gap-2">${btn('Usar como principal', "FruviCatalogo.assign('main')", 'lg-btn-primary')}${btn('Secundária', "FruviCatalogo.assign('secondary')", 'lg-btn-glass')}</div>` : note('Escolha um produto para comparar e ver como fica no card da loja.')}</div>
          </div>
        </div>
      </div></div>`;
  }

  /* ---------- ficha na gaveta do produto ---------- */
  const STATE_ACTIONS = {
    active: [['paused', 'Pausar'], ['archived', 'Arquivar']], unavailable: [['paused', 'Pausar'], ['archived', 'Arquivar']],
    paused: [['active', 'Colocar à venda'], ['archived', 'Arquivar']], archived: [['paused', 'Reativar']],
    draft: [['waiting_image', 'Falta a foto'], ['review', 'Mandar conferir'], ['archived', 'Arquivar']],
    waiting_image: [['review', 'Mandar conferir'], ['draft', 'Voltar a rascunho'], ['archived', 'Arquivar']],
    review: [['ready', 'Pronto para publicar'], ['draft', 'Voltar a rascunho']],
    ready: [['active', 'Publicar na loja'], ['review', 'Conferir de novo']]
  };
  const TEXT = [['variety', 'Variedade'], ['classification', 'Classificação'], ['caliber', 'Calibre'], ['origin', 'Origem'], ['subcategory', 'Subcategoria'], ['sku', 'SKU interno'],
    ['presentation', 'Apresentação'], ['weightGrams', 'Peso (g)'], ['packQuantity', 'Qtd. por embalagem'], ['baseKey', 'Produto base (agrupa apresentações)'], ['stockUnit', 'Unidade de estoque']];
  const SUPPLIER_TEXT = [['purchaseUnit', 'Unidade de compra'], ['supplierName', 'Nome no fornecedor']];

  function loadFicha(id) {
    api('/api/catalog/products/' + encodeURIComponent(id)).then(d => { C.ficha[id] = d; }).catch(e => { C.ficha[id] = { error: e.message }; })
      .finally(() => paintFicha(id));
  }
  const paintFicha = id => { const el = document.getElementById('fcFicha'); if (el && state.osDrawer?.id === id) el.outerHTML = drawer(id); };

  function fichaBody(id, d) {
    const r = d.row, p = r.profile, costs = !!d.suppliers;
    const history = d.history.filter(h => h.oldKey || h.oldUrl);
    const keyOf = (key, url) => url ? url.replace('/api/media/', '') : key;
    return `<div class="flex flex-wrap items-center gap-2">${chip(r.stateLabel, STATE_COLOR[r.state])}<span class="tabular-nums text-zinc-300">${r.percent}% completo</span></div>
      ${checklist(r, true)}
      <div class="flex flex-wrap gap-2">${(STATE_ACTIONS[r.state] || []).map(([s, l]) => btn(l, `FruviCatalogo.state('${js(id)}','${s}')`)).join('')}</div>
      ${d.quote ? `<div class="flex flex-wrap items-center gap-2"><span>Cotação da tabela: <span class="text-white font-semibold">${brl(d.quote.price)}</span> (${esc(d.quote.unit || 'kg')})</span>${btn('Usar como custo', `FruviCatalogo.useCost(${Number(d.quote.price)})`)}</div>` : ''}
      <div class="grid grid-cols-1 sm:grid-cols-2 gap-3.5">
        ${field('Apelidos (separe por vírgula)', input('fcf-aliases', p.aliases.split(';').filter(Boolean).join(', ')))}
        ${field('Descrição curta', input('fcf-shortDescription', p.shortDescription, 'maxlength="160"'))}
        ${TEXT.concat(costs ? SUPPLIER_TEXT : []).map(([k, l]) => field(l, input('fcf-' + k, p[k]))).join('')}
        ${costs ? field('Fornecedor principal', select('fcf-mainSupplierId', [['', '—'], ...d.suppliers.map(s => [s.id, s.name])], p.mainSupplierId)) : ''}
        ${costs ? field('Fornecedor alternativo', select('fcf-altSupplierId', [['', '—'], ...d.suppliers.map(s => [s.id, s.name])], p.altSupplierIds.split(';')[0])) : ''}
      </div>
      ${r.suggestedAliases.length ? `<div class="flex flex-wrap items-center gap-1.5"><span class="text-zinc-500">Também chamam de:</span>${r.suggestedAliases.map(a => btn('+ ' + a, `FruviCatalogo.alias('${js(a)}')`)).join('')}</div>` : ''}
      ${btn('Salvar ficha', `FruviCatalogo.saveFicha('${js(id)}')`, 'lg-btn-primary')}
      ${d.presentations.length ? `<div class="pt-2 border-t border-white/10"><div class="text-zinc-500 mb-1">Outras apresentações</div>${d.presentations.map(x => `<div class="flex justify-between gap-2"><span>${esc(x.name)} · ${esc(x.unit)}</span><span class="tabular-nums">${brl(x.price)}${x.active ? '' : ' · fora da loja'}</span></div>`).join('')}</div>` : ''}
      ${history.length ? `<div class="pt-2 border-t border-white/10"><div class="text-zinc-500 mb-1">Trocas de foto</div>${history.slice(0, 6).map(h => `<div class="flex items-center gap-2 py-1">${thumb(keyOf(h.oldKey, h.oldUrl), 'w-9 h-9 rounded-[8px] object-cover')}<span class="min-w-0 flex-1 truncate">antes de ${when(h.atUtc)} · ${esc(h.by)}</span>${btn('Voltar', `FruviCatalogo.restore('${js(id)}',${h.id})`)}</div>`).join('')}</div>` : ''}`;
  }

  function drawer(id) {
    if (C.denied) return '<div id="fcFicha" hidden></div>';
    const open = !!C.open['ficha'], d = C.ficha[id];
    if (open && !d) { C.ficha[id] = { loading: true }; loadFicha(id); }
    if (open && !C.images) fetchInto('images', '/api/catalog/images');
    return `<div id="fcFicha" class="fk-sec text-xs text-zinc-400 space-y-3">
      <button type="button" class="w-full flex items-center justify-between gap-2 cursor-pointer" onclick="FruviCatalogo.toggleFicha('${js(id)}')" aria-expanded="${open}">
        <span class="fk-title">Ficha do catálogo</span><span class="lg-btn-glass lg-btn-sm">${open ? 'Fechar' : 'Abrir'}</span></button>
      ${!open ? '' : !C.ficha[id] || C.ficha[id].loading ? note('Carregando…') : C.ficha[id].error ? note(C.ficha[id].error) : fichaBody(id, C.ficha[id])}</div>`;
  }

  async function makeDraft(body) {
    try {
      const { id } = await api('/api/catalog/drafts', 'POST', body);
      showOsToast('Rascunho criado. Complete a ficha, a foto e o preço.');
      stale(); forget('fcNovo');
      await window.FruviApi?.bootstrap?.();
      fetchInto('unmatched', '/api/catalog/unmatched', true);
      fetchInto('rows', '/api/catalog/products', true);
      C.open.ficha = true;
      osOpenProdDrawer(id);
    } catch (e) { showOsToast(e.message); }
  }

  window.FruviCatalogo = {
    central, gallery, drawer,
    set(k, v) { C[k] = v; C.error = ''; redraw(); },
    search(q) { C.q = q; const el = document.getElementById('fcLista'); if (el) el.innerHTML = listHtml(); },
    gsearch(q) { C.gq = q; const el = document.getElementById('fcGrade'); if (el) el.innerHTML = gridHtml(); },
    toggle(k) { C.open[k] = !C.open[k]; redraw(); },
    why(id) { C.open['why:' + id] = !C.open['why:' + id]; const el = document.getElementById('fcLista'); if (el) el.innerHTML = listHtml(); },
    fill(id) { C.open.ficha = true; this.openProduct(id); },
    openProduct(id) { closeModal(); C.open.ficha = true; delete C.ficha[id]; osOpenProdDrawer(id); },
    toggleFicha(id) { C.open.ficha = !C.open.ficha; forget('fcf-'); delete C.ficha[id]; paintFicha(id); },
    alias(a) { const el = document.getElementById('fcf-aliases'); if (el) { el.value = [el.value.trim(), a].filter(Boolean).join(', '); C.draft['fcf-aliases'] = el.value; } },
    useCost(price) { state.osFormProd.cost = String(price); renderOsDrawer(); osDrawerPricingInput('cost', String(price)); },
    async saveFicha(id) {
      const d = C.ficha[id], body = { version: d.row.profile.version };
      for (const [k] of TEXT.concat(SUPPLIER_TEXT, [['aliases'], ['shortDescription']])) {
        if (!document.getElementById('fcf-' + k)) continue;
        const v = val('fcf-' + k);
        body[k] = k === 'weightGrams' || k === 'packQuantity' ? (v ? Number(v.replace(',', '.')) : null) : v;
      }
      if (d.suppliers) {
        body.mainSupplierId = Number(val('fcf-mainSupplierId')) || null;
        body.altSupplierIds = [Number(val('fcf-altSupplierId'))].filter(Boolean);
      }
      if (await change(() => api('/api/catalog/products/' + encodeURIComponent(id), 'PATCH', body), 'Ficha salva.')) forget('fcf-');
    },
    async state(id, s) {
      const texto = 'Sai da loja. O histórico fica.';
      if (s === 'archived' && !(window.FruviKit?.ask ? await FruviKit.ask('Arquivar produto?', texto, 'Arquivar') : confirm(texto))) return;
      change(() => api(`/api/catalog/products/${encodeURIComponent(id)}/state`, 'POST', { state: s }), 'Situação atualizada.');
    },
    restore(id, changeId) { change(() => api(`/api/catalog/products/${encodeURIComponent(id)}/image/restore`, 'POST', { changeId }), 'Foto anterior de volta.'); },
    draftLine(priceListId, lineId) { makeDraft({ priceListId, lineId }); },
    draftManual() { makeDraft({ name: val('fcNovoNome'), unit: val('fcNovoUnidade'), category: val('fcNovoCat') }); },
    async saveCategory(key) {
      const body = { key, name: val('fcCatNome-' + key), order: Number(val('fcCatOrdem-' + key)), imageKey: val('fcCatImg-' + key), parentKey: val('fcCatPai-' + key),
        visible: document.getElementById('fcCatVis-' + key).checked, featured: document.getElementById('fcCatDest-' + key).checked };
      if (await change(() => api('/api/catalog/categories', 'POST', body), 'Categoria salva.')) { forget('fcCat'); fetchInto('cats', '/api/catalog/categories', true); }
    },
    async newCategory() {
      if (await change(() => api('/api/catalog/categories', 'POST', { name: val('fcCatNova') }), 'Categoria criada.')) { forget('fcCat'); fetchInto('cats', '/api/catalog/categories', true); }
    },
    view(key) { C.modal = { key, productId: C.images.images.find(i => i.key === key)?.products[0]?.id || '', zoom: false }; forget('fcModalIA'); forget('fcMotivo'); forget('fcDestino'); if (!C.rows) api('/api/catalog/products').then(d => { C.rows = d; paintModal(); }); paintModal(); },
    close: closeModal,
    zoom() { C.modal.zoom = !C.modal.zoom; paintModal(); },
    target(id) { C.modal.productId = id; paintModal(); },
    async review(status) {
      const ai = val('fcModalIA');
      const body = { status, reason: val('fcMotivo'), aiGenerated: ai ? ai === 'sim' : null };
      if (await change(() => api(`/api/catalog/images/${encodeURIComponent(C.modal.key)}/review`, 'POST', body), status === 'approved' ? 'Foto aprovada.' : 'Foto reprovada.')) {
        await window.FruviApi?.hydrateMedia?.(); // aprovada: passa a aparecer nas outras telas
        C.images = await api('/api/catalog/images'); paintModal();
      }
    },
    async assign(slot) {
      const { key, productId } = C.modal;
      if (await change(() => api(`/api/catalog/images/${encodeURIComponent(key)}/assign`, 'POST', { productId, slot }), slot === 'main' ? 'Foto principal trocada.' : 'Foto secundária adicionada.')) {
        C.images = await api('/api/catalog/images'); C.rows = await api('/api/catalog/products'); paintModal(); redraw();
      }
    },
    async unlink(productId) {
      if (await change(() => api(`/api/catalog/images/${encodeURIComponent(C.modal.key)}/assign`, 'POST', { productId, slot: 'remove_secondary' }), 'Foto secundária removida.')) {
        C.images = await api('/api/catalog/images'); paintModal();
      }
    },
    upload(el) {
      const file = el.files && el.files[0];
      el.value = '';
      if (!file) return;
      if (file.size > 7 * 1024 * 1024) return showOsToast('Imagem acima de 7 MB.');
      const reader = new FileReader();
      reader.onload = async () => {
        try {
          const label = file.name.replace(/\.[^.]+$/, '');
          const saved = await api('/api/catalog/images', 'POST', { dataUrl: reader.result, fileName: file.name, label, aiGenerated: !!document.getElementById('fcIA')?.checked });
          showOsToast(saved.reused ? 'Essa foto já estava no acervo.' : saved.lowResolution ? 'Foto enviada (resolução baixa). Falta aprovar.' : 'Foto enviada. Falta aprovar.');
          stale(); await window.FruviApi?.hydrateMedia?.(); fetchInto('images', '/api/catalog/images', true);
        } catch (e) { showOsToast(e.message); }
      };
      reader.readAsDataURL(file);
    },
    async csv() {
      let token = window.FruviApi?.token || '';
      try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
      const res = await fetch((window.FRUVI_API_BASE || '') + '/api/catalog/inventory.csv', { headers: { Authorization: 'Bearer ' + token } });
      if (!res.ok) return showOsToast('Não consegui gerar o inventário.');
      const a = document.createElement('a');
      a.href = URL.createObjectURL(await res.blob()); a.download = 'inventario-fruvi.csv'; a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 5000);
    }
  };
})();
