// Rules over the built bundle, which the daemon serves under a content security policy that allows only the page's own
// origin and no inline script or style: the built index.html holds no inline script, no style element, no style
// attribute, and no event handler attribute, and the index.html and every CSS file name only addresses of files in the
// bundle, relative to the page, never another origin, a data: address, or any scheme at all.

/** The problems in the built index.html; exists says whether a relative address names a file of the bundle. */
export function checkIndex(html, exists) {
  const problems = [];
  for (const [, attributes, body] of html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script\s*>/giu)) {
    if (!/\ssrc\s*=/iu.test(attributes) || body.trim() !== '') {
      problems.push('index.html: a script element is inline; every script must be a file named by src.');
    }
  }

  if (/<style\b/iu.test(html)) {
    problems.push('index.html: a style element is inline style.');
  }

  if (/<base\b/iu.test(html)) {
    problems.push('index.html: a base element moves every relative address.');
  }

  for (const [tag] of html.matchAll(/<[a-z][^>]*>/giu)) {
    if (/\sstyle\s*=/iu.test(tag)) {
      problems.push(`index.html: ${tag} carries an inline style.`);
    }

    if (/\son[a-z]+\s*=/iu.test(tag)) {
      problems.push(`index.html: ${tag} carries an inline event handler.`);
    }

    if (/http-equiv\s*=\s*["']?refresh/iu.test(tag)) {
      problems.push(`index.html: ${tag} moves the page to another address.`);
    }
  }

  for (const [, , address] of html.matchAll(/\s(src|href|srcset|action|poster|data)\s*=\s*["']([^"']*)["']/giu)) {
    problems.push(...checkAddress('index.html', address, '', exists));
  }

  return problems;
}

/** The problems in one built CSS file, named by its path relative to the bundle's folder. */
export function checkCss(name, css, exists) {
  const problems = [];
  const folder = name.includes('/')
    ? name.slice(0, name.lastIndexOf('/') + 1)
    : '';
  for (const [, , address] of css.matchAll(/url\(\s*(["']?)([^"')]*)\1\s*\)/giu)) {
    problems.push(...checkAddress(name, address, folder, exists));
  }

  for (const [statement] of css.matchAll(/@import\b[^;]*;/giu)) {
    problems.push(`${name}: ${statement} loads another style sheet at run time.`);
  }

  return problems;
}

function checkAddress(name, address, folder, exists) {
  const trimmed = address.trim();
  if (trimmed === '' || trimmed.startsWith('#')) {
    return [];
  }

  if (/^[a-z][a-z0-9+.-]*:/iu.test(trimmed) || trimmed.startsWith('//') || trimmed.startsWith('/') || trimmed.includes('\\')) {
    return [`${name}: '${trimmed}' is not an address of a file of the bundle relative to the page.`];
  }

  const path = resolve(folder, trimmed.split(/[?#]/u)[0]);
  return path !== null && exists(path)
    ? []
    : [`${name}: '${trimmed}' names no file of the bundle.`];
}

/** A relative address resolved against a folder of the bundle, or null when it climbs out of the bundle. */
function resolve(folder, address) {
  const parts = [];
  for (const segment of `${folder}${address}`.split('/')) {
    if (segment === '' || segment === '.') {
      continue;
    }

    if (segment === '..') {
      if (parts.length === 0) {
        return null;
      }

      parts.pop();
      continue;
    }

    parts.push(segment);
  }

  return parts.join('/');
}
