(function test() {
  const errs = [];
  const run = (label, fn) => {
    try {
      const out = fn();
      if (typeof out === 'string') {
        const m = out.replace(/data:img\/[^"']*/g, '').match(/.{0,70}(undefined|NaN|\[object Object\]|null<).{0,40}/);
        if (m) errs.push(label + ': suspicious -> ' + m[0]);
      }
    } catch (e) { errs.push(label + ': ' + String(e.stack).split('\n').slice(0, 2).join(' | ')); }
  };
  const screen = () => document.getElementById('appContent').innerHTML + document.getElementById('navButtons').innerHTML;
  const tabs = ['onboarding', 'login', 'home', 'busca', 'lista', 'cestas', 'sacola', 'checkout', 'rastreio', 'perfil', 'pedidos'];
  for (const t of tabs) run('tab/' + t, () => { state.tab = t; renderStudio(); return screen(); });
  run('login-cadastro', () => { ddSetLoginMode('cadastrar'); return screen(); });
  run('busca-q', () => { state.tab = 'busca'; setSearchQuery('man'); return screen(); });
  run('busca-none', () => { setSearchQuery('xyz'); return screen(); });
  run('lista-cat', () => { ddOpenList('cat', 'tropicais', 'Tropicais'); return screen(); });
  run('lista-cestas', () => { ddOpenList('cat', 'cestas', 'Cestas'); if (state.tab !== 'cestas') throw new Error('nao foi p/ cestas'); return screen(); });
  run('moment', () => { openMomentPage('corrida'); return screen(); });
  run('produto', () => { openProductSheet('manga-palmer'); setSheetPortion('familia'); ddToggleExtra('uva-vitoria'); ddSetRipeness('manga-palmer', 'semana'); changeSheetQty(1); return screen(); });
  run('produto-add', () => { const before = state.cart.length; ddAddFromProduct(); if (state.cart.length < before + 1) throw new Error('nao adicionou'); return screen(); });
  run('cesta', () => { ddOpenCesta('familia-ceasa'); ddSetCestaFreq('quinzenal'); ddSetCestaDay('qui'); return screen(); });
  run('cesta-assinar', () => { ddConfirmCesta(); if (!state.activeSubscription) throw new Error('sem assinatura'); return screen(); });
  run('sacola-swipe', () => { ddGo('sacola'); ddSwipeCart(0); return screen(); });
  run('sacola-remove', () => { const n = state.cart.length; ddRemoveCartItem(0); if (state.cart.length !== n - 1) throw new Error('nao removeu'); return screen(); });
  run('cupom', () => { ddGo('checkout'); ddOpenCoupons(); const h = document.getElementById('completeModalRoot').innerHTML; ddPickCoupon('FRUVI10'); return h + screen(); });
  run('pagar', () => { ddSetPay('cartao'); placeOrder(); if (!state.paySuccess || state.tab !== 'checkout') throw new Error('sem sucesso'); return screen(); });
  run('rastreio', () => { state.paySuccess = false; ddGo('rastreio'); for (let i = 0; i < 4; i++) advanceOrderStage(); return screen(); });
  run('sacola-vazia', () => { state.cart = []; ddGo('sacola'); return screen(); });
  run('endereco', () => { openAddressModal(); return document.getElementById('addressModalRoot').innerHTML; });
  run('chat', () => { openAppChatModal(); sendAppClientMsg('Oi'); return document.getElementById('appChatModalRoot').innerHTML; });
  run('pedidos-reorder', () => { ddGo('pedidos'); rateOrder('FRV-8412', 4); reorderHistory('FRV-7904'); return screen(); });
  for (let i = 0; i < 5; i++) run('banner' + i, () => { state.bannerSlideIdx = i; return renderHeroCarouselInner(); });
  run('dash-camp', () => { osPreviewCampOnPhone('camp-2'); return screen(); });
  run('dash-switch', () => { switchTab('rastreio'); switchTab('cestas'); state.cestaExpandedId = 'reserva-exoticas'; switchTab('cestas'); if (state.tab !== 'cesta') throw new Error('cesta dash'); return screen(); });
  for (const t of ['overview', 'products', 'campaigns', 'orders', 'gallery', 'editor']) { state.osTab = t; run('dash/' + t, () => { renderDashboard(); return ''; }); }
  run('entry', () => { runEntryExperience(); return screen(); });
  console.log(errs.length ? errs.join('\n') : 'ALL OK');
  console.log('tab final:', state.tab, '| paleta:', getPalette().name);
})();
(function t2(){
  const errs=[]; const scr=()=>document.getElementById('appContent').innerHTML;
  try { ddOpenList('frutas',null,'Frutas'); if(!scr().includes('Todas')) errs.push('sem pilulas'); ddOpenList('frutas','tropicais','Frutas'); if(ddFilterProducts().some(p=>p.cat!=='tropicais')) errs.push('filtro');
    ddOpenList('cat','folhas','Folhas'); { const n=ddFilterProducts().length; if(n<2||n!==state.products.filter(p=>p.active&&p.cat==='folhas').length) errs.push('folhas'); }
    ddOpenList('cat','legumes','Legumes'); openProductSheet('alface-crespa'); if(scr().includes('Escolha o ponto')) errs.push('ponto alface'); ddAddFromProduct();
    addQuickProduct('tomate-italiano'); if(!state.cart.some(c=>c.prodId==='tomate-italiano'&&c.variant==='1 kg')) errs.push('variant tomate');
    ddGo('home'); const h=scr(); ['O que vai na sua feira?','Cestas da semana','Ver tudo','Legumes'].forEach(x=>{ if(!h.includes(x)) errs.push('home sem '+x)});
    ddGo('busca');
  } catch(e){ errs.push(String(e.stack).split('\n').slice(0,2).join(' | ')); }
  console.log('T2', errs.length?errs.join('; '):'OK');
})();
(function t3(){ const e=[]; try{ ddGo('home'); const h=document.getElementById('appContent').innerHTML; if(!h.includes('Seleções para cada rotina')||h.indexOf('heroCarouselHost')<h.indexOf('Seleções para cada rotina')) e.push('home'); ddSetMomentTab('receitas'); const n0=state.cart.length; ddAddMoment('receitas'); if(!document.getElementById('appContent').innerHTML.includes('Adicionar seleção')) e.push('vitrine');
 ddGo('momentos'); if(!document.getElementById('appContent').innerHTML.includes('Receitas')) e.push('tela');
 ddOpenMoment('receitas'); if(ddFilterProducts().length!==7) e.push('ids '+ddFilterProducts().length); ddOpenMoment('correr'); ddOpenMoment('academia'); if(ddFilterProducts().length!==6) e.push('acad');
 if(getEffectiveNavTab()!=='home') e.push('nav'); }catch(x){e.push(String(x.stack).split('\n').slice(0,2).join(' | '))} console.log('T3',e.length?e.join(';'):'OK'); })();
(function t4(){ const e=[]; try{ ddGo('home'); const h=document.getElementById('appContent').innerHTML; ['Cítricas','Tropicais','Raízes','Temperos'].forEach(x=>{if(!h.includes(x))e.push('sem '+x)});
 ddOpenList('cat','categoria-sem-produto','Teste'); if(!document.getElementById('appContent').innerHTML.includes('Chegando em breve')) e.push('vazio');
 ddOpenList('frutas','citricas','Cítricas'); if(ddFilterProducts().length<1) e.push('citricas'); }catch(x){e.push(String(x.stack).split('\n').slice(0,2).join(' | '))} console.log('T4',e.length?e.join(';'):'OK'); })();
