/* Fruvi OS · seleção no padrão do painel. O <select> continua na página (valor, formulário e eventos iguais);
   só a aparência muda. */
(function () {
  if (window.FruviKit) return;

  // Financeiro, Compras e Equipe no computador moram dentro do painel: mesma barra, mesmo menu.
  // No celular, ou com ?solo=1, a página abre sozinha.
  const root = document.documentElement, shell = (() => { try { return parent !== window && parent.osOpenEmb ? parent : null; } catch { return null; } })();
  if (root.classList.contains('fk-page')) {
    const TAB = { financeiro: 'finance', compras: 'compras', gestao: 'gestao' }, here = TAB[location.pathname.split('/')[1]];
    if (shell) {
      root.classList.add('fk-embed');
      const cover = on => {
        const r = on ? frameElement.getBoundingClientRect() : null;
        root.style.setProperty('--fk-in', r ? `${r.top}px ${parent.innerWidth - r.right}px ${parent.innerHeight - r.bottom}px ${r.left}px` : '0');
        shell.osEmbPop(on);
      };
      const show = HTMLDialogElement.prototype.showModal;
      HTMLDialogElement.prototype.showModal = function () { if (!document.querySelector('dialog[open]')) cover(true); show.call(this); };
      // a tela pode ser redesenhada com a janela aberta: sem janela, a moldura volta ao lugar
      new MutationObserver(() => { if (parent.document.body.hasAttribute('data-emb-pop') && !document.querySelector('dialog[open]')) cover(false); }).observe(root, { childList: true, subtree: true });
      document.addEventListener('close', () => { if (!document.querySelector('dialog[open]')) cover(false); }, true);
      document.addEventListener('click', e => {
        const a = e.target.closest?.('a[href]'), m = a && /^\/(financeiro|compras|gestao)\/(#.*)?$/.exec(a.getAttribute('href'));
        if (!m || e.ctrlKey || e.metaKey) return;
        e.preventDefault(); shell.osOpenEmb(TAB[m[1]], m[2]);
      });
    } else if (parent === window && innerWidth >= 1024 && !/[?&]solo=1/.test(location.search) && localStorage.getItem('fruvi_jwt_painel')) {
      location.replace('/painel#abrir=' + here + (location.hash ? '&' + location.hash.slice(1) : ''));
      return;
    }
  }
  const SCOPE = '.fk-page, #osWorkspace, #osDrawerRoot, #fcModal';
  const own = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value');
  const ownIndex = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'selectedIndex');
  let menu = null, menuFor = null;

  const text = s => s.selectedOptions[0]?.textContent.trim() || 'Escolher…';
  function paint(s) {
    const b = s._fkBtn;
    if (!b) return;
    const label = text(s);
    if (b.firstChild.textContent !== label) b.firstChild.textContent = label;
    b.disabled = s.disabled;
  }
  function dress(s) {
    if (s._fkBtn || s.multiple || !s.closest(SCOPE)) return;
    const box = document.createElement('span'), b = document.createElement('button');
    box.className = 'fk-sel' + (s.classList.contains('act') || s.classList.contains('sm') ? ' sm' : '');
    b.type = 'button'; b.className = 'fk-selbtn';
    b.setAttribute('aria-haspopup', 'listbox'); b.setAttribute('aria-expanded', 'false');
    const name = s.getAttribute('aria-label') || s.closest('label')?.firstChild?.textContent?.trim();
    if (name) b.setAttribute('aria-label', name + ': ' + text(s));
    b.innerHTML = '<span></span><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><path d="M5 9l7 7 7-7"/></svg>';
    s.replaceWith(box); box.append(b, s);
    s.tabIndex = -1; s.setAttribute('aria-hidden', 'true'); s._fkBtn = b;
    // o código das telas muda o valor direto: o rótulo acompanha
    Object.defineProperty(s, 'value', { configurable: true, get() { return own.get.call(this); }, set(v) { own.set.call(this, v); paint(this); } });
    Object.defineProperty(s, 'selectedIndex', { configurable: true, get() { return ownIndex.get.call(this); }, set(v) { ownIndex.set.call(this, v); paint(this); } });
    s.addEventListener('change', () => paint(s));
    b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); menuFor === s ? close() : open(s); });
    b.addEventListener('keydown', e => { if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); open(s); } });
    paint(s);
  }

  function close(focus) {
    if (!menu) return;
    menu.remove(); menu = null;
    const b = menuFor?._fkBtn; menuFor = null;
    if (b) { b.setAttribute('aria-expanded', 'false'); if (focus) b.focus(); }
  }
  function place() {
    if (!menu) return;
    if (!menuFor._fkBtn.isConnected) return close();
    const r = menuFor._fkBtn.getBoundingClientRect();
    const w = Math.min(Math.max(r.width, 210), innerWidth - 16), below = innerHeight - r.bottom - 14, up = below < 220 && r.top > below;
    menu.style.width = w + 'px';
    menu.style.maxHeight = Math.min(330, Math.max(140, up ? r.top - 14 : below)) + 'px';
    let left = Math.min(Math.max(8, r.left), innerWidth - w - 8), top = up ? r.top - 6 - menu.offsetHeight : r.bottom + 6;
    menu.style.left = left + 'px'; menu.style.top = top + 'px';
  }
  function open(s) {
    close();
    if (s.disabled) return;
    menuFor = s;
    menu = document.createElement('div');
    menu.className = 'fk-menu' + (s.classList.contains('act') ? ' plain' : '');
    const list = document.createElement('div');
    list.className = 'fk-opts'; list.setAttribute('role', 'listbox');
    const draw = q => {
      list.textContent = '';
      const plain = v => v.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
      [...s.options].forEach((o, i) => {
        if (!o.value && /…$/.test(o.textContent.trim())) return; // "Escolha…" é só o convite
        if (q && !plain(o.textContent).includes(plain(q))) return;
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'fk-opt'; b.disabled = o.disabled;
        b.setAttribute('role', 'option'); b.setAttribute('aria-selected', String(i === s.selectedIndex));
        const l = document.createElement('span'), c = document.createElement('i');
        l.textContent = o.textContent.trim() || '—'; c.textContent = '✓'; b.append(l, c);
        b.onclick = e => { e.preventDefault(); e.stopPropagation(); pick(s, i); };
        list.append(b);
      });
      if (!list.children.length) list.innerHTML = '<div class="fk-none">Nada encontrado.</div>';
    };
    draw('');
    if (s.options.length > 9) {
      const f = document.createElement('input');
      f.className = 'fk-find'; f.placeholder = 'Buscar…'; f.setAttribute('aria-label', 'Buscar opção');
      f.oninput = () => draw(f.value.trim());
      menu.append(f);
    }
    menu.append(list);
    (s.closest('dialog') || document.body).append(menu);
    s._fkBtn.setAttribute('aria-expanded', 'true');
    place();
    const now = list.querySelector('[aria-selected=true]');
    if (now) list.scrollTop = now.offsetTop - list.offsetTop - 60;
    (menu.querySelector('.fk-find') || now || list.firstElementChild)?.focus({ preventScroll: true });
    menu.addEventListener('keydown', e => {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); return close(true); }
      if (e.key === 'Tab') return close(true);
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      e.preventDefault();
      const all = [...list.querySelectorAll('.fk-opt:not(:disabled)')], at = all.indexOf(document.activeElement);
      all[(at + (e.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length]?.focus();
    });
  }
  function pick(s, index) {
    // o painel pode ter redesenhado a tela com o menu aberto
    const target = s.isConnected ? s : (s.id && document.getElementById(s.id)) || s;
    close(true);
    if (target.selectedIndex === index) return;
    target.selectedIndex = index;
    target.dispatchEvent(new Event('input', { bubbles: true }));
    target.dispatchEvent(new Event('change', { bubbles: true }));
  }

  document.addEventListener('pointerdown', e => { if (menu && !menu.contains(e.target) && !menuFor._fkBtn?.contains(e.target)) close(); }, true);
  document.addEventListener('scroll', e => { if (menu && !menu.contains(e.target)) place(); }, true);
  document.addEventListener('reset', e => setTimeout(() => e.target.querySelectorAll('select').forEach(paint)), true);
  addEventListener('resize', () => close());

  const dressAll = root => { if (root.nodeType !== 1) return; if (root.matches('select')) dress(root); root.querySelectorAll('select').forEach(dress); };
  // no celular as abas rolam: a escolhida aparece inteira
  const showTab = () => document.querySelectorAll('#osWorkspace .lg-seg, .fk-page .tabs').forEach(seg => {
    const on = seg.querySelector('.active, .on');
    if (!on || seg._fkTab === on || seg.scrollWidth <= seg.clientWidth) return;
    seg._fkTab = on;
    seg.scrollLeft += on.getBoundingClientRect().right - seg.getBoundingClientRect().right + 14;
  });
  new MutationObserver(list => { requestAnimationFrame(showTab); list.forEach(m => {
    if (m.type === 'attributes') { if (m.target._fkBtn) paint(m.target); return; }
    m.addedNodes.forEach(dressAll);
    if (m.target.tagName === 'SELECT') paint(m.target);
  }); }).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] });
  dressAll(document.documentElement);

  // confirmação no desenho da casa, no lugar da janela do navegador
  function ask(title, text, ok = 'Confirmar') {
    return new Promise(done => {
      const d = document.createElement('dialog');
      d.className = 'fk-pop'; d.style.width = 'min(460px, 94vw)';
      d.innerHTML = '<form method="dialog"><h2 style="margin:0 0 8px"></h2><p class="fk-help" style="font-size:13.5px"></p><div class="fk-foot"><button class="lg-btn-glass" value="no">Cancelar</button><button class="primary lg-btn-primary" value="yes"></button></div></form>';
      d.querySelector('h2').textContent = title; d.querySelector('p').textContent = text; d.querySelector('.primary').textContent = ok;
      d.addEventListener('close', () => { done(d.returnValue === 'yes'); d.remove(); });
      document.body.append(d); d.showModal();
    });
  }
  window.FruviKit = { close, ask };
})();
