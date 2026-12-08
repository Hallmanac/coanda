// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { FetchWrapper, check } from './lint-rules.mjs';

const fails = (text, fileName = 'src/ui/Example.tsx') => check(fileName, text).length > 0;

describe('the lint rules', () => {
  it.each([
    ['dangerouslySetInnerHTML as an attribute', 'export const A = () => <div dangerouslySetInnerHTML={{ __html: x }} />;'],
    ['dangerouslySetInnerHTML in a spread object', 'export const p = { dangerouslySetInnerHTML: { __html: x } };'],
    ['innerHTML', 'element.innerHTML = text;'],
    ['innerHTML by index', 'element["innerHTML"] = text;'],
    ['outerHTML', 'element.outerHTML = text;'],
    ['insertAdjacentHTML', 'element.insertAdjacentHTML("beforeend", text);'],
    ['document.write', 'document.write(text);'],
    ['document.writeln', 'window.document.writeln(text);'],
    ['eval', 'eval(text);'],
    ['indirect eval', 'const run = globalThis.eval; run(text);'],
    ['the Function constructor', 'new Function(text)();'],
    ['a string given to setTimeout', 'setTimeout("go()", 10);'],
    ['an href from data', 'export const A = ({ to }) => <a href={to}>x</a>;'],
    ['a src from data', 'export const A = ({ at }) => <img src={at} />;'],
    ['an href built from a template', 'export const A = ({ id }) => <a href={`/parcels/${id}`}>x</a>;'],
    ['an href from a named import', 'import { place } from "./places";\nexport const A = () => <a href={place}>x</a>;'],
    ['an href from a package import', 'import place from "some-package";\nexport const A = () => <a href={place}>x</a>;'],
    ['a src from a default import of an extensionless module', 'import logo from "./logo";\nexport const A = () => <img src={logo} alt="" />;'],
    ['an href from a default import of a .ts module', 'import place from "../place.ts";\nexport const A = () => <a href={place}>x</a>;'],
    ['a src from an asset import with a query', 'import logo from "./logo.svg?raw";\nexport const A = () => <img src={logo} alt="" />;'],
    ['a src from an asset import with a fragment', 'import logo from "./logo.svg#x";\nexport const A = () => <img src={logo} alt="" />;'],
    ['a src from an asset import with a query that ends in an asset name', 'import logo from "./data.ts?x=.svg";\nexport const A = () => <img src={logo} alt="" />;'],
    ['a spread onto an intrinsic element', 'export const A = (props) => <a {...props}>x</a>;'],
    ['an inline style', 'export const A = () => <div style={{ color: "red" }} />;'],
    ['a script element', 'export const A = () => <script>{"x"}</script>;'],
    ['an address assigned outside markup', 'image.src = address;'],
    ['setAttribute', 'link.setAttribute("href", address);'],
    ['a dynamic import', 'await import("./elsewhere");'],
  ])('fails on %s', (_, text) => {
    expect(fails(text)).toBe(true);
  });

  it.each([
    ['an href literal', 'export const A = () => <a href="./help.html">x</a>;'],
    ['an href in a literal expression', 'export const A = () => <a href={"./help.html"}>x</a>;'],
    ['a src of an imported file of the package', 'import logo from "./logo.svg";\nexport const A = () => <img src={logo} alt="" />;'],
    ['a src of an imported font of the package', 'import face from "../fonts/face.woff2";\nexport const A = () => <link href={face} />;'],
    ['a spread onto a component', 'export const A = (props) => <Icon {...props} />;'],
    ['text drawn as text', 'export const A = ({ title }) => <p>{title}</p>;'],
    ['a stubbed fetch in a test', 'vi.stubGlobal("fetch", fake);'],
  ])('passes %s', (_, text) => {
    expect(check('src/ui/Example.tsx', text)).toEqual([]);
  });

  it('lets only the fetch wrapper reach the network', () => {
    for (const text of ['fetch("/attention");', 'window.fetch("/attention");', 'globalThis["fetch"]("/x");', 'new XMLHttpRequest();', 'new WebSocket(address);', 'new EventSource(address);', 'navigator.sendBeacon(address);']) {
      expect(fails(text, 'src/ui/NeedsYou.tsx')).toBe(true);
    }

    expect(check(FetchWrapper, 'export const call = () => fetch("/attention");')).toEqual([]);
  });

  it('refuses a hidden character written raw and passes its escape', () => {
    for (const point of [0x061c, 0x200b, 0x200e, 0x200f, 0x202a, 0x202e, 0x2060, 0x2066, 0x2069, 0xfeff, 0xe0000, 0xe007f]) {
      const raw = `const Hidden = /[${String.fromCodePoint(point)}]/u;`;
      const named = point.toString(16).toUpperCase().padStart(4, '0');
      expect(check('src/plain.ts', raw)).toEqual([`src/plain.ts:1:18: U+${named} is written raw, where no reader can see it; write it as an escape.`]);

      const escaped = `const Hidden = /[${String.fromCharCode(92)}u{${named}}]/u;`;
      expect(check('src/plain.ts', escaped)).toEqual([]);
    }

    expect(check('src/x.ts', `const joined = "a${String.fromCodePoint(0x200d)}b";`)).toEqual([]);
  });

  it('names where each problem is', () => {
    expect(check('src/x.ts', '\n  element.innerHTML = text;')[0]).toMatch(/^src\/x\.ts:2:\d+: 'innerHTML'/u);
  });
});
