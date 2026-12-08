// The one-time code arrives in the address's fragment, which a browser never sends to a server. It is read once and
// the fragment is cleared from the address before the page makes any request, so the code is not left in the
// address bar or the history.

/** The code the address's fragment carries, or null when it carries none; the fragment is cleared either way. */
export function takeCode(location: Location, history: History): string | null {
  const fragment = location.hash;
  if (fragment !== '') {
    history.replaceState(history.state, '', `${location.pathname}${location.search}`);
  }

  const code = new URLSearchParams(fragment.replace(/^#/u, '')).get('code');
  return code === null || code === ''
    ? null
    : code;
}
