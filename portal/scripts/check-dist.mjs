// Runs after vite build: checks the built bundle in dist/ against dist-rules.mjs and fails the build on any problem.

import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { checkCss, checkIndex } from './dist-rules.mjs';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));

function files(folder) {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    return entry.isDirectory()
      ? files(path)
      : [relative(dist, path).split(sep).join('/')];
  });
}

if (!existsSync(join(dist, 'index.html'))) {
  console.error('The build wrote no dist/index.html.');
  process.exit(1);
}

const built = new Set(files(dist));
const exists = (path) => built.has(path);
const problems = [
  ...checkIndex(readFileSync(join(dist, 'index.html'), 'utf8'), exists),
  ...[...built].filter((name) => name.endsWith('.css')).flatMap((name) => checkCss(name, readFileSync(join(dist, name), 'utf8'), exists)),
];

for (const problem of problems) {
  console.error(problem);
}

if (problems.length > 0) {
  console.error(`The built bundle has ${problems.length} problem${problems.length === 1 ? '' : 's'}.`);
  process.exit(1);
}

console.log(`The built bundle names only its own ${built.size} files.`);
