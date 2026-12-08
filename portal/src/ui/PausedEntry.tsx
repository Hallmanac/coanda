import { useId, useState } from 'react';
import type { Answer } from '../api/daemon';
import type { PausedFlowRun } from '../api/views';
import { Authored, AuthoredMessage, Fact } from './Authored';
import { PausedIcon, ResumeIcon, StopIcon } from './icons';
import { when } from './time';

/** The two acts on a paused flow run, each answered by the daemon. */
export type PausedActs = {
  readonly resume: (entry: PausedFlowRun, given: { readonly note?: string; readonly answer?: string }) => Promise<Answer<null>>;
  readonly stop: (entry: PausedFlowRun, reason: string) => Promise<Answer<null>>;
};

type Outcome =
  | { readonly kind: 'none' }
  | { readonly kind: 'busy' }
  | { readonly kind: 'done'; readonly sentence: string }
  | { readonly kind: 'refused'; readonly message: string }
  | { readonly kind: 'unreachable' };

/**
 * A paused flow run: every value the daemon gave for it in one authored region, and below it, outside that region, the
 * fields and buttons that resume or stop it.
 */
export function PausedEntry({ entry, acts }: { readonly entry: PausedFlowRun; readonly acts: PausedActs }) {
  const ids = useId();
  const [note, setNote] = useState('');
  const [answer, setAnswer] = useState('');
  const [stopping, setStopping] = useState(false);
  const [reason, setReason] = useState('');
  const [blankReason, setBlankReason] = useState(false);
  const [outcome, setOutcome] = useState<Outcome>({ kind: 'none' });
  const busy = outcome.kind === 'busy';

  const settle = (answered: Answer<null>, sentence: string) => {
    switch (answered.kind) {
      case 'ok':
        setOutcome({ kind: 'done', sentence });
        return;
      case 'refused':
        setOutcome({ kind: 'refused', message: answered.message });
        return;
      case 'unreachable':
        setOutcome({ kind: 'unreachable' });
        return;
      case 'unauthorized':
        // The screen above ends the session and replaces itself with the sentence that says so.
        setOutcome({ kind: 'none' });
        return;
    }
  };

  const resume = async () => {
    setOutcome({ kind: 'busy' });
    const given: { note?: string; answer?: string } = {};
    if (note.trim() !== '') {
      given.note = note.trim();
    }

    if (answer.trim() !== '') {
      given.answer = answer.trim();
    }

    settle(await acts.resume(entry, given), 'The flow run was resumed. It leaves this list at the next refresh.');
  };

  const stop = async () => {
    if (reason.trim() === '') {
      setBlankReason(true);
      return;
    }

    setBlankReason(false);
    setOutcome({ kind: 'busy' });
    settle(await acts.stop(entry, reason.trim()), 'The flow run was stopped. It leaves this list at the next refresh.');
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
        <div className="act act-resume">
          <label htmlFor={`${ids}-note`}>Note for the record (optional)</label>
          <input id={`${ids}-note`} type="text" value={note} disabled={busy} onChange={(e) => setNote(e.target.value)} />
          <label htmlFor={`${ids}-answer`}>Answer for the step it resumes at (optional)</label>
          <input id={`${ids}-answer`} type="text" value={answer} disabled={busy} onChange={(e) => setAnswer(e.target.value)} />
          <button type="button" className="button button-go" disabled={busy} onClick={() => void resume()}>
            <ResumeIcon />
            <span>Resume</span>
          </button>
        </div>

        <div className="act act-stop">
          {stopping
            ? (
              <>
                <label htmlFor={`${ids}-reason`}>Why stop this flow run?</label>
                <textarea id={`${ids}-reason`} rows={2} value={reason} disabled={busy} onChange={(e) => setReason(e.target.value)} />
                {blankReason && <p className="act-problem" role="alert">Give a reason before stopping the flow run.</p>}
                <div className="act-row">
                  <button type="button" className="button button-danger" disabled={busy} onClick={() => void stop()}>
                    <StopIcon />
                    <span>Stop</span>
                  </button>
                  <button type="button" className="button button-quiet" disabled={busy} onClick={() => { setStopping(false); setBlankReason(false); }}>
                    Keep it paused
                  </button>
                </div>
              </>
            )
            : (
              <button type="button" className="button button-danger-quiet" disabled={busy} onClick={() => setStopping(true)}>
                <StopIcon />
                <span>Stop</span>
              </button>
            )}
        </div>
      </div>

      <Result outcome={outcome} />
    </article>
  );
}

function Result({ outcome }: { readonly outcome: Outcome }) {
  switch (outcome.kind) {
    case 'busy':
      return <p className="entry-status" role="status">Waiting for the daemon to answer.</p>;
    case 'done':
      return <p className="entry-status entry-done" role="status">{outcome.sentence}</p>;
    case 'unreachable':
      return <p className="entry-status entry-problem" role="alert">The daemon did not answer, so nothing changed. Try again once it is running.</p>;
    case 'refused':
      return (
        <div className="entry-refusal" role="alert">
          <p className="entry-status entry-problem">The daemon refused the act, and the flow run is still paused. Its message follows.</p>
          <AuthoredMessage message={outcome.message} />
        </div>
      );
    case 'none':
      return null;
  }
}
