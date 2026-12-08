// Text another author wrote is drawn as text and nothing else. React already sets a string child as a text node, so
// no markup in it is ever read; what is left is text that can deceive the reader rather than the browser. The
// bidirectional controls below can reorder what a line shows, and the zero-width and tag characters draw nothing at all
// while changing what the text says to a machine that reads it, so each is replaced by a visible mark naming it.

/**
 * The bidirectional controls (U+061C, U+200E, U+200F, U+202A to U+202E, U+2066 to U+2069), the zero-width space, word
 * joiner, and byte order mark (U+200B, U+2060, U+FEFF), and the tag characters (U+E0000 to U+E007F).
 */
const Hidden = /[\u061C\u200B\u200E\u200F\u202A-\u202E\u2060\u2066-\u2069\uFEFF\u{E0000}-\u{E007F}]/gu;

/** The value with every bidirectional control, zero-width character, and tag character replaced by a visible mark such as [U+202E]. */
export function plain(value: string): string {
  return value.replace(Hidden, (hidden) => `[U+${(hidden.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`);
}
