// The package's supply-chain rules, checked by the lint script over package.json, package-lock.json, and .npmrc:
// the runtime dependencies are exactly react and react-dom, every direct dependency names one exact version, every
// lockfile entry resolves from the public registry with an integrity hash, and .npmrc keeps install scripts off,
// exact saves on, and the public registry. Exact versions, lockfile integrity, and a short list are what protect a
// machine that runs the build, lint, and tests, since all three run dependency code; scripts being off only stops code
// running at install.
//
// One rule reads past the package: the Node version check also takes .nvmrc, the repository's CI workflow, and its
// AGENTS.md as text, and holds each to the manifest's engines.node beside the lockfile's root entry. Those five places
// all name the one Node version the package is built and tested with, and nothing else keeps them together, so a
// version bump that misses one would leave a person or the CI job on a Node the package was never checked against.
// The workflow and AGENTS.md are read as plain text, line by line, so the check needs no YAML or Markdown parser.

export const Registry = 'https://registry.npmjs.org/';

const RuntimeDependencies = ['react', 'react-dom'];

const ExactVersion = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/u;

/** The problems in the package's manifest. */
export function checkManifest(manifest) {
  const problems = [];
  const runtime = Object.keys(manifest.dependencies ?? {}).sort();
  if (runtime.join(',') !== RuntimeDependencies.join(',')) {
    problems.push(`package.json: the runtime dependencies are ${runtime.join(', ') || 'none'}; they must be exactly ${RuntimeDependencies.join(' and ')}.`);
  }

  for (const group of ['dependencies', 'devDependencies', 'optionalDependencies', 'peerDependencies']) {
    for (const [name, version] of Object.entries(manifest[group] ?? {})) {
      if (typeof version !== 'string' || !ExactVersion.test(version)) {
        problems.push(`package.json: ${group} names ${name} at '${version}', which is not one exact version.`);
      }
    }
  }

  for (const group of ['bundledDependencies', 'bundleDependencies', 'overrides']) {
    if (manifest[group] !== undefined) {
      problems.push(`package.json: ${group} is not used by this package.`);
    }
  }

  return problems;
}

/** The problems in the package's lockfile. */
export function checkLockfile(lockfile) {
  const problems = [];
  if (lockfile.lockfileVersion !== 3) {
    problems.push(`package-lock.json: lockfileVersion is ${lockfile.lockfileVersion}; it must be 3.`);
  }

  for (const [path, entry] of Object.entries(lockfile.packages ?? {})) {
    if (path === '') {
      continue;
    }

    if (entry.link === true) {
      problems.push(`package-lock.json: ${path} is a link to a local folder.`);
      continue;
    }

    if (typeof entry.resolved !== 'string' || !entry.resolved.startsWith(Registry)) {
      problems.push(`package-lock.json: ${path} resolves from '${entry.resolved}', not the public registry.`);
    }

    if (typeof entry.integrity !== 'string' || !entry.integrity.startsWith('sha512-')) {
      problems.push(`package-lock.json: ${path} carries no sha512 integrity hash.`);
    }
  }

  return problems;
}

/** The problems in the package's .npmrc. */
export function checkNpmrc(text) {
  const settings = new Map(text
    .split(/\r?\n/u)
    .map((line) => line.trim())
    .filter((line) => line !== '' && !line.startsWith('#') && !line.startsWith(';'))
    .map((line) => {
      const at = line.indexOf('=');
      return at < 0
        ? [line, '']
        : [line.slice(0, at).trim(), line.slice(at + 1).trim()];
    }));
  const expected = [['ignore-scripts', 'true'], ['save-exact', 'true'], ['registry', Registry]];
  return expected
    .filter(([key, value]) => settings.get(key) !== value)
    .map(([key, value]) => `.npmrc: ${key} must be ${value}.`);
}

const AgentsVersion = /\bNode (\d+\.\d+\.\d+)\b/gu;

const WorkflowVersion = /^\s*node-version:(.*)$/u;

/**
 * The problems in the places naming the package's Node version: the lockfile's root entry, the .nvmrc line, every
 * node-version value in the CI workflow, and every "Node <major>.<minor>.<patch>" in AGENTS.md, each held to the
 * manifest's engines.node. The last three are given as text; whitespace around the .nvmrc line and each node-version
 * value is ignored, and so is each line's ending, so a checkout with CRLF line endings reads the same.
 */
export function checkNodeVersions(manifest, lockfile, nvmrc, workflow, agents) {
  const expected = manifest.engines?.node;
  if (typeof expected !== 'string' || expected.trim() === '') {
    return ['package.json: engines.node names no Node version, so the places naming it have nothing to agree with.'];
  }

  const source = `package.json's engines.node names ${expected}`;
  const problems = [];
  const compare = (place, found) => {
    if (found === undefined || found === '') {
      problems.push(`${place} names no Node version; ${source}.`);
    } else if (found !== expected) {
      problems.push(`${place} names Node ${found}; ${source}.`);
    }
  };

  const locked = lockfile.packages?.['']?.engines?.node;
  compare('package-lock.json: the root entry\'s engines.node', typeof locked === 'string'
    ? locked
    : undefined);

  compare('.nvmrc', nvmrc.trim());

  const lines = (text) => text.split(/\r?\n/u);
  const versions = lines(workflow).flatMap((line, at) => {
    const match = WorkflowVersion.exec(line);
    return match === null
      ? []
      : [[at + 1, match[1].trim()]];
  });
  if (versions.length === 0) {
    compare('../.github/workflows/ci.yml: node-version', undefined);
  }

  for (const [line, found] of versions) {
    compare(`../.github/workflows/ci.yml:${line}: node-version`, found);
  }

  const named = lines(agents).flatMap((line, at) => [...line.matchAll(AgentsVersion)].map((match) => [at + 1, match[1]]));
  if (named.length === 0) {
    compare('../AGENTS.md', undefined);
  }

  for (const [line, found] of named) {
    compare(`../AGENTS.md:${line}`, found);
  }

  return problems;
}
