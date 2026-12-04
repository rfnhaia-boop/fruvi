const fs = require('fs');
const path = require('path');
let html = fs.readFileSync(process.argv[2], 'utf8');
let src = html.replace(/^[\s\S]*?<script>/, '').replace(/<\/script>[\s\S]*$/, '');
src = src.replace('__EMBEDDED_IMAGES_JSON__', 'new Proxy({}, { get: (t, k) => typeof k === "string" ? "data:img/" + k : undefined })');
const mk = () => ({ value: '', innerHTML: '', textContent: '', style: { setProperty() {} }, className: '', children: [], offsetWidth: 390, clientWidth: 390, clientHeight: 800,
  classList: { add() {}, remove() {}, toggle() {}, contains: () => false }, scrollTo() {}, focus() {}, setSelectionRange() {},
  getBoundingClientRect: () => ({ left: 0, top: 0, width: 390, height: 844 }), appendChild() {}, remove() {} });
const els = {};
global.document = { getElementById: id => (els[id] = els[id] || mk()), querySelectorAll: () => [], querySelector: () => null,
  body: { classList: { add() {}, contains: () => false } }, createElement: mk };
global.window = { addEventListener() {} };
global.location = { search: '' };
global.navigator = {};
global.requestAnimationFrame = () => 0;
global.IntersectionObserver = class { observe() {} disconnect() {} unobserve() {} };
global.setInterval = () => 0;
global.setTimeout = () => 0;
const test = fs.readFileSync(path.join(__dirname, 'test.js'), 'utf8');
eval(src + '\n' + test);
