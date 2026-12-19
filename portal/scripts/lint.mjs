// The package's lint: the source rules of lint-rules.mjs over every module under src/, and the supply-chain rules of
// supply-rules.mjs over the manifest, the lockfile, and .npmrc. The Node version check among those rules also reads
// .nvmrc, and reads the CI workflow and AGENTS.md from the repository folder above the package, because those five
// places all name the Node version the package is built with and nothing else keeps them in step. It prints each
// problem and fails when there is one.

import { readFileSync, readdirSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { check } from './lint-rules.mjs';
import { checkLockfile, checkManifest, checkNodeVersions, checkNpmrc } from './supply-rules.mjs';

const root = fileURLToPath(new URL('..', import.meta.url));

function modules(folder) {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) {
      return modules(path);
    }

    return /\.(?:ts|tsx|js|jsx|mjs|cjs)$/u.test(entry.name)
      ? [path]
      : [];
  });
}

const read = (name) => readFileSync(join(root, name), 'utf8');

const manifest = JSON.parse(read('package.json'));
const lockfile = JSON.parse(read('package-lock.json'));

const problems = [
  ...modules(join(root, 'src')).flatMap((path) => check(relative(root, path).split(sep).join('/'), readFileSync(path, 'utf8'))),
  ...checkManifest(manifest),
  ...checkLockfile(lockfile),
  ...checkNpmrc(read('.npmrc')),
  ...checkNodeVersions(manifest, lockfile, read('.nvmrc'), read('../.github/workflows/ci.yml'), read('../AGENTS.md')),
];

for (const problem of problems) {
  console.error(problem);
}

if (problems.length > 0) {
  console.error(`The lint found ${problems.length} problem${problems.length === 1 ? '' : 's'}.`);
  process.exit(1);
}

console.log('The lint found no problem.');
