// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { checkCss, checkIndex } from './dist-rules.mjs';

const files = new Set(['assets/index.js', 'assets/index.css', 'favicon.svg', 'fonts/RedHatText-VF.woff2']);
const exists = (path) => files.has(path);

const page = (head) => `<!doctype html><html><head>${head}</head><body><div id="root"></div></body></html>`;

describe('the built bundle rules', () => {
  it('pass a page naming only its own files', () => {
    const html = page('<link rel="icon" href="./favicon.svg"><script type="module" crossorigin src="./assets/index.js"></script><link rel="stylesheet" href="./assets/index.css">');
    expect(checkIndex(html, exists)).toEqual([]);
    expect(checkCss('assets/index.css', '@font-face{src:url(../fonts/RedHatText-VF.woff2) format("woff2")}', exists)).toEqual([]);
  });

  it.each([
    ['an inline script', '<script>window.x = 1</script>'],
    ['a style element', '<style>body{color:red}</style>'],
    ['a style attribute', '<link rel="icon" href="./favicon.svg" style="color:red">'],
    ['an event handler attribute', '<link rel="icon" href="./favicon.svg" onload="go()">'],
    ['another origin', '<script type="module" src="https://cdn.example.com/a.js"></script>'],
    ['a protocol-relative address', '<link rel="stylesheet" href="//fonts.example.com/a.css">'],
    ['an address from the root', '<script type="module" src="/assets/index.js"></script>'],
    ['a file the bundle lacks', '<script type="module" src="./assets/missing.js"></script>'],
  ])('fail the page on %s', (_, head) => {
    expect(checkIndex(page(head), exists)).not.toEqual([]);
  });

  it.each([
    ['another origin', '@font-face{src:url(https://fonts.example.com/a.woff2)}'],
    ['a data address', '@font-face{src:url(data:font/woff2;base64,AAAA)}'],
    ['an import', '@import "https://fonts.example.com/a.css";'],
    ['a climb out of the bundle', '@font-face{src:url(../../secret.woff2)}'],
  ])('fail a style sheet on %s', (_, css) => {
    expect(checkCss('assets/index.css', css, exists)).not.toEqual([]);
  });
});
