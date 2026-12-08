import { useCallback, useEffect, useRef } from 'react';

/** What a poll asks for next: another in one interval, or none ever again. */
export type PollNext = 'again' | 'stop';

/** How often the open screen reads the routes it shows, while its tab is visible. */
export const PollInterval = 5000;

/**
 * Runs the poll at once and then one interval after each poll ends, while the document is visible. When
 * the tab is hidden the timer is cleared and any poll in flight is aborted; when it is visible again a poll runs at
 * once. A poll that answers 'stop' ends the polling for good. The function returned runs a poll now, as after an act.
 */
export function usePolling(poll: (signal: AbortSignal) => Promise<PollNext>, interval: number = PollInterval): () => void {
  const latest = useRef(poll);
  const now = useRef<() => void>(() => undefined);

  useEffect(() => {
    latest.current = poll;
  }, [poll]);

  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | undefined;
    let inFlight: AbortController | null = null;
    let ended = false;

    const halt = () => {
      if (timer !== undefined) {
        clearTimeout(timer);
        timer = undefined;
      }

      inFlight?.abort();
      inFlight = null;
    };

    const run = async () => {
      halt();
      const own = new AbortController();
      inFlight = own;
      let next: PollNext;
      try {
        next = await latest.current(own.signal);
      } catch {
        next = 'again';
      }

      if (own.signal.aborted || ended) {
        return;
      }

      inFlight = null;
      if (next === 'stop') {
        ended = true;
        return;
      }

      if (document.visibilityState === 'visible') {
        timer = setTimeout(() => void run(), interval);
      }
    };

    const onVisibility = () => {
      if (ended) {
        return;
      }

      if (document.visibilityState === 'visible') {
        void run();
      } else {
        halt();
      }
    };

    now.current = () => {
      if (!ended && document.visibilityState === 'visible') {
        void run();
      }
    };

    document.addEventListener('visibilitychange', onVisibility);
    if (document.visibilityState === 'visible') {
      void run();
    }

    return () => {
      ended = true;
      halt();
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [interval]);

  return useCallback(() => now.current(), []);
}
