// Text another author wrote is drawn as text and nothing else. React already sets a string child as a text node, so
// no markup in it is ever read; what is left is text that can deceive the reader rather than the browser. A character
// that draws nothing or acts as a control can hide what a line says, reorder what it shows, or make two different
// stored strings look the same, so each is replaced by a visible mark naming it. The reader is a person, since no
// portal text is fed to an agent, and confusable letters are left as they are.

/**
 * The characters plain() marks:
 *
 * - every Default_Ignorable_Code_Point but U+200C, U+200D, U+FE0E, and U+FE0F, which scripts and most emoji sequences
 *   need: U+00AD, U+034F, U+061C, U+115F to U+1160, U+17B4 to U+17B5, U+180B to U+180F, U+200B, U+200E to U+200F,
 *   U+202A to U+202E, U+2060 to U+206F, U+3164, U+FE00 to U+FE0D, U+FEFF, U+FFA0, U+FFF0 to U+FFF8, U+1BCA0 to
 *   U+1BCA3, U+1D173 to U+1D17A, and U+E0000 to U+E0FFF (the tag characters and the variation selectors supplement);
 * - the interlinear annotation characters, U+FFF9 to U+FFFB;
 * - the line and paragraph separators, U+2028 and U+2029;
 * - the C0 and C1 controls but tab and line feed (U+0000 to U+0008, U+000B to U+001F, U+007F to U+009F), except a
 *   carriage return that a line feed directly follows, which is an ordinary line ending.
 *
 * The list is written out rather than read from \p{Default_Ignorable_Code_Point}, so that every browser marks the
 * same characters whatever version of Unicode it knows; a test holds it to that property under the pinned toolchain.
 * isHidden in scripts/lint-rules.mjs is the same list in numbers, and a test fails when the two differ.
 */
const Hidden = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F\u00AD\u034F\u061C\u115F\u1160\u17B4\u17B5\u180B-\u180F\u200B\u200E\u200F\u2028-\u202E\u2060-\u206F\u3164\uFE00-\uFE0D\uFEFF\uFFA0\uFFF0-\uFFFB\u{1BCA0}-\u{1BCA3}\u{1D173}-\u{1D17A}\u{E0000}-\u{E0FFF}]|\r(?!\n)/gu;

/** The value with every character that draws nothing or acts as a control replaced by a visible mark such as [U+00AD]. */
export function plain(value: string): string {
  return value.replace(Hidden, (hidden) => `[U+${(hidden.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`);
}
