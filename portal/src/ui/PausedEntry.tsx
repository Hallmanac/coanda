import { useState } from 'react';
import type { Answer } from '../api/daemon';
import type { PausedFlowRun } from '../api/views';
import { ActResult, ReasonForm, ResumeForm, outcomeOf, type ActOutcome, type ResumeGiven } from './acts';
import { Authored, Fact } from './Authored';
import { PausedIcon } from './icons';
import { when } from './time';

/** The two acts on a paused flow run, each answered by the daemon. */
export type PausedActs = {
  readonly resume: (entry: PausedFlowRun, given: ResumeGiven) => Promise<Answer<null>>;
  readonly stop: (entry: PausedFlowRun, reason: string) => Promise<Answer<null>>;
};

/**
 * A paused flow run: every value the daemon gave for it in one authored region, and below it, outside that region, the
 * fields and buttons that resume or stop it.
 */
export function PausedEntry({ entry, acts }: { readonly entry: PausedFlowRun; readonly acts: PausedActs }) {
  const [outcome, setOutcome] = useState<ActOutcome>({ kind: 'none' });
  const busy = outcome.kind === 'busy';

  const resume = async (given: ResumeGiven) => {
    setOutcome({ kind: 'busy' });
    setOutcome(outcomeOf(await acts.resume(entry, given), 'The flow run was resumed. It leaves this list at the next refresh.'));
  };

  const stop = async (reason: string) => {
    setOutcome({ kind: 'busy' });
    setOutcome(outcomeOf(await acts.stop(entry, reason), 'The flow run was stopped. It leaves this list at the next refresh.'));
  };

  const paused = when(entry.pausedAt);
  return (
    <article className="entry entry-paused" aria-label="Paused flow run">
      <header className="entry-head">
        <PausedIcon className="entry-mark" />
        <h3>Paused flow run</h3>
      </header>

      <Authored>
        <dl className="facts">
          <Fact name="Project" value={entry.project} mono />
          <Fact name="Parcel" value={entry.parcelTitle} />
          <Fact name="Flow" value={entry.flowName} mono />
          <Fact name="Step" value={entry.step} mono />
          <Fact name="Reason" value={entry.reason} />
          <Fact name="Lever" value={entry.lever} />
          <Fact name="Paused" value={paused ?? entry.pausedAt} />
        </dl>
      </Authored>

      <div className="acts">
        <ResumeForm busy={busy} onResume={(given) => void resume(given)} />
        <ReasonForm act="stop" keep="Keep it paused" busy={busy} onSend={(reason) => void stop(reason)} />
      </div>

      <ActResult outcome={outcome} refused="The daemon refused the act, and the flow run is still paused. Its message follows." />
    </article>
  );
}
