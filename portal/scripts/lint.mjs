// The package's lint: the source rules of lint-rules.mjs over every module under src/, and the supply-chain rules of
// supply-rules.mjs over the manifest, the lockfile, and .npmrc. It prints each problem and fails when there is one.

import { readFileSync, readdirSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { check } from './lint-rules.mjs';
import { checkLockfile, checkManifest, checkNpmrc } from './supply-rules.mjs';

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

const problems = [
  ...modules(join(root, 'src')).flatMap((path) => check(relative(root, path).split(sep).join('/'), readFileSync(path, 'utf8'))),
  ...checkManifest(JSON.parse(read('package.json'))),
  ...checkLockfile(JSON.parse(read('package-lock.json'))),
  ...checkNpmrc(read('.npmrc')),
];

for (const problem of problems) {
  console.error(problem);
}

if (problems.length > 0) {
  console.error(`The lint found ${problems.length} problem${problems.length === 1 ? '' : 's'}.`);
  process.exit(1);
}

console.log('The lint found no problem.');
