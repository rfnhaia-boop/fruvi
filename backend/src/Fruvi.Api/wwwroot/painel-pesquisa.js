/* Fruvi OS · Pesquisas de mercado (Produtos > Inteligência > Mercado > Pesquisas).
   A Fruvi monta o pedido e confere o resultado. Quem pesquisa é a pessoa, na ferramenta dela. Aqui nada muda preço de venda. */
(function () {
  const R = {
    area: 'nova', setup: null, list: null, cover: null, detail: {}, denied: false, error: '', msg: '', at: 0, loading: false,
    form: null, q: '', open: null, filter: 'decidir', sel: new Set(), modal: null, send: { id: '', text: '', name: '', busy: false }, hq: '', csel: new Set(), cstate: 'all', tool: 'universal'
  };
  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const brl = v => v == null ? '—' : Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  const pct = v => v == null ? '—' : Number(v).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + '%';
  // o servidor guarda em UTC; o SQLite devolve sem o Z
  const at = v => { v = String(v); return new Date(v.length === 10 ? v + 'T12:00:00' : /Z|[+-]\d\d:\d\d$/.test(v) ? v : v + 'Z'); };
  const day = v => v ? at(v).toLocaleDateString('pt-BR') : '—';
  const short = v => v ? at(v).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit' }) : '—';
  const when = v => v ? at(v).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '—';
  const num = v => { const n = parseFloat(String(v ?? '').replace(',', '.')); return isNaN(n) ? null : n; };
  const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
  const G = '#A1CC29', Y = '#FBBE24', B = '#60A5FA', N = '#A1A1AA', V = '#DE8582';

  const AREAS = [['nova', 'Nova pesquisa'], ['pendentes', 'Pendentes'], ['importar', 'Importar resultados'], ['conferencia', 'Conferência'], ['historico', 'Histórico'], ['cobertura', 'Cobertura']];
  const STATUS = { draft: ['Rascunho', N], ready: ['Pronta para enviar', B], exported: ['Esperando resultado', Y], received: ['Arquivo recebido', B], processing: ['Conferindo arquivo', B], review: ['Para conferir', Y],
    partial: ['Respondida em parte', Y], done: ['Concluída', G], rejected: ['Sem preço aceito', N], expired: ['Prazo vencido', N], cancelled: ['Cancelada', N], failed: ['Arquivo com falha', V] };
  const ITEM = { pending: ['Sem resposta', N], found: ['Encontrado', G], not_found: ['Não encontrado', N], blocked: ['Site bloqueou', Y], ambiguous: ['Em dúvida', Y] };
  const FLAGS = { product: 'Produto diferente?', variety: 'Outra variedade', unit: 'Unidade não compara', presentation: 'Embalagem diferente', region: 'Cidade incerta', expired: 'Fora da validade', secondary: 'Fonte secundária',
    condition: 'Preço com condição', wholesale: 'Atacado', low: 'Muito barato', high: 'Muito caro', typo: 'Erro de digitação?', same_store: 'Mesma loja', few_sources: 'Poucas lojas', ambiguous: 'Pesquisa em dúvida' };
  const SOURCE = { store_site: 'Site do mercado', public_catalog: 'Catálogo público', flyer: 'Encarte', store_app: 'Aplicativo do mercado', secondary: 'Fonte secundária' };
  const COND = { none: 'Sem condição', club: 'Clube', min_purchase: 'Compra mínima', payment: 'Forma de pagamento', other: 'Outra condição' };
  const PACK = { loose: 'A granel', tray: 'Bandeja', pack: 'Pacote ou caixa' };
  const CONF = { high: 'alta', medium: 'média', low: 'baixa' };
  const TAGS = { cost_up: 'Custo subiu', low_margin: 'Margem baixa', no_reference: 'Sem referência', expired: 'Referência vencida', best_seller: 'Mais vendidos', strategic: 'Estratégicos' };
  const GRADE = { high: ['Boa', G], medium: ['Média', Y], low: ['Fraca', N] };
  const POSITION = { below: ['Abaixo do mercado', B], above: ['Acima do mercado', Y], aligned: ['Competitivo', G] };
  const ICONS = {
    quick: '<path d="M13 2 4 14h7l-1 8 9-12h-7l1-8Z"/>', category: '<rect x="3" y="3" width="7" height="7" rx="2"/><rect x="14" y="3" width="7" height="7" rx="2"/><rect x="3" y="14" width="7" height="7" rx="2"/><rect x="14" y="14" width="7" height="7" rx="2"/>',
    opportunity: '<path d="m3 17 6-6 4 4 8-8"/><path d="M15 7h6v6"/>', full: '<path d="M4 6h16M4 12h16M4 18h16"/>', custom: '<path d="M4 7h10M18 7h2M4 17h2M10 17h10"/><circle cx="16" cy="7" r="2.4"/><circle cx="8" cy="17" r="2.4"/>'
  };
  const icon = (d, s = 18) => `<svg width="${s}" height="${s}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${d}</svg>`;
  const chip = ([text, color]) => `<span class="pq-chip" style="--c:${color}">${esc(text)}</span>`;
  const btn = (text, call, kind = 'lg-btn-glass', extra = '') => `<button type="button" class="${kind}" onclick="${call}" ${extra}>${text}</button>`;
  const photo = p => { const s = p.image || (typeof getProd === 'function' && getProd(p.productId || p.id)?.img) || ''; return s ? `<img class="pq-photo" src="${esc(s)}" alt="" loading="lazy">` : '<span class="pq-photo"></span>'; };
  const field = (label, inner, wide) => `<label class="pq-field ${wide ? 'wide' : ''}"><span>${label}</span>${inner}</label>`;
  const input = (key, value, extra = '') => `<input class="fk-in" id="pq-${key}" value="${esc(value)}" oninput="FruviPesquisa.set('${key}', this.value)" ${extra}>`;
  const options = (list, value) => list.map(([k, l]) => `<option value="${esc(k)}" ${k === value ? 'selected' : ''}>${esc(l)}</option>`).join('');
  const empty = (title, text, action = '') => `<div class="pq-card pq-empty"><b>${title}</b><p>${text}</p>${action}</div>`;

  const CSS = `
  .pq{container-type:inline-size;display:grid;gap:16px;color:#d4d4d8;font-size:13px}
  .pq b{font-weight:600;color:#fff}
  .pq-top{display:flex;align-items:center;gap:10px;min-width:0}.pq-top>.lg-seg{flex:none}.pq-cfg{margin-left:auto;flex:none}
  .pq-nav{display:flex;gap:4px;padding:4px;border-radius:99px;overflow-x:auto;scrollbar-width:none;min-width:0;background:linear-gradient(180deg,rgba(32,32,38,.94),rgba(20,20,25,.96));border:1.5px solid rgba(255,255,255,.12);box-shadow:inset 0 1px 3px rgba(0,0,0,.42)}
  .pq-nav::-webkit-scrollbar{display:none}
  .pq-nav button{flex:none;height:34px;padding:0 14px;border-radius:99px;font-size:12.5px;font-weight:500;color:#a1a1aa;display:inline-flex;align-items:center;gap:7px;cursor:pointer;white-space:nowrap;transition:background .18s,color .18s}
  .pq-nav button:hover{color:#fff;background:rgba(255,255,255,.06)}
  .pq-nav button.on{color:#09090b;font-weight:600;background:linear-gradient(180deg,rgba(255,255,255,.96),rgba(232,234,240,.88));box-shadow:0 4px 14px rgba(0,0,0,.34)}
  .pq-nav i{font-style:normal;font-size:11px;font-weight:700;min-width:19px;height:19px;padding:0 5px;border-radius:99px;display:grid;place-items:center;background:rgba(251,190,36,.18);color:#FBBE24}
  .pq-nav .on i{background:rgba(0,0,0,.12);color:#3f3f46}
  .pq-card{border-radius:22px;border:1.5px solid rgba(255,255,255,.11);background:linear-gradient(160deg,rgba(28,28,34,.92),rgba(17,17,21,.95) 55%,rgba(12,12,16,.98));box-shadow:0 14px 34px rgba(0,0,0,.3),inset 0 1px 0 rgba(255,255,255,.12);padding:20px;min-width:0}
  .pq-h{font-size:15px;font-weight:600;color:#fff;letter-spacing:-.01em}
  .pq-sub{font-size:12.5px;color:#a1a1aa;line-height:1.5}
  .pq-row{display:flex;flex-wrap:wrap;align-items:center;gap:8px}
  .pq-between{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:10px}
  .pq-chip{display:inline-flex;align-items:center;height:23px;padding:0 10px;border-radius:99px;font-size:11px;font-weight:600;white-space:nowrap;color:var(--c);background:color-mix(in srgb,var(--c) 15%,transparent)}
  .pq-photo{width:44px;height:44px;border-radius:13px;object-fit:cover;flex:none;background:rgba(255,255,255,.06);display:block}
  .pq-models{display:grid;grid-template-columns:repeat(5,minmax(0,1fr));gap:10px}
  .pq-model{text-align:left;padding:15px;border-radius:20px;border:1.5px solid rgba(255,255,255,.11);background:rgba(255,255,255,.028);cursor:pointer;transition:border-color .18s,background .18s;display:grid;gap:9px;align-content:start}
  .pq-model:hover{border-color:rgba(255,255,255,.26)}
  .pq-model em{font-style:normal;width:34px;height:34px;border-radius:12px;display:grid;place-items:center;background:rgba(255,255,255,.07);color:#d4d4d8}
  .pq-model span{font-size:12px;color:#a1a1aa;line-height:1.4}
  .pq-model.on{border-color:rgba(238,107,102,.8);background:rgba(222,35,28,.10);box-shadow:0 0 0 4px rgba(222,35,28,.12)}
  .pq-model.on em{background:#de231c;color:#fff}
  .pq-new{display:grid;grid-template-columns:minmax(0,1fr) 340px;gap:16px;align-items:start}
  .pq-list{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:8px;max-height:456px;overflow:hidden auto;padding:2px 6px 2px 2px;scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.2) transparent}
  .pq-pick{display:flex;align-items:center;gap:11px;padding:9px 12px 9px 9px;border-radius:17px;border:1.5px solid rgba(255,255,255,.09);background:rgba(255,255,255,.025);cursor:pointer;min-width:0;transition:border-color .16s,background .16s}
  .pq-pick:hover{border-color:rgba(255,255,255,.22)}
  .pq-pick:has(input:checked){border-color:rgba(238,107,102,.6);background:rgba(222,35,28,.09)}
  .pq-pick>div{flex:1;min-width:0}.pq-pick b,.pq-pick small{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
  .pq-pick b{font-size:13px}.pq-pick small{font-size:11.5px;color:#8b8b94;margin-top:2px}
  .pq-fields{display:grid;grid-template-columns:1fr 1fr;gap:12px}
  .pq-field{display:block;min-width:0;font-size:12px;color:#a1a1aa}.pq-field>span:first-child{display:block;margin-bottom:6px}.pq-field.wide{grid-column:1/-1}
  .pq-bar{position:sticky;bottom:12px;z-index:5;display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:10px;padding:12px 14px 12px 20px;border-radius:99px;border:1.5px solid rgba(255,255,255,.16);background:rgba(20,20,25,.92);backdrop-filter:blur(18px);box-shadow:0 18px 44px rgba(0,0,0,.5)}
  .pq-req{display:grid;grid-template-columns:minmax(0,1.5fr) minmax(130px,.8fr) auto;gap:18px;align-items:center}
  .pq-req+.pq-req{margin-top:0}
  .pq-meter{height:7px;border-radius:99px;background:rgba(255,255,255,.09);overflow:hidden}.pq-meter i{display:block;height:100%;border-radius:99px;background:${G}}
  .pq-drop{display:grid;place-items:center;gap:8px;text-align:center;padding:34px 20px;border-radius:22px;border:2px dashed rgba(255,255,255,.2);background:rgba(255,255,255,.02);cursor:pointer;transition:border-color .18s,background .18s}
  .pq-drop:hover,.pq-drop.over{border-color:rgba(238,107,102,.8);background:rgba(222,35,28,.07)}
  .pq-area{scrollbar-width:thin;scrollbar-color:rgba(255,255,255,.22) transparent;width:100%;min-height:150px;padding:14px 16px!important;height:auto;font:12.5px/1.55 ui-monospace,Consolas,monospace!important;resize:vertical}
  .pq-kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(118px,1fr));gap:10px}
  .pq-kpi{padding:13px 15px;border-radius:18px;border:1.5px solid rgba(255,255,255,.09);background:rgba(255,255,255,.028)}
  .pq-kpi b{display:block;font-size:22px;line-height:1.1;letter-spacing:-.02em;font-variant-numeric:tabular-nums}.pq-kpi span{font-size:11.5px;color:#a1a1aa;display:block;margin-top:5px;line-height:1.3}
  .pq-prod{padding:0;overflow:hidden}
  .pq-prod>header{display:flex;align-items:center;gap:13px;padding:14px 18px}
  .pq-prod>header>div{flex:1;min-width:0}
  .pq-find{display:grid;grid-template-columns:26px minmax(0,1.35fr) 124px minmax(0,1.15fr) auto;gap:14px;align-items:center;padding:13px 18px;border-top:1.5px solid rgba(255,255,255,.065)}
  .pq-find .price{font-size:17px;font-weight:600;color:#fff;font-variant-numeric:tabular-nums;letter-spacing:-.01em}
  .pq-find small{display:block;font-size:11.5px;color:#8b8b94;line-height:1.45}
  .pq-find.off{opacity:.6}
  .pq-acts{display:flex;gap:6px;justify-content:flex-end;flex-wrap:wrap}
  .pq-grade{display:inline-flex;align-items:center;gap:7px;cursor:pointer;font-size:12px;color:#d4d4d8;border-radius:99px}.pq-grade:hover{color:#fff}
  .pq-grade i{font-style:normal;font-size:11.5px;font-weight:700;width:30px;height:30px;border-radius:50%;display:grid;place-items:center;color:var(--c);border:2px solid var(--c);font-variant-numeric:tabular-nums}
  .pq-cover{display:grid;grid-template-columns:minmax(0,1fr) minmax(0,1.25fr);gap:16px}
  .pq-ring{position:relative;width:132px;height:132px;flex:none}.pq-ring b{position:absolute;inset:0;display:grid;place-items:center;font-size:25px;letter-spacing:-.03em;font-variant-numeric:tabular-nums}
  .pq-bars{display:grid;grid-template-columns:repeat(8,1fr);gap:9px;align-items:end;height:132px}
  .pq-bars div{display:grid;gap:6px;align-content:end;height:100%;text-align:center;font-size:10.5px;color:#8b8b94;font-variant-numeric:tabular-nums}
  .pq-bars i{display:block;border-radius:8px 8px 4px 4px;background:rgba(161,204,41,.32);min-height:3px}.pq-bars div:last-child i{background:${G}}
  .pq-empty{text-align:center;padding:42px 20px;display:grid;gap:8px;justify-items:center}.pq-empty b{font-size:15px}.pq-empty p{max-width:430px;font-size:13px;color:#a1a1aa;line-height:1.5}
  .pq-msg{padding:11px 17px;border-radius:16px;font-size:12.5px;background:rgba(255,255,255,.055);border:1.5px solid rgba(255,255,255,.1);color:#e4e4e7}
  .pq-msg.bad{color:#e9a19e;background:rgba(222,87,82,.08);border-color:rgba(222,87,82,.25)}
  .pq-msg.warn{color:${Y};background:rgba(251,190,36,.07);border-color:rgba(251,190,36,.22)}
  .pq-table{display:grid}.pq-table>*{padding:11px 0;border-top:1.5px solid rgba(255,255,255,.065)}.pq-table>*:first-child{border-top:0}
  .pq-pop{width:760px;max-width:100%;max-height:92dvh;display:flex;flex-direction:column;overflow:hidden;color:#d4d4d8;position:relative}
  .pq-pop.sm{width:520px}
  .pq-pop>header{display:flex;align-items:center;justify-content:space-between;gap:14px;padding:18px 24px;border-bottom:1.5px solid rgba(255,255,255,.08)}
  .pq-pop>main{flex:1;min-height:0;overflow:hidden auto;padding:20px 24px;display:grid;gap:15px;align-content:start;scrollbar-width:thin}
  .pq-pop>footer{padding:15px 24px;border-top:1.5px solid rgba(255,255,255,.08);display:flex;flex-wrap:wrap;gap:9px;justify-content:flex-end}
  .pq-x{width:36px;height:36px;border-radius:50%;background:rgba(255,255,255,.08);cursor:pointer;flex:none;display:grid;place-items:center;color:#d4d4d8}.pq-x:hover{background:rgba(255,255,255,.16)}
  .pq-part{display:grid;grid-template-columns:110px 1fr 46px;gap:12px;align-items:center;font-size:12.5px}.pq-part small{grid-column:2/4;color:#8b8b94;font-size:11.5px;margin-top:-6px}
  .pq button:disabled,.pq-pop button:disabled{opacity:.42;cursor:default}
  @container (max-width:1080px){.pq-top{flex-wrap:wrap}.pq-nav{order:3;max-width:100%}.pq-new{grid-template-columns:1fr}.pq-models{grid-template-columns:repeat(3,minmax(0,1fr))}}
  @container (max-width:760px){
    .pq-nav{width:100%}.pq-cfg{height:40px;width:40px;padding:0;justify-content:center}.pq-cfg span{display:none}
    .pq-models{grid-template-columns:1fr}.pq-model{grid-template-columns:34px 1fr;column-gap:12px;row-gap:2px}.pq-model em{grid-row:1/3}
    .pq-card{padding:16px}.pq-prod{padding:0}.pq-list{grid-template-columns:1fr;max-height:400px}
    .pq-req{grid-template-columns:1fr;gap:13px}.pq-cover{grid-template-columns:1fr}
    .pq-bar{border-radius:24px;padding:14px}.pq-bar .pq-row{width:100%}.pq-bar .pq-row>*{flex:1;justify-content:center}
    .pq-find{grid-template-columns:26px minmax(0,1fr) auto;gap:10px 12px;align-items:start}
    .pq-find>.what{grid-column:2/4}.pq-find>.pq-acts{grid-column:1/4;justify-content:stretch}.pq-acts>*{flex:1;justify-content:center;min-height:40px}
    .pq-nav button{height:40px}
  }
  @media (max-width:640px){.pq-pop>header,.pq-pop>main,.pq-pop>footer{padding-left:18px;padding-right:18px}.pq-pop>footer>*{flex:1;justify-content:center;min-height:42px}}`;
  { const s = document.createElement('style'); s.id = 'pqCss'; s.textContent = CSS; document.head.appendChild(s); }

  /* ---------- servidor ---------- */
  async function raw(path, method = 'GET', body, type = 'application/json') {
    let token = window.FruviApi?.token || '';
    try { token = token || localStorage.getItem('fruvi_jwt_painel') || ''; } catch {}
    const res = await fetch((window.FRUVI_API_BASE || '') + '/api/research' + path, { method, cache: 'no-store', body, headers: { Authorization: 'Bearer ' + token, ...(body ? { 'Content-Type': type } : {}) } });
    if (!res.ok) { const d = await res.json().catch(() => ({})); throw Object.assign(new Error(res.status === 403 ? 'Seu acesso não permite fazer isso.' : d.error || 'Não deu certo (' + res.status + '). Tente de novo.'), { status: res.status, data: d }); }
    return res;
  }
  const api = async (path, method, body) => { const r = await raw(path, method, body === undefined ? undefined : JSON.stringify(body)); return r.status === 204 ? {} : r.json(); };
  const can = k => !!R.setup?.can?.[k];

  let painting = false;
  function paint() {
    const el = document.getElementById('pqRoot');
    if (!el || painting) return;
    painting = true;
    const keep = [...el.querySelectorAll('[data-keep]')].map(x => [x.dataset.keep, x.scrollTop, x.scrollLeft]);
    const a = document.activeElement, focus = a && el.contains(a) && a.id ? [a.id, a.selectionStart, a.selectionEnd] : null;
    el.outerHTML = html();
    keep.forEach(([k, y, x]) => { const n = document.querySelector(`#pqRoot [data-keep="${k}"]`); if (n) { n.scrollTop = y; n.scrollLeft = x; } });
    if (focus) { const n = document.getElementById(focus[0]); if (n) { n.focus({ preventScroll: true }); try { n.setSelectionRange(focus[1], focus[2]); } catch {} } }
    painting = false;
  }
  const fail = e => { if (e.status === 403 && !R.setup) R.denied = true; else R.error = e.message; };
  async function load(force) {
    if (R.loading || R.denied || (!force && R.setup && Date.now() - R.at < 30000)) return;
    R.loading = true;
    try {
      [R.setup, R.list] = await Promise.all([api('/setup'), api('/')]);
      if (!R.form) R.form = blank();
      if (R.want) { R.form = { ...blank(), model: 'custom', ids: new Set(R.want) }; R.want = null; }
      if (R.open && R.area === 'conferencia') R.detail[R.open] = await api('/' + R.open);
      if (R.area === 'cobertura') R.cover = await api('/coverage');
    } catch (e) { fail(e); }
    if (R.wait && R.list?.find(r => r.id === R.wait && !['received', 'processing'].includes(r.status))) { R.wait = ''; R.msg = 'Arquivo conferido. Agora decida os preços.'; }
    R.loading = false; R.at = Date.now(); paint(); watch();
  }
  // enquanto o arquivo é conferido, a tela acompanha
  let timer;
  function watch() {
    clearTimeout(timer);
    if (R.list?.some(r => r.status === 'received' || r.status === 'processing') && document.getElementById('pqRoot')) timer = setTimeout(() => load(true), 1500);
  }
  async function run(work, message) {
    R.error = ''; R.msg = '';
    try { const out = await work(); R.msg = message === undefined ? out?.message || '' : message; return out; }
    catch (e) { fail(e); return null; }
    finally { await load(true); }
  }

  /* ---------- nova pesquisa ---------- */
  const blank = () => { const s = R.setup.settings; return { title: '', model: 'quick', ids: new Set(R.setup.products.filter(p => p.tags.includes('strategic')).map(p => p.id)), region: s.region, city: s.city, establishments: s.establishments || '', wantedSources: s.wantedSources, minIndependent: s.minIndependent, maxAgeDays: s.maxAgeDays, dueDays: s.dueDays, priority: 'normal', responsible: '', batchSize: s.batchSize }; };
  const byModel = m => R.setup.products.filter(p => m === 'full' || (m === 'quick' && p.tags.includes('strategic')) || (m === 'opportunity' && (p.tags.includes('cost_up') || p.tags.includes('low_margin')))).map(p => p.id);
  const visible = () => { const q = R.q.toLowerCase(); return R.setup.products.filter(p => !q || p.name.toLowerCase().includes(q) || (R.setup.categories[p.category] || p.category).toLowerCase().includes(q)); };
  const allOn = list => list.length && list.every(p => R.form.ids.has(p.id));

  function novaHtml() {
    const s = R.setup, f = R.form, cats = [...new Set(s.products.map(p => p.category))].sort();
    if (!can('request')) return empty('Só quem pede pesquisas usa esta parte', 'Você pode acompanhar tudo em Pendentes, Histórico e Cobertura.');
    const groups = [...Object.entries(TAGS).filter(([k]) => s.products.some(p => p.tags.includes(k))).map(([k, l]) => [l, s.products.filter(p => p.tags.includes(k)), `FruviPesquisa.group('tag','${k}')`]),
      ...cats.map((c, i) => [s.categories[c] || c, s.products.filter(p => p.category === c), `FruviPesquisa.group('cat',${i})`])];
    const n = f.ids.size, lots = Math.ceil(n / (num(f.batchSize) || 25)), over = f.model === 'quick' && n > s.settings.quickLimit;
    return `
      <div class="pq-models" role="radiogroup" aria-label="Modelo de pesquisa">${s.models.filter(m => m.key !== 'opportunity' || can('costs')).map(m => `<button type="button" role="radio" aria-checked="${f.model === m.key}" class="pq-model ${f.model === m.key ? 'on' : ''}" onclick="FruviPesquisa.model('${m.key}')"><em>${icon(ICONS[m.key])}</em><b>${esc(m.label)}</b><span>${esc(m.key === 'quick' ? `Até ${s.settings.quickLimit} produtos estratégicos.` : m.text)}</span></button>`).join('')}</div>
      ${s.templates.length ? `<div class="pq-row"><span class="pq-sub">Modelos salvos</span>${s.templates.map(t => `<span class="pq-row" style="gap:2px">${btn(esc(t.name), `FruviPesquisa.useTemplate(${t.id})`, 'lg-btn-glass lg-btn-sm')}<button type="button" class="pq-x" style="width:28px;height:28px" aria-label="Remover o modelo ${esc(t.name)}" onclick="FruviPesquisa.dropTemplate(${t.id})">${icon('<path d="M6 6l12 12M18 6 6 18"/>', 12)}</button></span>`).join('')}</div>` : ''}
      <div class="pq-new">
        <section class="pq-card" style="display:grid;gap:14px">
          <div class="pq-between"><div class="pq-h">Produtos</div><div class="pq-row">
            ${n ? btn('Limpar', 'FruviPesquisa.clear()', 'lg-btn-glass lg-btn-sm') : ''}${btn(allOn(visible()) ? 'Desmarcar visíveis' : 'Marcar visíveis', 'FruviPesquisa.group()', 'lg-btn-glass lg-btn-sm')}
            ${n ? btn('Salvar como estratégicos', 'FruviPesquisa.strategic()', 'lg-btn-glass lg-btn-sm') : ''}</div></div>
          <input class="fk-in" id="pq-busca" placeholder="Buscar produto ou categoria" value="${esc(R.q)}" oninput="FruviPesquisa.search(this.value)">
          <div class="pq-row">${groups.map(([l, list, call]) => `<button type="button" class="lg-btn-glass lg-btn-sm ${allOn(list) ? 'active' : ''}" onclick="${call}"><span>${esc(l)}</span><span style="opacity:.6">${list.length}</span></button>`).join('')}</div>
          <div class="pq-list" data-keep="produtos">${visible().map(p => `<label class="pq-pick">${photo(p)}<div><b>${esc(p.name)}</b><small>${esc(p.unit)} · ${p.lastSeen ? 'visto em ' + short(p.lastSeen) : 'sem referência'}</small></div><input type="checkbox" aria-label="${esc(p.name)}" ${f.ids.has(p.id) ? 'checked' : ''} onchange="FruviPesquisa.pick('${esc(p.id)}', this.checked)"></label>`).join('') || '<div class="pq-sub">Nenhum produto com esse nome.</div>'}</div>
        </section>
        <section class="pq-card" style="display:grid;gap:14px">
          <div class="pq-h">Como pesquisar</div>
          <div class="pq-fields">
            ${field('Nome da pesquisa', input('title', f.title, `maxlength="80" placeholder="${esc(s.models.find(m => m.key === f.model)?.label || 'Pesquisa')}"`), 1)}
            ${field('Região', input('region', f.region))}${field('Município', input('city', f.city))}
            ${field('Lojas desejadas (separe com ;)', input('establishments', f.establishments, 'placeholder="Vazio: as da região"'), 1)}
            ${field('Fontes por produto', input('wantedSources', f.wantedSources, 'inputmode="numeric"'))}${field('Mínimo de lojas', input('minIndependent', f.minIndependent, 'inputmode="numeric"'))}
            ${field('Preço vale por (dias)', input('maxAgeDays', f.maxAgeDays, 'inputmode="numeric"'))}${field('Prazo (dias)', input('dueDays', f.dueDays, 'inputmode="numeric"'))}
            ${field('Prioridade', `<select class="fk-in" id="pq-priority" onchange="FruviPesquisa.set('priority', this.value)">${options([['low', 'Baixa'], ['normal', 'Normal'], ['high', 'Alta']], f.priority)}</select>`)}
            ${field('Produtos por lote', input('batchSize', f.batchSize, 'inputmode="numeric"'))}
            ${field('Responsável', input('responsible', f.responsible, 'placeholder="Você"'), 1)}
          </div>
        </section>
      </div>
      <div class="pq-bar"><div><b>${n ? plural(n, 'produto', 'produtos') : 'Escolha os produtos'}</b>${lots > 1 ? ` <span class="pq-sub">em ${lots} lotes</span>` : ''}${over ? ` <span style="color:${Y}">a rápida vai até ${s.settings.quickLimit}</span>` : ''}</div>
        <div class="pq-row">${btn('Salvar modelo', 'FruviPesquisa.askTemplate()', 'lg-btn-glass', n ? '' : 'disabled')}${btn('Criar pesquisa', 'FruviPesquisa.create()', 'lg-btn-primary', n && !over && !s.settings.paused ? '' : 'disabled')}</div></div>`;
  }
  const setupBody = () => { const f = R.form; return { title: f.title, model: f.model === 'quick' || f.model === 'category' ? f.model : 'custom', criteria: { productIds: [...f.ids] }, region: f.region, city: f.city, establishments: f.establishments, wantedSources: num(f.wantedSources), minIndependent: num(f.minIndependent), maxAgeDays: num(f.maxAgeDays), dueDays: num(f.dueDays), priority: f.priority, responsible: f.responsible, batchSize: num(f.batchSize) }; };
  async function create() {
    const f = R.form, body = setupBody();
    if (!body.title) body.title = R.setup.models.find(m => m.key === f.model)?.label;
    const out = await run(() => api('/', 'POST', body));
    if (!out) return;
    R.form = blank(); R.area = 'pendentes'; paint();
    openSend(out.data.ids[0]);
  }

  /* ---------- pendentes ---------- */
  const OPEN = ['ready', 'exported', 'received', 'processing', 'review', 'partial', 'failed'];
  const name = r => esc(r.title) + (r.batchOf > 1 ? ` <span class="pq-sub">lote ${r.batchNo} de ${r.batchOf}</span>` : '');
  function requestCard(r, history) {
    const late = OPEN.includes(r.status) && at(r.expiresAtUtc) - Date.now() < 864e5;
    return `<article class="pq-card pq-req">
      <div style="min-width:0"><div class="pq-row"><b style="font-size:14.5px">${name(r)}</b>${chip(STATUS[r.status] || [r.status, N])}${r.priority === 'high' ? chip(['Prioridade alta', Y]) : ''}</div>
        <div class="pq-sub" style="margin-top:6px">${esc(r.city)} · ${esc(r.responsible)} · criada em ${short(r.createdAtUtc)}${OPEN.includes(r.status) ? ` · <span ${late ? `style="color:${Y}"` : ''}>prazo ${short(r.expiresAtUtc)}</span>` : r.finishedAtUtc ? ` · encerrada em ${short(r.finishedAtUtc)}` : ''}</div></div>
      <div><div class="pq-between" style="font-size:12px;margin-bottom:7px"><span>${r.answered} de ${plural(r.products, 'produto', 'produtos')}</span>${r.waiting ? `<span style="color:${Y}">${r.waiting} para conferir</span>` : r.accepted ? `<span>${plural(r.accepted, 'preço aceito', 'preços aceitos')}</span>` : ''}</div>
        <div class="pq-meter"><i style="width:${r.products ? r.answered * 100 / r.products : 0}%"></i></div></div>
      <div class="pq-acts">${!history && can('request') && ['ready', 'exported', 'partial', 'failed'].includes(r.status) ? btn(r.status === 'ready' ? 'Enviar para a IA' : 'Ver pedido', `FruviPesquisa.openSend('${r.id}')`, r.status === 'ready' ? 'lg-btn-primary lg-btn-sm' : 'lg-btn-glass lg-btn-sm') : ''}
        ${!history && can('import') && ['exported', 'partial', 'failed'].includes(r.status) ? btn('Enviar resultado', `FruviPesquisa.importFor('${r.id}')`, r.status === 'exported' ? 'lg-btn-primary lg-btn-sm' : 'lg-btn-glass lg-btn-sm') : ''}
        ${r.answered || r.waiting ? btn(r.status === 'review' ? 'Conferir' : 'Ver resultado', `FruviPesquisa.review('${r.id}')`, r.status === 'review' ? 'lg-btn-primary lg-btn-sm' : 'lg-btn-glass lg-btn-sm') : ''}
        ${!history && can('request') && !r.accepted && OPEN.includes(r.status) ? btn('Cancelar', `FruviPesquisa.askCancel('${r.id}')`, 'lg-btn-glass lg-btn-sm') : ''}</div></article>`;
  }
  function pendentesHtml() {
    const rows = R.list.filter(r => OPEN.includes(r.status)).sort((a, b) => (b.priority === 'high') - (a.priority === 'high') || at(a.expiresAtUtc) - at(b.expiresAtUtc) || a.batchNo - b.batchNo);
    return rows.map(r => requestCard(r)).join('') || empty('Nenhuma pesquisa em andamento', 'Escolha os produtos, copie o texto pronto e cole na ferramenta de IA que você já usa.', btn('Nova pesquisa', "FruviPesquisa.go('nova')", 'lg-btn-primary'));
  }

  /* ---------- importar ---------- */
  function importarHtml() {
    if (!can('import')) return empty('Só quem envia resultados usa esta parte', 'Peça para alguém com esse acesso enviar o arquivo.');
    const waiting = R.list.filter(r => ['exported', 'partial', 'failed', 'review'].includes(r.status)), s = R.send;
    if (!waiting.length) return empty('Nenhuma pesquisa esperando resultado', 'Copie o prompt ou baixe o pedido de uma pesquisa. Depois o resultado entra por aqui.', btn('Ver pendentes', "FruviPesquisa.go('pendentes')"));
    if (!waiting.some(r => r.id === s.id)) s.id = waiting.length === 1 ? waiting[0].id : '';
    return `<section class="pq-card" style="display:grid;gap:16px">
      <div><div class="pq-h">Enviar o resultado da pesquisa</div><div class="pq-sub" style="margin-top:4px">O arquivo é conferido antes de qualquer coisa. Nenhum preço da loja muda aqui.</div></div>
      <label class="pq-drop" ondragover="event.preventDefault();this.classList.add('over')" ondragleave="this.classList.remove('over')" ondrop="event.preventDefault();FruviPesquisa.file(event.dataTransfer.files[0])">
        <span style="color:#a1a1aa">${icon('<path d="M12 16V4M7 9l5-5 5 5"/><path d="M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/>', 26)}</span>
        <b>${s.name ? esc(s.name) : 'Escolher o arquivo .json'}</b><span class="pq-sub">${s.name ? 'Toque para trocar' : 'ou arraste para cá'}</span>
        <input type="file" id="pq-arquivo" accept=".json,application/json" style="position:absolute;width:1px;height:1px;opacity:0" onchange="FruviPesquisa.file(this.files[0])"></label>
      ${field('Ou cole a resposta', `<textarea class="fk-in pq-area" id="pq-colar" spellcheck="false" placeholder='{ "schema": "fruvi.research.result/1", ... }' oninput="FruviPesquisa.paste(this.value)">${s.name ? '' : esc(s.text.slice(0, 400000))}</textarea>`)}
      ${field('Pesquisa', `<select class="fk-in" id="pq-qual" onchange="FruviPesquisa.target(this.value)">${options([['', 'Escolha a pesquisa'], ...waiting.map(r => [r.id, `${r.title}${r.batchOf > 1 ? ` · lote ${r.batchNo} de ${r.batchOf}` : ''} · ${short(r.createdAtUtc)}`])], s.id)}</select>`)}
      <div class="pq-row" style="justify-content:flex-end">${btn(s.busy ? 'Enviando…' : 'Enviar resultado', 'FruviPesquisa.sendResult()', 'lg-btn-primary', s.text && s.id && !s.busy ? '' : 'disabled')}</div></section>`;
  }
  // a resposta da IA às vezes vem com texto em volta: aproveita só o bloco JSON
  const jsonOnly = t => { const a = t.indexOf('{'), b = t.lastIndexOf('}'); return a >= 0 && b > a ? t.slice(a, b + 1) : t; };
  function readText(text, fileName) {
    R.send.text = text; R.send.name = fileName || '';
    try { const id = JSON.parse(jsonOnly(text)).requestId; if (R.list.some(r => r.id === id)) R.send.id = id; } catch { /* o servidor explica o erro */ }
  }
  async function sendResult() {
    const s = R.send, id = s.id;
    s.busy = true; paint();
    const out = await run(async () => (await raw(`/${id}/result`, 'POST', new Blob([jsonOnly(s.text)]))).json());
    s.busy = false;
    if (!out) return paint();
    R.send = { id: '', text: '', name: '', busy: false };
    if (out.code === 'received') R.wait = id;
    review(id);
  }

  /* ---------- conferência ---------- */
  const clean = f => f.status === 'pending' && !f.flags.length;
  // ainda sem preço aceito e sem nada esperando decisão
  const missing = d => d.items.filter(i => !d.findings.some(f => f.itemId === i.itemId && ['accepted', 'pending'].includes(f.status))).map(i => i.itemId);
  function findingHtml(f, item) {
    const g = GRADE[f.grade], pending = f.status === 'pending', approve = can('approve');
    const cond = [f.wholesale ? 'Atacado' : '', f.conditionType !== 'none' ? COND[f.conditionType] : '', f.promoCondition].filter(Boolean).join(' · ');
    const each = f.quantity ? `${Number(f.quantity).toLocaleString('pt-BR')} ${esc(f.unit)}` : esc(f.unit);
    return `<div class="pq-find ${f.status === 'rejected' ? 'off' : ''}" data-finding="${f.id}">
      ${clean(f) && approve ? `<input type="checkbox" aria-label="Selecionar ${esc(f.establishment)}, ${esc(item.name)}" ${R.sel.has(f.id) ? 'checked' : ''} onchange="FruviPesquisa.select(${f.id}, this.checked)">` : '<span></span>'}
      <div style="min-width:0"><b>${esc(f.establishment || 'Loja não informada')}</b><small>${esc(f.productName)}</small><small>${esc(f.region || 'cidade não informada')} · ${day(f.collectedOn)}</small></div>
      <div><div class="price">${f.normalPrice != null ? brl(f.normalPrice) : f.promoPrice != null ? brl(f.promoPrice) : 'Sem preço'}</div><small>por ${each}</small>${f.normalPrice != null && f.promoPrice != null ? `<small>promoção ${brl(f.promoPrice)}</small>` : ''}${f.pricePerUnit != null && (f.quantity !== 1 || item.saleUnit !== '1 ' + f.unit) ? `<small>${brl(f.pricePerUnit)} em ${esc(item.saleUnit)}</small>` : ''}</div>
      <div class="what" style="display:grid;gap:7px;min-width:0"><div class="pq-row"><button type="button" class="pq-grade" style="--c:${g[1]}" onclick="FruviPesquisa.openFinding(${f.id})" aria-label="Qualidade ${f.quality} de 100. Ver detalhes"><i>${f.status === 'invalid' ? '!' : f.quality}</i><span>${f.status === 'invalid' ? 'Precisa corrigir' : g[0]} · ${SOURCE[f.sourceType] || ''}</span></button></div>
        ${f.status === 'invalid' ? `<small style="color:${Y}">${esc(f.problem)}</small>` : ''}${cond ? `<small>${esc(cond)}</small>` : ''}
        ${f.flags.length ? `<div class="pq-row" style="gap:5px">${f.flags.map(k => chip([FLAGS[k] || k, Y])).join('')}</div>` : ''}${f.corrections.length ? '<small>Corrigido à mão</small>' : ''}</div>
      <div class="pq-acts">${/^https:\/\//i.test(f.sourceUrl) ? `<a class="lg-btn-glass lg-btn-sm" href="${esc(f.sourceUrl)}" target="_blank" rel="noopener noreferrer nofollow">Abrir fonte</a>` : ''}
        ${approve && (pending || f.status === 'invalid') ? btn('Corrigir', `FruviPesquisa.openFix(${f.id})`, 'lg-btn-glass lg-btn-sm') + btn('Recusar', `FruviPesquisa.decide('reject', ${f.id})`, 'lg-btn-glass lg-btn-sm') : ''}
        ${approve && pending ? btn('Aceitar', `FruviPesquisa.accept(${f.id})`, 'lg-btn-primary lg-btn-sm') : ''}
        ${f.status === 'accepted' || f.status === 'rejected' ? chip(f.status === 'accepted' ? ['Aceito', G] : ['Recusado', N]) + (approve ? btn('Desfazer', `FruviPesquisa.decide('undo', ${f.id})`, 'lg-btn-glass lg-btn-sm') : '') : ''}</div></div>`;
  }
  function conferenciaHtml() {
    const withResult = R.list.filter(r => r.answered || r.waiting || r.accepted || ['received', 'processing'].includes(r.status));
    if (!withResult.length) return empty('Nada para conferir ainda', 'Quando um resultado chegar, os preços aparecem aqui com foto, loja, data e fonte.', btn('Importar resultados', "FruviPesquisa.go('importar')"));
    if (!withResult.some(r => r.id === R.open)) R.open = (withResult.find(r => r.status === 'review') || withResult[0]).id;
    const d = R.detail[R.open], r = withResult.find(x => x.id === R.open);
    const head = `<div class="pq-between"><div style="flex:1 1 280px;max-width:480px">${`<select class="fk-in" id="pq-conf" aria-label="Pesquisa" onchange="FruviPesquisa.review(this.value)">${options(withResult.map(x => [x.id, `${x.title}${x.batchOf > 1 ? ` · lote ${x.batchNo} de ${x.batchOf}` : ''} · ${short(x.createdAtUtc)}${x.waiting ? ` · ${x.waiting} para conferir` : ''}`]), R.open)}</select>`}</div>${chip(STATUS[r.status])}</div>`;
    if (!d) { api('/' + R.open).then(x => { R.detail[x.request.id] = x; paint(); }).catch(e => { fail(e); paint(); }); return head + '<div class="pq-card pq-empty"><p>Carregando…</p></div>'; }
    const s = d.summary, ready = d.findings.filter(clean), picked = ready.filter(f => R.sel.has(f.id));
    const FILTERS = [['decidir', 'Para decidir', i => i.fs.some(f => f.status === 'pending' || f.status === 'invalid')], ['aviso', 'Com aviso', i => i.fs.some(f => (f.status === 'pending' && f.flags.length) || f.status === 'invalid')], ['sem', 'Sem preço', i => !i.fs.some(f => f.status === 'pending' || f.status === 'accepted')], ['todos', 'Todos', () => true]];
    const items = d.items.map(i => ({ ...i, fs: d.findings.filter(f => f.itemId === i.itemId) }));
    const filter = R.filter === 'decidir' && !items.some(FILTERS[0][2]) ? 'todos' : R.filter;
    const shown = items.filter(FILTERS.find(f => f[0] === filter)[2]);
    const notes = d.imports.flatMap(i => i.notes.map(n => ({ ...n, file: i.id })));
    const failed = d.imports.filter(i => i.status === 'failed');
    const left = missing(d).length;
    return head + `
      <div class="pq-kpis">${[[s.requested, 'pedidos'], [s.found, 'encontrados'], [s.withoutResult, 'sem resultado'], [s.validSources, 'fontes válidas'], [s.rejectedSources, 'fontes rejeitadas'], [s.review, 'para revisar'], ...(s.accepted ? [[s.below, 'abaixo do mercado'], [s.above, 'acima do mercado'], [s.competitive, 'competitivos'], ...(s.raise == null ? [] : [[s.raise, 'podem subir']])] : [])].map(([n, l]) => `<div class="pq-kpi"><b>${n}</b><span>${l}</span></div>`).join('')}</div>
      ${failed.length ? `<div class="pq-msg bad">Um arquivo não pôde ser conferido: ${esc(failed.at(-1).error)}</div>` : ''}
      ${notes.length ? `<details class="pq-msg warn"><summary style="cursor:pointer">${plural(notes.length, 'aviso', 'avisos')} no arquivo recebido</summary><div style="margin-top:8px;display:grid;gap:4px;color:#d4d4d8">${notes.slice(0, 40).map(n => `<div>${esc(items.find(i => i.itemId === n.itemId)?.name || n.itemId || 'arquivo')}: ${esc(n.text)}</div>`).join('')}</div></details>` : ''}
      <div class="pq-between"><div class="pq-row">${FILTERS.map(([k, l, t]) => { const n = items.filter(t).length; return n || k === 'todos' ? `<button type="button" class="lg-btn-glass lg-btn-sm ${filter === k ? 'active' : ''}" onclick="FruviPesquisa.setFilter('${k}')"><span>${l}</span><span style="opacity:.6">${n}</span></button>` : ''; }).join('')}</div>
        <div class="pq-row">${can('approve') && ready.length ? btn(picked.length ? `Aceitar ${plural(picked.length, 'selecionado', 'selecionados')}` : `Selecionar ${ready.length} sem aviso`, picked.length ? 'FruviPesquisa.acceptSelected()' : 'FruviPesquisa.selectClean()', picked.length ? 'lg-btn-primary lg-btn-sm' : 'lg-btn-glass lg-btn-sm') : ''}
          ${can('request') && left ? btn(`Pesquisar de novo ${left}`, 'FruviPesquisa.askAgain()', 'lg-btn-glass lg-btn-sm') : ''}${can('approve') && r.status === 'partial' ? btn('Encerrar', 'FruviPesquisa.askClose()', 'lg-btn-glass lg-btn-sm') : ''}</div></div>
      ${shown.map(i => `<article class="pq-card pq-prod"><header>${photo(i)}<div><b style="font-size:14.5px">${esc(i.name)}</b><div class="pq-sub">${esc(i.saleUnit)}${i.price != null ? ` · na Fruvi ${brl(i.price)}` : ''}${i.median != null && i.accepted ? ` · mercado ${brl(i.median)}` : ''}</div></div>
          <div class="pq-row" style="justify-content:flex-end">${i.position && POSITION[i.position] ? chip(POSITION[i.position]) : ''}${chip(ITEM[i.status])}</div></header>
        ${i.reason && !i.fs.length ? `<div class="pq-sub" style="padding:0 18px 15px 75px">${esc(i.reason)}</div>` : ''}${i.fs.map(f => findingHtml(f, i)).join('')}</article>`).join('') || empty('Nada neste filtro', 'Escolha outro filtro para ver os demais produtos.')}
      ${s.accepted ? `<div class="pq-msg">Os preços aceitos já entram na conta do mercado. Para mudar o preço da loja, gere as sugestões e decida na Caixa de aprovação.</div>` : ''}
      <details class="pq-sub"><summary style="cursor:pointer">Arquivos recebidos</summary><div class="pq-table" style="margin-top:6px">${d.imports.map(i => `<div class="pq-between"><span>${when(i.receivedAtUtc)} · ${esc(i.sentBy.replace('equipe: ', ''))} · origem declarada: ${esc(i.declaredOrigin || 'não informada')}</span>${btn('Baixar', `FruviPesquisa.download('/${R.open}/imports/${i.id}/file')`, 'lg-btn-glass lg-btn-sm')}</div>`).join('')}</div></details>`;
  }

  /* ---------- histórico e cobertura ---------- */
  function historicoHtml() {
    const q = R.hq.toLowerCase(), rows = R.list.filter(r => !q || (r.title + ' ' + r.responsible + ' ' + r.city).toLowerCase().includes(q));
    if (!R.list.length) return empty('Nenhuma pesquisa ainda', 'Toda pesquisa fica guardada aqui, com quem pediu, quem enviou e quem aceitou cada preço.', can('request') ? btn('Nova pesquisa', "FruviPesquisa.go('nova')", 'lg-btn-primary') : '');
    return `<input class="fk-in" id="pq-hist" placeholder="Buscar por nome, responsável ou cidade" value="${esc(R.hq)}" oninput="FruviPesquisa.hsearch(this.value)">${rows.map(r => requestCard(r, true)).join('') || empty('Nada encontrado', 'Tente outro nome.')}`;
  }
  const CSTATE = { no_reference: ['Sem referência', N], not_comparable: ['Não compara', N], expired: ['Vencida', Y], few: ['Poucas lojas', Y], ok: ['Em dia', G] };
  function coberturaHtml() {
    const c = R.cover;
    if (!c) { api('/coverage').then(x => { R.cover = x; paint(); }).catch(e => { fail(e); paint(); }); return '<div class="pq-card pq-empty"><p>Carregando…</p></div>'; }
    const len = 2 * Math.PI * 56, top = Math.max(...c.history.map(h => h.pct), 1), states = [['pend', 'Pendentes'], ['no_reference', 'Sem referência'], ['expired', 'Vencidas'], ['few', 'Poucas lojas'], ['ok', 'Em dia'], ['all', 'Todos']];
    const test = k => p => k === 'all' || (k === 'pend' ? p.state !== 'ok' : k === 'no_reference' ? ['no_reference', 'not_comparable'].includes(p.state) : p.state === k);
    if (R.cstate === 'all' && !R.cset) R.cstate = c.products.some(test('pend')) ? 'pend' : 'all';
    const rows = c.products.filter(test(R.cstate)), n = R.csel.size;
    return `<div class="pq-cover">
        <section class="pq-card" style="display:flex;align-items:center;gap:22px;flex-wrap:wrap"><div class="pq-ring" role="img" aria-label="${pct(c.recentPct)} do catálogo com preço recente"><svg viewBox="0 0 132 132" width="132" height="132"><circle cx="66" cy="66" r="56" fill="none" stroke="rgba(255,255,255,.08)" stroke-width="11"/><circle cx="66" cy="66" r="56" fill="none" stroke="${G}" stroke-width="11" stroke-linecap="round" stroke-dasharray="${len * c.recentPct / 100} ${len}" transform="rotate(-90 66 66)" ${c.recentPct ? '' : 'opacity="0"'}/></svg><b>${pct(c.recentPct)}</b></div>
          <div style="flex:1;min-width:180px"><div class="pq-h">Catálogo com preço recente</div><div class="pq-sub" style="margin-top:5px">${c.recent} de ${plural(c.total, 'produto', 'produtos')}.<br>Última pesquisa: ${c.lastResearch ? day(c.lastResearch) : 'nenhuma ainda'}.<br>Último preço visto: ${day(c.lastCollected)}.</div></div></section>
        <section class="pq-card"><div class="pq-h" style="margin-bottom:12px">Últimas 8 semanas</div><div class="pq-bars">${c.history.map(h => `<div title="${day(h.day)}: ${h.covered} produtos, ${h.collected} preços vistos na semana"><span>${pct(h.pct)}</span><i style="height:${Math.round(h.pct / top * 78)}px"></i><span>${short(h.day)}</span></div>`).join('')}</div></section></div>
      <div class="pq-kpis">${[[c.noReference, 'sem referência'], [c.expired, 'com referência vencida'], [c.few, 'com poucas lojas'], [c.stores.length, 'lojas pesquisadas']].map(([k, l]) => `<div class="pq-kpi"><b>${k}</b><span>${l}</span></div>`).join('')}</div>
      <section class="pq-card" style="display:grid;gap:14px"><div class="pq-between"><div class="pq-h">Produtos</div>${can('request') && rows.length ? btn(rows.every(p => R.csel.has(p.id)) ? 'Desmarcar todos' : 'Marcar todos', 'FruviPesquisa.coverAll()', 'lg-btn-glass lg-btn-sm') : ''}</div>
        <div class="pq-row">${states.map(([k, l]) => { const t = c.products.filter(test(k)).length; return t ? `<button type="button" class="lg-btn-glass lg-btn-sm ${R.cstate === k ? 'active' : ''}" onclick="FruviPesquisa.coverState('${k}')"><span>${l}</span><span style="opacity:.6">${t}</span></button>` : ''; }).join('')}</div>
        <div class="pq-list" data-keep="cobertura">${rows.map(p => `<label class="pq-pick">${photo(p)}<div><b>${esc(p.name)}</b><small style="color:${CSTATE[p.state][1]}">${CSTATE[p.state][0]}${p.stores ? ` · ${plural(p.stores, 'loja', 'lojas')}` : ''}${p.last ? ` · ${short(p.last)}` : ''}</small></div>${can('request') ? `<input type="checkbox" aria-label="${esc(p.name)}" ${R.csel.has(p.id) ? 'checked' : ''} onchange="FruviPesquisa.coverPick('${esc(p.id)}', this.checked)">` : ''}</label>`).join('')}</div></section>
      ${c.stores.length ? `<section class="pq-card"><div class="pq-h" style="margin-bottom:6px">Lojas pesquisadas</div><div class="pq-table">${c.stores.map(s => `<div class="pq-between"><b>${esc(s.name)}</b><span class="pq-sub">${plural(s.products, 'produto', 'produtos')} · último preço em ${short(s.last)}</span></div>`).join('')}</div></section>` : ''}
      ${n ? `<div class="pq-bar"><b>${plural(n, 'produto escolhido', 'produtos escolhidos')}</b><div class="pq-row">${btn('Limpar', 'FruviPesquisa.coverClear()')}${btn('Pesquisar estes', 'FruviPesquisa.coverResearch()', 'lg-btn-primary')}</div></div>` : ''}`;
  }

  /* ---------- pop-ups (sempre no centro) ---------- */
  function root() { let el = document.getElementById('fcModal'); if (!el) { el = document.createElement('div'); el.id = 'fcModal'; document.body.appendChild(el); } return el; }
  function close() { if (!R.modal) return; R.modal = null; root().innerHTML = ''; }
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && R.modal && !document.querySelector('.fk-menu')) close(); });
  function pop(title, main, foot, small) {
    R.modal = R.modal || {};
    root().innerHTML = `<div class="fixed inset-0 z-[90] flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-label="${esc(title)}">
      <div class="anim-fade absolute inset-0 bg-black/75 backdrop-blur-md" onclick="FruviPesquisa.close()"></div>
      <div class="anim-pop os-glass fk-pop pq-pop ${small ? 'sm' : ''}"><header><h3 style="font-size:17px;font-weight:600;color:#fff;letter-spacing:-.015em">${esc(title)}</h3><button type="button" class="pq-x" aria-label="Fechar" onclick="FruviPesquisa.close()">${icon('<path d="M6 6l12 12M18 6 6 18"/>', 15)}</button></header>
      <main>${main}</main>${foot ? `<footer>${foot}</footer>` : ''}</div></div>`;
  }
  const popError = e => { const m = root().querySelector('main'); if (!m) return; m.querySelector('.pq-msg.bad')?.remove(); m.insertAdjacentHTML('afterbegin', `<div class="pq-msg bad" role="alert">${esc(e.message || e)}</div>`); m.scrollTop = 0; };
  const ask = (title, text, label, go) => { R.modal = { go }; pop(title, `<div class="pq-sub" style="font-size:13.5px;color:#d4d4d8">${text}</div>`, btn('Voltar', 'FruviPesquisa.close()') + btn(label, 'FruviPesquisa.confirm()', 'lg-btn-primary'), 1); };

  async function openSend(id) {
    const r = R.list.find(x => x.id === id);
    if (!r) return;
    R.modal = { send: id, text: '' };
    pop(r.title + (r.batchOf > 1 ? ` · lote ${r.batchNo} de ${r.batchOf}` : ''), '<div class="pq-sub">Preparando o texto…</div>');
    try { const out = await api(`/${id}/export`, 'POST', { format: 'prompt', tool: R.tool }); if (R.modal?.send !== id) return; R.modal.text = out.text; R.modal.products = out.products; paintSend(); load(true); }
    catch (e) { popError(e); }
  }
  function paintSend(copied) {
    const id = R.modal.send, r = R.list.find(x => x.id === id);
    pop(r.title + (r.batchOf > 1 ? ` · lote ${r.batchNo} de ${r.batchOf}` : ''), `
      <div class="pq-nav" style="width:max-content;max-width:100%">${R.setup.tools.map(t => `<button type="button" class="${R.tool === t.key ? 'on' : ''}" onclick="FruviPesquisa.tool('${t.key}')">${esc(t.label)}</button>`).join('')}</div>
      <div class="pq-sub">Cole o texto na sua ferramenta de IA. Quando ela devolver o arquivo, envie em Importar resultados. O pedido leva ${plural(R.modal.products, 'produto', 'produtos')} e nenhum dado interno da Fruvi.</div>
      <textarea class="fk-in pq-area" id="pq-prompt" readonly aria-label="Texto da pesquisa" style="min-height:min(300px,38vh)">${esc(R.modal.text)}</textarea>`,
      btn('Baixar pedido', `FruviPesquisa.exportFile('json')`) + btn('Baixar tudo (ZIP)', `FruviPesquisa.exportFile('zip')`) + btn(copied ? 'Copiado' : 'Copiar prompt de pesquisa', 'FruviPesquisa.copy()', 'lg-btn-primary'));
  }
  async function copy() {
    const text = R.modal.text;
    try { await navigator.clipboard.writeText(text); }
    catch { const t = document.getElementById('pq-prompt'); t.focus(); t.select(); document.execCommand('copy'); }
    paintSend(true); setTimeout(() => R.modal?.send && paintSend(), 2200);
  }
  async function save(res) {
    const blob = await res.blob(), a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = /filename="?([^";]+)/.exec(res.headers.get('content-disposition') || '')?.[1] || 'pesquisa.json';
    a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 4000);
  }

  const finding = id => R.detail[R.open]?.findings.find(f => f.id === id);
  const shownPrice = f => f.normalPrice != null ? brl(f.normalPrice) : brl(f.promoPrice);
  const FIELD = { establishment: 'Loja', region: 'Cidade', productName: 'Nome no anúncio', variety: 'Variedade', classification: 'Tipo', unit: 'Unidade', quantity: 'Quantidade', packaging: 'Embalagem', wholesale: 'Atacado', normalPrice: 'Preço normal', promoPrice: 'Preço promocional', conditionType: 'Condição', promoCondition: 'Detalhe da condição', collectedOn: 'Data da coleta', validUntil: 'Válido até', sourceUrl: 'Link', sourceType: 'Tipo de fonte', evidence: 'Evidência' };
  function openFinding(id) {
    const f = finding(id), o = f.original || {};
    R.modal = { finding: id };
    pop(f.establishment || 'Preço recebido', `
      ${f.status === 'invalid' ? `<div class="pq-msg warn">${esc(f.problem)}</div>` : `<div class="fk-sec" style="display:grid;gap:12px"><div class="pq-between"><div class="fk-title">Qualidade da referência</div>${chip([`${f.quality} de 100 · ${GRADE[f.grade][0]}`, GRADE[f.grade][1]])}</div>
        ${f.parts.map(p => `<div class="pq-part"><span>${esc(p.label)}</span><div class="pq-meter"><i style="width:${p.points * 100 / p.of}%"></i></div><span style="text-align:right;font-variant-numeric:tabular-nums">${p.points}/${p.of}</span>${p.note ? `<small>${esc(p.note)}</small>` : ''}</div>`).join('')}
        ${f.declaredConfidence ? `<div class="fk-help">A ferramenta declarou confiança ${esc(CONF[f.declaredConfidence] || f.declaredConfidence)}. Isso não entra na nota.</div>` : ''}</div>`}
      <div class="fk-sec"><div class="fk-title">Evidência</div><div class="pq-sub" style="margin-top:6px;overflow-wrap:anywhere">${esc(f.evidence || 'não informada')}<br>${esc(f.sourceUrl || 'sem link')}</div></div>
      ${f.corrections.length ? `<div class="fk-sec"><div class="fk-title">Correções</div><div class="pq-table" style="margin-top:4px">${f.corrections.map(c => `<div class="pq-sub"><b>${FIELD[c.field] || esc(c.field)}</b>: ${esc(c.from || 'vazio')} → ${esc(c.to || 'vazio')}<br>${esc(c.by.replace('equipe: ', ''))}, ${when(c.atUtc)}: ${esc(c.reason)}</div>`).join('')}</div></div>` : ''}
      <details class="fk-sec"><summary class="fk-title" style="cursor:pointer">Como chegou no arquivo</summary><div class="pq-table" style="margin-top:6px">${Object.entries(o).filter(([, v]) => typeof v !== 'object' || v === null).map(([k, v]) => `<div class="pq-between" style="padding:7px 0"><span class="pq-sub">${esc(FIELD[k] || k)}</span><span style="overflow-wrap:anywhere;text-align:right;max-width:70%">${esc(v === null || v === '' ? 'vazio' : v)}</span></div>`).join('')}</div></details>
      ${f.decidedBy ? `<div class="fk-help">Última decisão: ${esc(f.decidedBy.replace('equipe: ', ''))}, ${when(f.decidedAtUtc)}${f.decisionNote ? `. ${esc(f.decisionNote)}` : ''}</div>` : ''}`,
      /^https:\/\//i.test(f.sourceUrl) ? `<a class="lg-btn-primary" href="${esc(f.sourceUrl)}" target="_blank" rel="noopener noreferrer nofollow">Abrir fonte</a>` : '', 1);
  }
  function openFix(id) {
    const f = finding(id), i = (key, extra = '') => `<input class="fk-in" id="fix-${key}" value="${esc(f[key] == null ? '' : typeof f[key] === 'number' ? String(f[key]).replace('.', ',') : f[key])}" ${extra}>`, sel = (key, list) => `<select class="fk-in" id="fix-${key}">${options(list, f[key])}</select>`;
    R.modal = { fix: id };
    pop('Corrigir preço', `<div class="pq-sub">O valor recebido continua guardado, junto com o seu nome.</div><div class="pq-fields">
      ${field('Loja', i('establishment'))}${field('Cidade', i('region'))}${field('Nome no anúncio', i('productName'), 1)}
      ${field('Preço normal (R$)', i('normalPrice', 'inputmode="decimal"'))}${field('Preço promocional (R$)', i('promoPrice', 'inputmode="decimal"'))}
      ${field('Quantidade', i('quantity', 'inputmode="decimal"'))}${field('Unidade', sel('unit', [['kg', 'kg'], ['g', 'gramas'], ['un', 'unidade'], ['dz', 'dúzia'], ...(['kg', 'g', 'un', 'dz'].includes(f.unit) ? [] : [[f.unit, f.unit || 'não informada']])]))}
      ${field('Embalagem', sel('packaging', Object.entries(PACK)))}${field('Variedade', i('variety'))}
      ${field('Tipo', sel('classification', [['conventional', 'Convencional'], ['organic', 'Orgânico']]))}${field('Tipo de fonte', sel('sourceType', Object.entries(SOURCE)))}
      ${field('Condição', sel('conditionType', Object.entries(COND)))}${field('Detalhe da condição', i('promoCondition'))}
      ${field('Data da coleta', i('collectedOn', 'type="date"'))}${field('Válido até', i('validUntil', 'type="date"'))}
      ${field('Link da fonte', i('sourceUrl'), 1)}${field('Evidência', i('evidence'), 1)}
      <label class="pq-row wide" style="grid-column:1/-1;cursor:pointer"><input type="checkbox" id="fix-wholesale" ${f.wholesale ? 'checked' : ''}><span>Preço de atacado</span></label>
      ${field('Motivo da correção', '<input class="fk-in" id="fix-reason" maxlength="200" placeholder="Ex.: conferi no site">', 1)}</div>`,
      btn('Voltar', 'FruviPesquisa.close()') + btn('Salvar correção', 'FruviPesquisa.saveFix()', 'lg-btn-primary'));
  }
  async function saveFix() {
    const f = finding(R.modal.fix), v = k => document.getElementById('fix-' + k).value.trim(), body = { version: f.version, reason: v('reason'), clear: [] };
    for (const k of ['establishment', 'region', 'productName', 'variety', 'classification', 'unit', 'packaging', 'conditionType', 'promoCondition', 'sourceUrl', 'sourceType', 'evidence']) if (v(k) !== (f[k] ?? '')) body[k] = v(k);
    for (const k of ['normalPrice', 'promoPrice', 'quantity']) { const n = num(v(k)); if (v(k) && n === null) return popError(`${FIELD[k]}: use só números.`); if (n !== (f[k] ?? null)) n === null ? body.clear.push(k) : body[k] = n; }
    for (const k of ['collectedOn', 'validUntil']) if (v(k) !== (f[k] ?? '')) v(k) ? body[k] = v(k) : body.clear.push(k);
    const w = document.getElementById('fix-wholesale').checked; if (w !== f.wholesale) body.wholesale = w;
    try { const out = await api(`/${R.open}/findings/${f.id}`, 'PATCH', body); close(); R.msg = out.message; R.error = ''; await load(true); } catch (e) { popError(e); }
  }

  const decide = (action, ids, confirm) => run(() => api(`/${R.open}/decide`, 'POST', { ids: [].concat(ids), action, confirm: !!confirm }), action === 'accept' ? undefined : '').then(o => { [].concat(ids).forEach(i => R.sel.delete(i)); return o; });
  function accept(id) {
    const f = finding(id);
    if (!f.flags.length) return decide('accept', id);
    ask('Aceitar mesmo com aviso?', `<b>${esc(f.establishment)}</b>, ${shownPrice(f)}<div class="pq-row" style="margin-top:12px">${f.flags.map(k => chip([FLAGS[k] || k, Y])).join('')}</div><div style="margin-top:12px">Confira a fonte antes. O preço da loja não muda.</div>`, 'Aceitar', () => decide('accept', id, true));
  }

  function openSettings() {
    const s = R.setup.settings, i = (key, v = s[key]) => `<input class="fk-in" id="set-${key}" value="${esc(typeof v === 'number' ? String(v).replace('.', ',') : v)}">`;
    R.modal = { settings: 1 };
    pop('Configurar pesquisas', `
      <div class="fk-sec"><label class="pq-between" style="cursor:pointer;flex-wrap:nowrap"><span><span class="fk-title">Pausar a central</span><br><span class="fk-help">Nada novo entra ou sai. Loja, pedidos e pagamentos seguem normais.</span></span><input type="checkbox" class="fk-switch" id="set-paused" ${s.paused ? 'checked' : ''}></label></div>
      <div class="fk-sec" style="display:grid;gap:13px"><div class="fk-title">Valores que já vêm preenchidos</div><div class="pq-fields">${field('Região', i('region'))}${field('Município', i('city'))}${field('Lojas de sempre (separe com ;)', i('establishments'), 1)}
        ${field('Fontes por produto', i('wantedSources'))}${field('Mínimo de lojas', i('minIndependent'))}${field('Preço vale por (dias)', i('maxAgeDays'))}${field('Prazo (dias)', i('dueDays'))}${field('Limite da pesquisa rápida', i('quickLimit'))}${field('Produtos por lote', i('batchSize'))}</div></div>
      <div class="fk-sec" style="display:grid;gap:13px"><div class="fk-title">Quando avisar</div><div class="pq-fields">${field('Muito barato: abaixo de (% do mercado)', i('lowRatio', Math.round(s.lowRatio * 100)))}${field('Muito caro: acima de (% do mercado)', i('highRatio', Math.round(s.highRatio * 100)))}${field('Tamanho máximo do arquivo (KB)', i('maxFileKb'), 1)}</div></div>`,
      btn('Voltar', 'FruviPesquisa.close()') + btn('Salvar', 'FruviPesquisa.saveSettings()', 'lg-btn-primary'));
  }
  async function saveSettings() {
    const v = k => document.getElementById('set-' + k).value.trim(), n = k => num(v(k));
    try {
      await api('/settings', 'PATCH', { version: R.setup.settings.version, paused: document.getElementById('set-paused').checked, region: v('region'), city: v('city'), establishments: v('establishments'), wantedSources: n('wantedSources'), minIndependent: n('minIndependent'), maxAgeDays: n('maxAgeDays'), dueDays: n('dueDays'), quickLimit: n('quickLimit'), batchSize: n('batchSize'), lowRatio: n('lowRatio') / 100, highRatio: n('highRatio') / 100, maxFileKb: n('maxFileKb') });
      close(); R.form = null; R.msg = 'Configuração salva.'; R.error = ''; await load(true);
    } catch (e) { popError(e); }
  }

  /* ---------- casca ---------- */
  function html(seg) {
    if (seg !== undefined) R.seg = seg;
    if (R.denied) return '<div id="pqRoot"></div>';
    if (!R.setup || !R.form) { load(); return `<div id="pqRoot" class="pq"><div class="pq-card pq-empty"><p>${esc(R.error || 'Carregando…')}</p></div></div>`; }
    load();
    const count = { pendentes: R.list.filter(r => ['ready', 'exported', 'partial', 'failed'].includes(r.status)).length, conferencia: R.list.filter(r => r.status === 'review').length };
    const body = { nova: novaHtml, pendentes: pendentesHtml, importar: importarHtml, conferencia: conferenciaHtml, historico: historicoHtml, cobertura: coberturaHtml }[R.area]();
    return `<div id="pqRoot" class="pq">
      <div class="pq-top">${R.seg || ''}<nav class="pq-nav" data-keep="nav" aria-label="Pesquisas">${AREAS.map(([k, l]) => `<button type="button" class="${R.area === k ? 'on' : ''}" ${R.area === k ? 'aria-current="page"' : ''} onclick="FruviPesquisa.go('${k}')">${l}${count[k] ? `<i>${count[k]}</i>` : ''}</button>`).join('')}</nav>${can('approve') ? `<button type="button" class="lg-btn-glass pq-cfg" aria-label="Configurar pesquisas" onclick="FruviPesquisa.openSettings()">${icon('<path d="M4 7h10M18 7h2M4 17h2M10 17h10"/><circle cx="16" cy="7" r="2.4"/><circle cx="8" cy="17" r="2.4"/>', 15)}<span>Configurar</span></button>` : ''}</div>
      ${R.setup.settings.paused ? '<div class="pq-msg warn">A central de pesquisas está pausada. A loja segue normal.</div>' : ''}
      ${R.error ? `<div class="pq-msg bad" role="alert">${esc(R.error)}</div>` : R.msg ? `<div class="pq-msg" role="status">${esc(R.msg)}</div>` : ''}${body}</div>`;
  }
  function go(area) { R.area = area; R.msg = ''; R.error = ''; R.sel.clear(); if (area === 'cobertura') R.cover = null; paint(); load(true); centerNav(); }
  // só a barra anda; a página não pode ir para o lado
  function centerNav() { const n = document.querySelector('#pqRoot .pq-nav'), on = n?.querySelector('.on'); if (on) n.scrollLeft = on.offsetLeft - n.offsetLeft - (n.clientWidth - on.offsetWidth) / 2; }
  function review(id) { const msg = R.msg; R.open = id; R.filter = 'decidir'; delete R.detail[id]; go('conferencia'); R.msg = msg; }

  window.FruviPesquisa = {
    html, go, review, close, create, openSend, copy, sendResult, openFinding, openFix, saveFix, accept, openSettings, saveSettings,
    set(k, v) { R.form[k] = v; },
    start(ids) { if (R.setup) R.form = { ...blank(), model: 'custom', ids: new Set(ids) }; else R.want = ids; go('nova'); },
    model(m) { R.form.model = m; if (m === 'category' || m === 'custom') R.form.ids = new Set(); else R.form.ids = new Set(byModel(m)); paint(); },
    pick(id, on) { on ? R.form.ids.add(id) : R.form.ids.delete(id); paint(); },
    clear() { R.form.ids.clear(); paint(); },
    group(kind, key) {
      const cats = [...new Set(R.setup.products.map(p => p.category))].sort();
      const list = kind === 'tag' ? R.setup.products.filter(p => p.tags.includes(key)) : kind === 'cat' ? R.setup.products.filter(p => p.category === cats[key]) : visible(), on = allOn(list);
      list.forEach(p => on ? R.form.ids.delete(p.id) : R.form.ids.add(p.id)); paint();
    },
    search(v) { R.q = v; paint(); }, hsearch(v) { R.hq = v; paint(); },
    strategic() { const ids = [...R.form.ids]; run(() => api('/strategic', 'PUT', { productIds: ids }), `${plural(ids.length, 'produto marcado', 'produtos marcados')} como estratégicos.`); },
    askTemplate() { R.modal = { go: async () => { const n = document.getElementById('pq-tpl').value.trim(); try { await api('/templates', 'POST', { name: n, setup: { ...setupBody(), title: R.form.title || n, model: R.form.model } }); close(); R.msg = 'Modelo salvo. Ele não pesquisa nada sozinho.'; await load(true); } catch (e) { popError(e); } }, keep: 1 }; pop('Salvar modelo', field('Nome do modelo', '<input class="fk-in" id="pq-tpl" maxlength="60" placeholder="Ex.: frutas da semana">'), btn('Voltar', 'FruviPesquisa.close()') + btn('Salvar', 'FruviPesquisa.confirm()', 'lg-btn-primary'), 1); document.getElementById('pq-tpl').focus(); },
    useTemplate(id) { const t = R.setup.templates.find(x => x.id === id), s = t.setup, b = blank(); R.form = { ...b, ...Object.fromEntries(Object.entries(s).filter(([k, v]) => k in b && v != null)), model: t.model, ids: new Set((s.criteria?.productIds || []).filter(x => R.setup.products.some(p => p.id === x))) }; paint(); },
    dropTemplate(id) { const t = R.setup.templates.find(x => x.id === id); ask('Remover modelo?', `<b>${esc(t.name)}</b> sai da lista. As pesquisas já feitas continuam.`, 'Remover', () => run(() => api('/templates/' + id, 'DELETE'), 'Modelo removido.')); },
    confirm() { const { go: work, keep } = R.modal; if (!keep) close(); work(); },
    tool(k) { R.tool = k; const id = R.modal.send; api(`/${id}/export`, 'POST', { format: 'prompt', tool: k }).then(o => { if (R.modal?.send === id) { R.modal.text = o.text; paintSend(); } }).catch(popError); },
    async exportFile(format) { try { await save(await raw(`/${R.modal.send}/export`, 'POST', JSON.stringify({ format }))); } catch (e) { popError(e); } },
    async download(path) { try { await save(await raw(path)); } catch (e) { fail(e); paint(); } },
    importFor(id) { R.send = { id, text: '', name: '', busy: false }; go('importar'); },
    async file(f) { if (!f) return; if (f.size > R.setup.settings.maxFileKb * 1024) { R.error = `O arquivo passa de ${R.setup.settings.maxFileKb} KB.`; return paint(); } R.error = ''; readText(await f.text(), f.name); paint(); },
    paste(v) { const before = !!R.send.text, id = R.send.id; readText(v, ''); if (before !== !!v || id !== R.send.id) paint(); },
    target(id) { R.send.id = id; paint(); },
    setFilter(k) { R.filter = k; paint(); },
    select(id, on) { on ? R.sel.add(id) : R.sel.delete(id); paint(); },
    selectClean() { R.detail[R.open].findings.filter(clean).forEach(f => R.sel.add(f.id)); paint(); },
    acceptSelected() { const ids = R.detail[R.open].findings.filter(f => clean(f) && R.sel.has(f.id)).map(f => f.id); ask(`Aceitar ${plural(ids.length, 'preço', 'preços')}?`, 'Eles viram referência de mercado. O preço da loja só muda na Caixa de aprovação.', 'Aceitar', () => decide('accept', ids).then(() => { R.sel.clear(); paint(); })); },
    decide(action, id) { decide(action, id); },
    askAgain() { ask('Pesquisar de novo?', 'Cria outra pesquisa só com os produtos que ainda não têm preço aceito.', 'Criar', async () => { const o = await run(() => api(`/${R.open}/again`, 'POST', { itemIds: missing(R.detail[R.open]) })); if (o) { go('pendentes'); openSend(o.data.ids[0]); } }); },
    askClose() { ask('Encerrar pesquisa?', 'Os produtos sem resposta ficam como estão. Os preços aceitos continuam valendo.', 'Encerrar', () => run(() => api(`/${R.open}/close`, 'POST', {}))); },
    askCancel(id) { ask('Cancelar pesquisa?', 'Ela sai dos pendentes e fica no histórico. O resultado dela não será mais aceito.', 'Cancelar pesquisa', () => run(() => api(`/${id}/cancel`, 'POST', {}))); },
    coverState(k) { R.cset = 1; R.cstate = k; paint(); },
    coverPick(id, on) { on ? R.csel.add(id) : R.csel.delete(id); paint(); },
    coverAll() { const t = [...document.querySelectorAll('#pqRoot [data-keep=cobertura] input')], on = t.every(x => x.checked); t.forEach(x => { const id = /'([^']+)'/.exec(x.getAttribute('onchange'))[1]; on ? R.csel.delete(id) : R.csel.add(id); }); paint(); },
    coverClear() { R.csel.clear(); paint(); },
    coverResearch() { R.form = { ...blank(), model: 'custom', title: 'Cobertura', ids: new Set(R.csel) }; R.csel.clear(); go('nova'); }
  };
})();
