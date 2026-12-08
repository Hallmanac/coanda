const Format = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

/** A daemon timestamp as the reader's own locale writes it, or null when it is not one. */
export function when(timestamp: string): string | null {
  const at = new Date(timestamp);
  return timestamp === '' || Number.isNaN(at.getTime())
    ? null
    : Format.format(at);
}
