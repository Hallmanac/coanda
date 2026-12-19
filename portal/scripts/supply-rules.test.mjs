// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { Registry, checkLockfile, checkManifest, checkNodeVersions, checkNpmrc } from './supply-rules.mjs';

const manifest = (changes = {}) => ({
  dependencies: { react: '19.3.1', 'react-dom': '19.3.1' },
  devDependencies: { vite: '8.4.1' },
  ...changes,
});

const Node = '26.14.0';

const versioned = (node = Node) => ({ engines: { node } });

const locked = (node = Node) => ({ lockfileVersion: 3, packages: { '': { engines: { node } } } });

const workflow = (first = Node, second = Node) => [
  'jobs:',
  '  portal:',
  '    steps:',
  '      - uses: actions/setup-node@abc # v7',
  '        with:',
  `          node-version: ${first}`,
  '      - uses: actions/setup-node@abc # v7',
  '        with:',
  `          node-version:   ${second}  `,
  '',
].join('\n');

const agents = (first = Node, second = Node) => [
  '# Guide',
  '',
  `The portal is built with Node ${first} apart from the dotnet build.`,
  `Every place names Node ${second}.`,
  '',
].join('\n');

const crlf = (text) => text.replaceAll('\n', '\r\n');

const entry = (changes = {}) => ({ version: '1.0.0', resolved: `${Registry}a/-/a-1.0.0.tgz`, integrity: 'sha512-abc', ...changes });

describe('the supply-chain rules', () => {
  it('pass exact versions of react and react-dom alone at run time', () => {
    expect(checkManifest(manifest())).toEqual([]);
  });

  it.each([
    ['a caret range', manifest({ devDependencies: { vite: '^8.4.1' } })],
    ['a tilde range', manifest({ dependencies: { react: '~19.3.1', 'react-dom': '19.3.1' } })],
    ['a git address', manifest({ devDependencies: { vite: 'github:vitejs/vite' } })],
    ['a local file', manifest({ devDependencies: { vite: 'file:../vite' } })],
    ['a third runtime dependency', manifest({ dependencies: { react: '19.3.1', 'react-dom': '19.3.1', 'react-router': '7.0.0' } })],
    ['a missing runtime dependency', manifest({ dependencies: { react: '19.3.1' } })],
  ])('fail the manifest on %s', (_, given) => {
    expect(checkManifest(given)).not.toEqual([]);
  });

  it('passes a lockfile whose every entry comes from the public registry with an integrity hash', () => {
    expect(checkLockfile({ lockfileVersion: 3, packages: { '': {}, 'node_modules/a': entry() } })).toEqual([]);
  });

  it.each([
    ['a git source', entry({ resolved: 'git+ssh://git@github.com/a/a.git#abc' })],
    ['a local file', entry({ resolved: 'file:../a' })],
    ['another host', entry({ resolved: 'https://registry.example.com/a/-/a-1.0.0.tgz' })],
    ['a link', { link: true, resolved: '../a' }],
    ['no integrity hash', entry({ integrity: undefined })],
  ])('fail the lockfile on %s', (_, given) => {
    expect(checkLockfile({ lockfileVersion: 3, packages: { '': {}, 'node_modules/a': given } })).not.toEqual([]);
  });

  it('asks .npmrc for scripts off, exact saves, and the public registry', () => {
    expect(checkNpmrc(`registry=${Registry}\nignore-scripts=true\nsave-exact=true\n`)).toEqual([]);
    expect(checkNpmrc(`registry=${Registry}\nsave-exact=true\n`)).toHaveLength(1);
    expect(checkNpmrc('registry=https://registry.example.com/\nignore-scripts=true\nsave-exact=true\n')).toHaveLength(1);
  });

  it('passes the Node version when all five places agree', () => {
    expect(checkNodeVersions(versioned(), locked(), `${Node}\n`, workflow(), agents())).toEqual([]);
  });

  it('passes the Node version when the texts have CRLF line endings', () => {
    expect(checkNodeVersions(versioned(), locked(), ` ${Node} \r\n`, crlf(workflow()), crlf(agents()))).toEqual([]);
  });

  it.each([
    ['the lockfile\'s root version differing', 'package-lock.json', [versioned(), locked('26.13.0'), `${Node}\n`, workflow(), agents()]],
    ['the lockfile\'s root version missing', 'package-lock.json', [versioned(), { lockfileVersion: 3, packages: { '': {} } }, `${Node}\n`, workflow(), agents()]],
    ['the .nvmrc version differing', '.nvmrc', [versioned(), locked(), '26.13.0\n', workflow(), agents()]],
    ['the .nvmrc version missing', '.nvmrc', [versioned(), locked(), '\n', workflow(), agents()]],
    ['a workflow node-version differing', 'ci.yml:9', [versioned(), locked(), `${Node}\n`, workflow(Node, '26.13.0'), agents()]],
    ['a workflow node-version missing', 'ci.yml', [versioned(), locked(), `${Node}\n`, 'jobs:\n  portal:\n', agents()]],
    ['a workflow node-version with no value', 'ci.yml:6', [versioned(), locked(), `${Node}\n`, workflow(''), agents()]],
    ['an AGENTS.md naming the version twice with one differing', 'AGENTS.md:4', [versioned(), locked(), `${Node}\n`, workflow(), agents(Node, '26.13.0')]],
    ['an AGENTS.md naming no version', 'AGENTS.md', [versioned(), locked(), `${Node}\n`, workflow(), '# Guide\n\nNo version here.\n']],
  ])('fail the Node version on %s', (name, place, given) => {
    const problems = checkNodeVersions(...given);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain(place);
    expect(problems[0]).toContain(Node);
    expect(problems[0]).toContain(name.includes('differing')
      ? 'names Node 26.13.0'
      : 'names no Node version');
  });

  it('fails the Node version when the manifest names none', () => {
    const problems = checkNodeVersions({}, locked(), `${Node}\n`, workflow(), agents());
    expect(problems).toHaveLength(1);
    expect(problems[0]).toContain('package.json');
    expect(problems[0]).toContain('engines.node');
  });
});
