import { useCallback, useMemo, useState } from 'react';
import { listHeld, listPaused, resumeFlowRun, stopFlowRun, type Answer } from '../api/daemon';
import type { HeldEntry as Held, PausedFlowRun } from '../api/views';
import { AuthoredMessage } from './Authored';
import { HeldEntry } from './HeldEntry';
import { PausedEntry, type PausedActs } from './PausedEntry';
import { usePolling, type PollNext } from './usePolling';

type Problem =
  | { readonly kind: 'refused'; readonly message: string }
  | { readonly kind: 'unreachable' };

/**
 * The needs-you screen: every paused flow run across every project, each with its resume and stop, and apart from
 * them the held parcels and held follows, shown without an act. It reads both lists every five seconds while the tab
 * is visible, and again at once after an act succeeds. Any call answering 401 ends the screen through onEnded.
 */
export function NeedsYou({ onEnded }: { readonly onEnded: () => void }) {
  const [paused, setPaused] = useState<readonly PausedFlowRun[] | null>(null);
  const [held, setHeld] = useState<readonly Held[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);

  const poll = useCallback(async (signal: AbortSignal): Promise<PollNext> => {
    const [pausedAnswer, heldAnswer] = await Promise.all([listPaused(signal), listHeld(signal)]);
    if (signal.aborted) {
      return 'again';
    }

    if (pausedAnswer.kind === 'unauthorized' || heldAnswer.kind === 'unauthorized') {
      onEnded();
      return 'stop';
    }

    if (pausedAnswer.kind === 'ok') {
      setPaused(pausedAnswer.value);
    }

    if (heldAnswer.kind === 'ok') {
      setHeld(heldAnswer.value);
    }

    setProblem(problemOf(pausedAnswer) ?? problemOf(heldAnswer));
    return 'again';
  }, [onEnded]);

  const refresh = usePolling(poll);

  const acts = useMemo<PausedActs>(() => {
    const after = (answered: Answer<null>): Answer<null> => {
      if (answered.kind === 'unauthorized') {
        onEnded();
      } else if (answered.kind === 'ok') {
        refresh();
      }

      return answered;
    };

    return {
      resume: async (entry, given) => after(await resumeFlowRun(entry, given)),
      stop: async (entry, reason) => after(await stopFlowRun(entry, reason)),
    };
  }, [onEnded, refresh]);

  return (
    <main className="screen">
      <header className="screen-head">
        <h1>Needs you</h1>
        <p className="screen-lede">
          Paused flow runs across every project, and the parcels and follows held apart from them. The list refreshes every
          five seconds while this tab is visible.
        </p>
      </header>

      {problem !== null && <ProblemNotice problem={problem} />}

      <section className="group" aria-labelledby="paused-heading">
        <h2 id="paused-heading">
          Paused flow runs
          {paused !== null && <span className="count">{paused.length}</span>}
        </h2>
        {paused === null
          ? <p className="empty">Reading the paused flow runs.</p>
          : paused.length === 0
            ? <p className="empty">No flow run is paused.</p>
            : (
              <div className="entries">
                {paused.map((entry, index) => <PausedEntry key={entry.flowRunId === '' ? `at-${index}` : entry.flowRunId} entry={entry} acts={acts} />)}
              </div>
            )}
      </section>

      <section className="group" aria-labelledby="held-heading">
        <h2 id="held-heading">
          Held parcels and follows
          {held !== null && <span className="count">{held.length}</span>}
        </h2>
        {held === null
          ? <p className="empty">Reading the held parcels and follows.</p>
          : held.length === 0
            ? <p className="empty">Nothing is held.</p>
            : (
              <div className="entries">
                {held.map((entry, index) => <HeldEntry key={`${entry.kindName}-${entry.parcelId}-${entry.flow}-${index}`} entry={entry} />)}
              </div>
            )}
      </section>
    </main>
  );
}

function problemOf<T>(answer: Answer<T>): Problem | null {
  switch (answer.kind) {
    case 'refused':
      return { kind: 'refused', message: answer.message };
    case 'unreachable':
      return { kind: 'unreachable' };
    default:
      return null;
  }
}

function ProblemNotice({ problem }: { readonly problem: Problem }) {
  return problem.kind === 'unreachable'
    ? <p className="notice notice-problem" role="alert">The daemon did not answer the last refresh. The page tries again in five seconds.</p>
    : (
      <div className="notice notice-problem" role="alert">
        <p>The daemon refused the last refresh. Its message follows.</p>
        <AuthoredMessage message={problem.message} />
      </div>
    );
}
