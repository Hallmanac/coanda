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
// - No character plain() marks is written raw: a bidirectional control, zero-width character, or tag character in the
//   source reads as nothing, or reorders what a reviewer sees, so each is written as an escape.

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

  text.split('\n').forEach((line, index) => {
    let column = 0;
    for (const character of line) {
      const point = character.codePointAt(0) ?? 0;
      if (isHidden(point)) {
        const named = point.toString(16).toUpperCase().padStart(4, '0');
        problems.push(`${fileName}:${index + 1}:${column + 1}: U+${named} is written raw, where no reader can see it; write it as an escape.`);
      }

      column += character.length;
    }
  });

  return problems;
}

/**
 * Whether a code point is one plain() marks: a bidirectional control (U+061C, U+200E, U+200F, U+202A to U+202E, U+2066
 * to U+2069), the zero-width space, word joiner, or byte order mark (U+200B, U+2060, U+FEFF), or a tag character
 * (U+E0000 to U+E007F). The list is in numbers rather than escapes so that no tool that turns escapes into characters
 * can write the characters it guards against into this file.
 */
function isHidden(point) {
  return [0x061c, 0x200b, 0x200e, 0x200f, 0x2060, 0xfeff].includes(point)
    || (point >= 0x202a && point <= 0x202e)
    || (point >= 0x2066 && point <= 0x2069)
    || (point >= 0xe0000 && point <= 0xe007f);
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
