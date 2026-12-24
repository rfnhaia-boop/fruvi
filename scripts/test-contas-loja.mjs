// Confere as contas da loja (JavaScript do app) contra a referência independente de scripts/auditoria_referencia.py.
// Uso: node scripts/test-contas-loja.mjs [referencia.json]
import fs from 'node:fs';
const html = fs.readFileSync('src/fruvi-os-template.html', 'utf8').replace(/\r/g, '');
const ref = JSON.parse(fs.readFileSync(process.argv[2] || 'backend/tests/Fruvi.Tests/Data/auditoria-referencia.json', 'utf8'));
const fn = n => { const m = html.match(new RegExp(`\\n    function ${n}\\(.*}\\n`)) || html.match(new RegExp(`\\n    function ${n}\\([\\s\\S]*?\\n    }\\n`)); if (!m) throw Error('sem ' + n); return m[0]; };
const line = t => { const m = html.match(new RegExp(`\\n    const ${t}.*\\n`)); if (!m) throw Error('sem ' + t); return m[0]; };
const code = ['ddCents =', 'DD_KG_TIERS =', 'ddKgPct =', 'DD_SHOW_BOX_IN_APP =', 'DD_KG_MIN ='].map(line).join('')
  + ['ddMaxOff', 'ddFloor', 'ddHold', 'ddCouponRoom', 'ddKgTotal', 'ddNominalQty', 'ddGetProductPromo', 'ddEffectivePrice', 'ddKgTierInfo', 'getProductPortions', 'getPortionUnitPrice', 'ddCouponFits', 'getCartStats'].map(fn).join('');
const make = new Function('state', `const ddSale = p => p.sale; const getProd = id => state.products.find(p => p.id === id); const osSyncAllCartPromoPrices = () => {};
  ${code}; return { getProductPortions, getPortionUnitPrice, getCartStats };`);
const makeCoupon = new Function('state', 'items', `const ddSale = p => p.sale; const getProd = id => state.products.find(p => p.id === id); const osSyncAllCartPromoPrices = () => {};
  const of = p => items.find(i => i.id === p.id); const ddFloor = p => +of(p).f; const ddCouponRoom = (p, i) => Math.max(0, i.unitPrice - ddFloor(p)); const ddNominalQty = () => 1; const ddGetProductPromo = p => ({ pct: 0, basePrice: 0, finalPrice: 0, campaign: of(p).promo ? {} : null });
  ${line('ddCents =')}${fn('ddCouponFits')}${fn('getCartStats')}; return { getCartStats };`);
const bad = { linha: [], sacola: [], cupom: [] }; const c = v => Math.round(v * 100);
for (const e of ref.linha) {
  const p = { id: 'x', price: +e.price, unit: e.unit, sale: e.sale, maxOffPct: e.maxOff };
  const st = { products: [p], sheetKg: e.kg || 0, campaigns: +e.campaign ? [{ active: true, discountPct: +e.campaign, productIds: ['x'] }] : [] };
  const app = make(st); const pt = app.getProductPortions(p).find(x => e.kg ? x.id === 'kg' : x.label === e.label);
  const v = pt && app.getPortionUnitPrice(p, pt.id);
  if (c(v) !== c(+e.result)) bad.linha.push(`esperado ${+e.result}, loja ${v} <= ${JSON.stringify(e)}`);
}
for (const e of ref.sacola) {
  // piso de cada item: a loja deduz do desconto máximo; aqui entra o piso exato da referência
  const ps = e.items.map((i, n) => ({ id: 'p' + n, price: +i.f, unit: '1 un', sale: 'un', maxOffPct: 0 }));
  const kind = e.coupon === 'min' ? 'pct' : e.coupon;
  const st = { products: ps, campaigns: [], appConfig: { minOrder: +e.minOrder, deliveryFee: +e.fee, discountPct: +e.auto }, appliedCoupon: kind ? 'X' : null,
    coupons: kind ? [{ code: 'X', active: true, type: kind, value: +e.value, minOrder: +e.couponMin }] : [], cart: e.items.map((i, n) => ({ prodId: 'p' + n, qty: i.q, unitPrice: +i.p, variant: '1 un' })) };
  const s = make(st).getCartStats(); const total = s.total + (s.freeShipping ? 0 : s.baseFee);
  for (const [k, a, b] of [['desconto', e.discount, s.discount], ['cupom', e.couponDiscount, s.couponDiscount], ['total', e.total, total]])
    if (c(+a) !== c(b)) bad.sacola.push(`${k}: esperado ${+a}, loja ${b} <= ${JSON.stringify(e).slice(0, 260)}`);
}
for (const e of ref.cupom || []) {
  const kg = i => i.bulk ? '5 kg' : '1 kg';
  const ps = e.items.map(i => ({ id: i.id, price: 1000, unit: '1 kg', sale: 'kg', cat: i.cat }));
  // aqui se confere só a regra do cupom: piso e campanha entram prontos
  const st = { products: ps, campaigns: [], appConfig: { minOrder: +e.minOrder, deliveryFee: +e.fee, discountPct: +e.auto }, appliedCoupon: 'X',
    coupons: [{ code: 'X', active: true, type: e.coupon, value: +e.value, minOrder: 0, maxDiscount: +(e.max || 0), categories: e.cats, productIds: e.only, excludedIds: e.out, excludePromo: e.noPromo, excludeBulk: e.noBulk }],
    cart: e.items.map(i => ({ prodId: i.id, qty: i.q, unitPrice: +i.p, variant: kg(i) })) };
  const s = makeCoupon(st, e.items).getCartStats(); const total = s.total + (s.freeShipping ? 0 : s.baseFee);
  for (const [k, a, b] of [['desconto', e.discount, s.discount], ['cupom', e.couponDiscount, s.couponDiscount], ['total', e.total, total]])
    if (c(+a) !== c(b)) bad.cupom.push(`${k}: esperado ${+a}, loja ${b} <= ${JSON.stringify(e).slice(0, 400)}`);
}
let fail = 0;
for (const k of ['linha', 'sacola', 'cupom'].filter(k => ref[k])) { fail += bad[k].length; console.log(`${k}: ${bad[k].length} divergências em ${ref[k].length}`); bad[k].slice(0, 4).forEach(x => console.log('  ' + x)); }
process.exit(fail ? 1 : 0);
