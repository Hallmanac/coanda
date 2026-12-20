// The package's lint rules, read over the syntax tree the TypeScript compiler parses, so the lint adds no dependency
// beyond the compiler the type check already uses. Each rule guards the page's plain-text and same-origin rules:
//
// - No name that writes markup or runs a string as code: dangerouslySetInnerHTML, innerHTML, outerHTML,
//   insertAdjacentHTML, srcdoc, createContextualFragment, setHTMLUnsafe, parseHTMLUnsafe, eval, document.write and
//   document.writeln, the Function constructor, and a string handed to setTimeout or setInterval.
// - An address attribute (href, src, srcSet, xlinkHref, action, formAction, poster) holds a string literal or a
//   default import of one of the package's own files, never any other expression, and no intrinsic element takes a
//   spread of attributes, which could carry one. No address is set outside markup either: no assignment to an href or
//   src member and no setAttribute call.
// - No inline style: no style attribute, and no style or script element.
// - One module calls the network: only the fetch wrapper names fetch, XMLHttpRequest, WebSocket, EventSource,
//   sendBeacon, or importScripts, and no module imports code at run time with import().
// - No character plain() marks is written raw: a character that draws nothing or acts as a control reads as nothing in
//   the source, or reorders what a reviewer sees, so each is written as an escape. A carriage return before a line feed
//   is a line ending and passes. This rule alone, hiddenCharacters(), also reads the files hiddenOnlyFiles() names: the
//   package's own scripts, its Vite configuration, its page, and its style sheets.

import { readdirSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import ts from 'typescript';

/** The one module allowed to reach the network, relative to the package's folder. */
export const FetchWrapper = 'src/api/daemon.ts';

const MarkupNames = new Set([
  'dangerouslySetInnerHTML',
  'innerHTML',
  'outerHTML',
  'insertAdjacentHTML',
  'srcdoc',
  'srcDoc',
  'createContextualFragment',
  'setHTMLUnsafe',
  'parseHTMLUnsafe',
  'eval',
]);

const NetworkNames = new Set(['fetch', 'XMLHttpRequest', 'WebSocket', 'EventSource', 'sendBeacon', 'importScripts']);

const AddressAttributes = new Set(['href', 'src', 'srcSet', 'xlinkHref', 'xlink:href', 'action', 'formAction', 'poster']);

const AddressMembers = new Set(['href', 'src', 'srcset', 'action', 'formAction', 'poster']);

/**
 * The problems in one file's text, each a line naming where and what. The file name is relative to the package's
 * folder, with forward slashes.
 */
export function check(fileName, text) {
  const kind = fileName.endsWith('.tsx') || fileName.endsWith('.jsx')
    ? ts.ScriptKind.TSX
    : ts.ScriptKind.TS;
  const source = ts.createSourceFile(fileName, text, ts.ScriptTarget.Latest, true, kind);
  const ownFiles = ownFileImports(source);
  const mayFetch = fileName === FetchWrapper;
  const problems = [];

  const report = (node, message) => {
    const { line, character } = source.getLineAndCharacterOfPosition(node.getStart(source));
    problems.push(`${fileName}:${line + 1}:${character + 1}: ${message}`);
  };

  const visit = (node) => {
    const name = nameOf(node);
    if (name !== null && MarkupNames.has(name)) {
      report(node, `'${name}' writes markup or runs a string as code; draw text as text.`);
    }

    if (name !== null && NetworkNames.has(name) && !mayFetch) {
      report(node, `'${name}' reaches the network; only ${FetchWrapper} may.`);
    }

    if (ts.isPropertyAccessExpression(node) && ['write', 'writeln'].includes(node.name.text) && /document$/iu.test(node.expression.getText(source))) {
      report(node, 'document.write writes markup; draw text as text.');
    }

    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const callee = node.expression;
      if (ts.isIdentifier(callee) && callee.text === 'Function') {
        report(node, 'The Function constructor runs a string as code.');
      }

      const calleeName = ts.isIdentifier(callee)
        ? callee.text
        : ts.isPropertyAccessExpression(callee)
          ? callee.name.text
          : null;
      const first = node.arguments?.[0];
      if ((calleeName === 'setTimeout' || calleeName === 'setInterval') && first !== undefined && isStringy(first)) {
        report(node, `${calleeName} with a string runs it as code.`);
      }

      if (calleeName === 'setAttribute' || calleeName === 'setAttributeNS') {
        report(node, `${calleeName} can set an address or an inline style; set attributes through JSX.`);
      }

      if (callee.kind === ts.SyntaxKind.ImportKeyword) {
        report(node, 'import() loads code at run time; import it statically.');
      }
    }

    if (ts.isBinaryExpression(node) && isAssignment(node.operatorToken.kind)) {
      const target = node.left;
      const member = ts.isPropertyAccessExpression(target)
        ? target.name.text
        : ts.isElementAccessExpression(target) && ts.isStringLiteralLike(target.argumentExpression)
          ? target.argumentExpression.text
          : null;
      if (member !== null && AddressMembers.has(member)) {
        report(node, `Assigning '${member}' sets an address outside markup.`);
      }
    }

    if (ts.isJsxSelfClosingElement(node) || ts.isJsxOpeningElement(node)) {
      const tag = node.tagName.getText(source);
      if (tag === 'script' || tag === 'style') {
        report(node, `A <${tag}> element is inline code or style, which the page's policy refuses.`);
      }

      const intrinsic = /^[a-z]/u.test(tag);
      for (const attribute of node.attributes.properties) {
        if (ts.isJsxSpreadAttribute(attribute)) {
          if (intrinsic) {
            report(attribute, `A spread of attributes onto <${tag}> could carry an address; name each attribute.`);
          }

          continue;
        }

        const attributeName = attribute.name.getText(source);
        if (attributeName === 'style') {
          report(attribute, 'An inline style is refused by the page\'s policy; use a class.');
        }

        if (AddressAttributes.has(attributeName) && !isOwnAddress(attribute.initializer, ownFiles)) {
          report(attribute, `'${attributeName}' must be a string literal or an imported file of the package.`);
        }
      }
    }

    ts.forEachChild(node, visit);
  };

  visit(source);

  return [...problems, ...hiddenCharacters(fileName, text)];
}

/**
 * The problems of the one rule that reads any text, not only a module: each character isHidden() answers true for that
 * is written raw, but a carriage return directly before a line feed, named by line, column, and code point. The file
 * name is relative to the package's folder, with forward slashes.
 */
export function hiddenCharacters(fileName, text) {
  const problems = [];
  let line = 1;
  let column = 1;
  const characters = [...text];
  characters.forEach((character, index) => {
    const point = character.codePointAt(0) ?? 0;
    if (isHidden(point) && !(point === 0x0d && characters[index + 1] === '\n')) {
      const named = point.toString(16).toUpperCase().padStart(4, '0');
      problems.push(`${fileName}:${line}:${column}: U+${named} is written raw, where no reader can see it; write it as an escape.`);
    }

    if (character === '\n') {
      line += 1;
      column = 1;
    } else {
      column += character.length;
    }
  });

  return problems;
}

/** The names of the files the lint reads as script modules: the extensions TypeScript and JavaScript files take. */
const ScriptModule = /\.(?:ts|tsx|js|jsx|mjs|cjs)$/u;

/** Every script module at any depth under a folder, each as a full path. */
export function scriptModules(folder) {
  return walk(folder, (name) => ScriptModule.test(name));
}

/**
 * The files the lint reads for hidden characters alone, beside the modules under src/: every script module at any depth
 * under scripts/, the Vite configuration, the page, and every style sheet at any depth under src/. Each is relative to
 * the package's folder, with forward slashes.
 */
export function hiddenOnlyFiles(root) {
  const relativeTo = (path) => relative(root, path).split(sep).join('/');
  return [
    ...scriptModules(join(root, 'scripts')).map(relativeTo),
    'vite.config.mjs',
    'index.html',
    ...walk(join(root, 'src'), (name) => name.endsWith('.css')).map(relativeTo),
  ];
}

function walk(folder, wanted) {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) {
      return walk(path, wanted);
    }

    return wanted(entry.name)
      ? [path]
      : [];
  });
}

/** The ranges of code points isHidden() answers true for, first and last each included. */
const HiddenRanges = [
  [0x0000, 0x0008],
  [0x000b, 0x001f],
  [0x007f, 0x009f],
  [0x00ad, 0x00ad],
  [0x034f, 0x034f],
  [0x061c, 0x061c],
  [0x115f, 0x1160],
  [0x17b4, 0x17b5],
  [0x180b, 0x180f],
  [0x200b, 0x200b],
  [0x200e, 0x200f],
  [0x2028, 0x202e],
  [0x2060, 0x206f],
  [0x3164, 0x3164],
  [0xfe00, 0xfe0d],
  [0xfeff, 0xfeff],
  [0xffa0, 0xffa0],
  [0xfff0, 0xfffb],
  [0x1bca0, 0x1bca3],
  [0x1d173, 0x1d17a],
  [0xe0000, 0xe0fff],
];

/**
 * Whether a code point is one plain() marks, wherever it stands: every Default_Ignorable_Code_Point but U+200C, U+200D,
 * U+FE0E, and U+FE0F, the interlinear annotation characters (U+FFF9 to U+FFFB), the line and paragraph separators
 * (U+2028, U+2029), and the C0 and C1 controls but tab and line feed. plain() and check() leave a carriage return that a
 * line feed directly follows alone, since that is an ordinary line ending; this answers true for a carriage return. The
 * list is in numbers rather than escapes so that no tool that turns escapes into characters can write the characters it
 * guards against into this file, and a test fails when it differs from the one plain() reads.
 */
export function isHidden(point) {
  return HiddenRanges.some(([first, last]) => point >= first && point <= last);
}

/** The text an identifier, a private name, or a string in a member's place names, or null for any other node. */
function nameOf(node) {
  if (ts.isIdentifier(node) || ts.isPrivateIdentifier(node)) {
    return node.text;
  }

  if (ts.isStringLiteralLike(node)) {
    const parent = node.parent;
    const inMemberPlace = (ts.isElementAccessExpression(parent) && parent.argumentExpression === node)
      || (ts.isPropertyAssignment(parent) && parent.name === node)
      || ts.isComputedPropertyName(parent)
      || (ts.isJsxAttribute(parent) && parent.name === node);
    return inMemberPlace
      ? node.text
      : null;
  }

  return null;
}

function isStringy(node) {
  return ts.isStringLiteralLike(node) || ts.isTemplateExpression(node);
}

function isAssignment(kind) {
  return kind >= ts.SyntaxKind.FirstAssignment && kind <= ts.SyntaxKind.LastAssignment;
}

// A default import of one of these asset files gives the address the bundler chose for it. A query or a fragment can
// ask the bundler for something other than that address (?raw gives the file's text, ?inline a data: address), and a
// module of the package can export any string as its default, so neither counts as a file of the package.
const OwnAssetFile = /^\.{1,2}\/[^?#]*\.(?:svg|png|jpg|jpeg|gif|webp|avif|ico|woff2)$/u;

/** The names a file binds by a default import of an asset file of the package, whose value is that file's address. */
function ownFileImports(source) {
  const names = new Set();
  for (const statement of source.statements) {
    if (!ts.isImportDeclaration(statement) || !ts.isStringLiteral(statement.moduleSpecifier)) {
      continue;
    }

    const from = statement.moduleSpecifier.text;
    const imported = statement.importClause?.name;
    if (OwnAssetFile.test(from) && imported !== undefined && !statement.importClause.isTypeOnly) {
      names.add(imported.text);
    }
  }

  return names;
}

/** True for an attribute value that is a string literal or a name bound by a default import of the package's own file. */
function isOwnAddress(initializer, ownFiles) {
  if (initializer === undefined) {
    return false;
  }

  if (ts.isStringLiteral(initializer)) {
    return true;
  }

  if (!ts.isJsxExpression(initializer) || initializer.expression === undefined) {
    return false;
  }

  const expression = initializer.expression;
  return ts.isNoSubstitutionTemplateLiteral(expression)
    || ts.isStringLiteral(expression)
    || (ts.isIdentifier(expression) && ownFiles.has(expression.text));
}
