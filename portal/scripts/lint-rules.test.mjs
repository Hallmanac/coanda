// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { plain } from '../src/plain.ts';
import { fileURLToPath } from 'node:url';
import { FetchWrapper, check, hiddenCharacters, hiddenOnlyFiles, isHidden } from './lint-rules.mjs';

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
    for (const point of [0x0000, 0x000b, 0x007f, 0x009f, 0x00ad, 0x061c, 0x200b, 0x200e, 0x200f, 0x2028, 0x202a, 0x202e, 0x2060, 0x2066, 0x2069, 0xfe00, 0xfeff, 0xfff9, 0xe0000, 0xe007f, 0xe0100]) {
      const raw = `const Hidden = /[${String.fromCodePoint(point)}]/u;`;
      const named = point.toString(16).toUpperCase().padStart(4, '0');
      expect(check('src/plain.ts', raw)).toEqual([`src/plain.ts:1:18: U+${named} is written raw, where no reader can see it; write it as an escape.`]);

      const escaped = `const Hidden = /[${String.fromCharCode(92)}u{${named}}]/u;`;
      expect(check('src/plain.ts', escaped)).toEqual([]);
    }

    expect(check('src/x.ts', `const joined = "a${String.fromCodePoint(0x200d)}b";`)).toEqual([]);
  });

  it('passes a file with CRLF line endings and refuses a carriage return no line feed follows', () => {
    expect(check('src/x.ts', 'export const a = 1;\r\nexport const b = 2;\r\n')).toEqual([]);
    expect(check('src/x.ts', 'export const a = 1;\r\nexport const b = 2;\rexport const c = 3;\r\n')).toEqual([
      'src/x.ts:2:20: U+000D is written raw, where no reader can see it; write it as an escape.',
    ]);
  });

  it.each([
    ['a style sheet', 'src/portal.css', (hidden) => `.a {\n  color: red;\n}\n\n.b::after {\n  content: "x${hidden}";\n}\n`, [6, 14]],
    ['a page', 'index.html', (hidden) => `<!doctype html>\n<html lang="en">\n  <title>Port${hidden}al</title>\n</html>\n`, [3, 14]],
  ])('reads %s for hidden characters', (_, fileName, write, [line, column]) => {
    for (const point of [0x202e, 0x200b]) {
      const named = point.toString(16).toUpperCase();
      expect(hiddenCharacters(fileName, write(String.fromCodePoint(point)))).toEqual([
        `${fileName}:${line}:${column}: U+${named} is written raw, where no reader can see it; write it as an escape.`,
      ]);
    }

    expect(hiddenCharacters(fileName, write(String.fromCodePoint(0x200d)))).toEqual([]);
    expect(hiddenCharacters(fileName, write('').replaceAll('\n', '\r\n'))).toEqual([]);
  });

  it('reads the package\'s scripts, its Vite configuration, its page, and its style sheets for hidden characters', () => {
    const root = fileURLToPath(new URL('..', import.meta.url));
    expect(hiddenOnlyFiles(root).toSorted()).toEqual([
      'scripts/check-dist.mjs',
      'scripts/dist-rules.mjs',
      'scripts/dist-rules.test.mjs',
      'scripts/lint-rules.mjs',
      'scripts/lint-rules.test.mjs',
      'scripts/lint.mjs',
      'scripts/supply-rules.mjs',
      'scripts/supply-rules.test.mjs',
      'vite.config.mjs',
      'index.html',
      'src/portal.css',
    ].toSorted());
  });

  it('refuses exactly the characters plain() marks', () => {
    const differ = [];
    for (let point = 0; point <= 0x10ffff; point += 1) {
      if (point >= 0xd800 && point <= 0xdfff) {
        continue;
      }

      const character = String.fromCodePoint(point);
      if (isHidden(point) !== (plain(character) !== character)) {
        differ.push(point.toString(16));
      }
    }

    expect(differ).toEqual([]);
  });

  it('names where each problem is', () => {
    expect(check('src/x.ts', '\n  element.innerHTML = text;')[0]).toMatch(/^src\/x\.ts:2:\d+: 'innerHTML'/u);
  });
});
