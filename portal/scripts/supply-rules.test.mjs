// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { Registry, checkLockfile, checkManifest, checkNpmrc } from './supply-rules.mjs';

const manifest = (changes = {}) => ({
  dependencies: { react: '19.3.1', 'react-dom': '19.3.1' },
  devDependencies: { vite: '8.4.1' },
  ...changes,
});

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
});
