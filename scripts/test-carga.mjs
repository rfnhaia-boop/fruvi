// Fase 04F: carga progressiva numa cópia descartável (só localhost). Cada pessoa navega com pausas de 0,3 a 0,9 s, como numa visita apressada.
// Uso: node scripts/test-carga.mjs http://localhost:5240 [10,25,50,100] [segundos por etapa=13] [container da API] [container do banco]
import http from 'node:http'; import { execFile } from 'node:child_process';
const [,, BASE, GRUPOS = '10,25,50,100', SEG = '13', CAPI, CPG] = process.argv; const u0 = new URL(BASE);
if (!['localhost', '127.0.0.1'].includes(u0.hostname)) throw new Error('somente servidor local');
const agente = new http.Agent({ keepAlive: true, maxSockets: 400 }), dorme = ms => new Promise(r => setTimeout(r, ms)), ale = (a, b) => a + Math.random() * (b - a);
let medidas = [];
function pede(m, p, ip, tok, corpo, nome = p.split('?')[0]) {
  return new Promise(ok => {
    const t = performance.now(); const h = { 'X-Forwarded-For': ip, 'Accept-Encoding': 'br, gzip', ...(tok && { Authorization: 'Bearer ' + tok }), ...(corpo && { 'Content-Type': 'application/json' }) };
    const r = http.request(BASE + p, { method: m, headers: h, agent: agente }, x => { const ps = []; x.on('data', d => ps.push(d)); x.on('end', () => { const b = Buffer.concat(ps); medidas.push({ nome: m + ' ' + nome, ms: performance.now() - t, cod: x.statusCode, tam: b.length }); let j = null; if (!x.headers['content-encoding']) try { j = JSON.parse(b); } catch {} ok({ cod: x.statusCode, j }); }); });
    r.on('error', () => { medidas.push({ nome: m + ' ' + nome, ms: performance.now() - t, cod: 0, tam: 0 }); ok({ cod: 0 }); }); r.setTimeout(30000, () => r.destroy()); if (corpo) r.write(JSON.stringify(corpo)); r.end();
  });
}
const simples = async (m, p, ip, tok, b) => { const r = await fetch(BASE + p, { method: m, headers: { 'X-Forwarded-For': ip, 'Content-Type': 'application/json', ...(tok && { Authorization: 'Bearer ' + tok }) }, body: b && JSON.stringify(b) }); return r.json().catch(() => null); };
const adm = (await simples('POST', '/api/auth/login', '10.1.0.1', null, { email: 'rafael@fruvi.com.br', password: 'fruvi123' })).token;
const disp = await simples('GET', '/api/delivery/availability', '10.1.0.1'); for (const h of disp.days[0].slots) await simples('POST', '/api/delivery/slots', '10.1.0.1', adm, { id: h.id, label: h.label, capacity: 500 });
const vagas = disp.days.flatMap(d => d.slots.filter(s => s.open).map(s => ({ deliveryDate: d.date, deliverySlot: s.id }))), prods = (await simples('GET', '/api/products', '10.1.0.1')).filter(p => p.active && p.stock > 0);
const clientes = []; for (let i = 0; i < 20; i++) clientes.push((await simples('POST', '/api/auth/register', `10.2.${i}.1`, null, { name: 'Carga ' + i, email: `carga-${Date.now()}-${i}@exemplo.test`, password: 'Teste12345', phone: '11999990000' })).token);
const p = (v, q) => v.length ? v[Math.min(v.length - 1, Math.ceil(v.length * q) - 1)] : 0, num = v => Math.round(v).toString().padStart(6);
const roda = (c, a) => new Promise(ok => execFile(c, a, { encoding: 'utf8' }, (e, s) => ok(e ? '' : s.trim()))), transacoes = async () => CPG ? Number(await roda('docker', ['exec', CPG, 'psql', '-U', 'postgres', '-Atc', 'select sum(xact_commit) from pg_stat_database'])) || 0 : 0;
async function pessoa(i, fim) {
  const ip = `10.${3 + (i >> 8)}.${i & 255}.${1 + (Math.random() * 250 | 0)}`, tok = i % 5 === 0 ? clientes[(i / 5 | 0) % clientes.length] : null;
  await dorme(ale(0, 1500));
  while (performance.now() < fim) {
    for (const passo of [() => pede('GET', '/', ip), () => pede('GET', '/api/state/bootstrap', ip, tok), () => pede('GET', '/api/products', ip, tok), () => pede('GET', '/api/campaigns', ip), () => pede('GET', '/api/delivery/availability', ip),
      () => { const it = Array.from({ length: 4 }, () => prods[Math.random() * prods.length | 0]); return tok && pede('POST', '/api/orders', ip, tok, { items: it.filter((x, k) => it.indexOf(x) === k).map(x => ({ productId: x.id, quantity: 2, label: x.unit })), paymentMethod: 'pix', customerName: 'Carga', requestKey: Math.random().toString(36).slice(2) + Date.now(), ...vagas[Math.random() * vagas.length | 0] }); }]) {
      if (performance.now() >= fim) return; await passo(); await dorme(ale(300, 900));
    }
  }
}
async function escritorio(fim) { while (performance.now() < fim) { for (const c of ['/api/finance/overview?range=30d', '/api/finance/products', '/api/orders']) { if (performance.now() >= fim) return; await pede('GET', c, '10.1.0.9', adm); await dorme(700); } } }
console.log('pessoas | chamadas/s | médio | P95 | P99 (ms) | erros | CPU e memória da API | CPU e memória do banco | transações por chamada');
let ruim = false;
for (const n of GRUPOS.split(',').map(Number)) {
  medidas = []; const t0 = performance.now(), fim = t0 + SEG * 1000, x0 = await transacoes();
  const amostras = []; const olho = (async () => { while (performance.now() < fim - 2500 && CAPI) { const s = await roda('docker', ['stats', '--no-stream', '--format', '{{.Name}}|{{.CPUPerc}}|{{.MemUsage}}', CAPI, CPG]); amostras.push(s); } })();
  await Promise.all([...Array(n).keys()].map(i => pessoa(i, fim)).concat(escritorio(fim), olho));
  const seg = (performance.now() - t0) / 1000, loja = medidas.filter(x => !/finance|GET \/api\/orders/.test(x.nome)), ms = loja.map(x => x.ms).sort((a, b) => a - b), erros = medidas.filter(x => x.cod === 0 || x.cod >= 500), limite = medidas.filter(x => x.cod === 429).length;
  const pico = nome => { const l = amostras.flatMap(a => a.split('\n')).filter(x => x.startsWith(nome + '|')).map(x => x.split('|')); return l.length ? Math.max(...l.map(x => parseFloat(x[1]))) + '% ' + l.at(-1)[2].split(' /')[0] : 'não medido'; };
  console.log(`${String(n).padStart(4)} | ${(medidas.length / seg).toFixed(1)} | ${num(ms.reduce((a, b) => a + b, 0) / ms.length)} | ${num(p(ms, .95))} | ${num(p(ms, .99))} | ${erros.length} de ${medidas.length}${limite ? ` (+${limite} barrados pelo limite)` : ''} | ${pico(CAPI)} | ${pico(CPG)} | ${((await transacoes() - x0) / medidas.length).toFixed(1)}`);
  const por = {}; medidas.forEach(x => (por[x.nome] ??= []).push(x)); for (const [k, v] of Object.entries(por).sort((a, b) => b[1].length - a[1].length)) { const s = v.map(x => x.ms).sort((a, b) => a - b), cods = {}; v.forEach(x => cods[x.cod] = (cods[x.cod] || 0) + 1); console.log(`        ${k.padEnd(32)} ${String(v.length).padStart(5)}x  mediana ${num(p(s, .5))}  P95 ${num(p(s, .95))} ms  ${(v.reduce((a, x) => a + x.tam, 0) / v.length / 1024).toFixed(0)} KB  ${JSON.stringify(cods)}`); }
  if (erros.length > medidas.length * .02) { ruim = true; console.log('parei: passou de 2% de erros'); break; }
}
process.exit(ruim ? 1 : 0);
