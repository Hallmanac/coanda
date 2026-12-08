// Text another author wrote is drawn as text and nothing else. React already sets a string child as a text node, so
// no markup in it is ever read; what is left is text that can deceive the reader rather than the browser. The
// bidirectional controls below can reorder what a line shows, so each is replaced by a visible mark naming it.

const BidiControls = /[\u061C\u200E\u200F\u202A-\u202E\u2066-\u2069]/gu;

/** The value with every bidirectional control replaced by a visible mark such as [U+202E]. */
export function plain(value: string): string {
  return value.replace(BidiControls, (control) => `[U+${(control.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`);
}
