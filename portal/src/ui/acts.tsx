import { useId, useState } from 'react';
import type { Answer } from '../api/daemon';
import { AuthoredMessage } from './Authored';
import { PausedIcon, ResumeIcon, StopIcon } from './icons';

// The forms an act on a flow run is made through, shared by the needs-you screen and a project's flow run view, and
// the line that says how the act came out. None of them draws a string from a daemon answer outside an authored region.

/** What a resume sends beside the project: a note for the record and an answer for the step, each only when given. */
export type ResumeGiven = { readonly note?: string; readonly answer?: string };

/** How the last act on one flow run came out. */
export type ActOutcome =
  | { readonly kind: 'none' }
  | { readonly kind: 'busy' }
  | { readonly kind: 'done'; readonly sentence: string }
  | { readonly kind: 'refused'; readonly message: string }
  | { readonly kind: 'unreachable' };

/** The outcome an answer to an act reads as, with the sentence to show when the daemon took it. */
export function outcomeOf(answered: Answer<null>, sentence: string): ActOutcome {
  switch (answered.kind) {
    case 'ok':
      return { kind: 'done', sentence };
    case 'refused':
      return { kind: 'refused', message: answered.message };
    case 'unreachable':
      return { kind: 'unreachable' };
    case 'unauthorized':
      // The screen above ends the session and replaces itself with the sentence that says so.
      return { kind: 'none' };
  }
}

/** The sentence the pause form shows before it sends, since a pause ends the work the step was doing. */
export const PauseWarning = 'Pausing ends the step in progress, and a resume performs that step again.';

/** The sentence the stop form shows before it sends, since a stop cannot be taken back. */
export const StopWarning = 'A stopped flow run cannot be resumed, so stopping ends its work for good.';

/** The resume form: an optional note for the record, an optional answer for the step, and the Resume button. */
export function ResumeForm({ busy, onResume }: { readonly busy: boolean; readonly onResume: (given: ResumeGiven) => void }) {
  const ids = useId();
  const [note, setNote] = useState('');
  const [answer, setAnswer] = useState('');

  const resume = () => {
    const given: { note?: string; answer?: string } = {};
    if (note.trim() !== '') {
      given.note = note.trim();
    }

    if (answer.trim() !== '') {
      given.answer = answer.trim();
    }

    onResume(given);
  };

  return (
    <div className="act act-resume">
      <label htmlFor={`${ids}-note`}>Note for the record (optional)</label>
      <input id={`${ids}-note`} type="text" value={note} disabled={busy} onChange={(e) => setNote(e.target.value)} />
      <label htmlFor={`${ids}-answer`}>Answer for the step it resumes at (optional)</label>
      <input id={`${ids}-answer`} type="text" value={answer} disabled={busy} onChange={(e) => setAnswer(e.target.value)} />
      <button type="button" className="button button-go" disabled={busy} onClick={resume}>
        <ResumeIcon />
        <span>Resume</span>
      </button>
    </div>
  );
}

/** The acts that ask for a reason. */
export type ReasonAct = 'stop' | 'pause';

const Words: Readonly<Record<ReasonAct, { readonly name: string; readonly question: string; readonly blank: string; readonly warning: string }>> = {
  stop: { name: 'Stop', question: 'Why stop this flow run?', blank: 'Give a reason before stopping the flow run.', warning: StopWarning },
  pause: { name: 'Pause', question: 'Why pause this flow run?', blank: 'Give a reason before pausing the flow run.', warning: PauseWarning },
};

/**
 * A button that opens a form asking why, and the form, which refuses an empty or blank reason without sending it.
 * Each form says what its act does before anything is sent: the pause form what a pause does to the step in progress,
 * and the stop form that a stopped flow run cannot be resumed. keep names the button that closes the form without acting.
 */
export function ReasonForm({ act, keep, busy, onSend }: {
  readonly act: ReasonAct;
  readonly keep: string;
  readonly busy: boolean;
  readonly onSend: (reason: string) => void;
}) {
  const ids = useId();
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const [blank, setBlank] = useState(false);
  const words = Words[act];
  const Icon = act === 'stop'
    ? StopIcon
    : PausedIcon;

  const send = () => {
    if (reason.trim() === '') {
      setBlank(true);
      return;
    }

    setBlank(false);
    onSend(reason.trim());
  };

  if (!open) {
    return (
      <div className={`act act-${act}`}>
        <button type="button" className={act === 'stop' ? 'button button-danger-quiet' : 'button button-quiet'} disabled={busy} onClick={() => setOpen(true)}>
          <Icon />
          <span>{words.name}</span>
        </button>
      </div>
    );
  }

  return (
    <div className={`act act-${act}`}>
      <label htmlFor={`${ids}-reason`}>{words.question}</label>
      <p className="act-warning" id={`${ids}-warning`}>{words.warning}</p>
      <textarea
        id={`${ids}-reason`}
        rows={2}
        value={reason}
        disabled={busy}
        aria-describedby={`${ids}-warning`}
        onChange={(e) => setReason(e.target.value)}
      />
      {blank && <p className="act-problem" role="alert">{words.blank}</p>}
      <div className="act-row">
        <button type="button" className={act === 'stop' ? 'button button-danger' : 'button button-hold'} disabled={busy} onClick={send}>
          <Icon />
          <span>{words.name}</span>
        </button>
        <button type="button" className="button button-quiet" disabled={busy} onClick={() => { setOpen(false); setBlank(false); }}>
          {keep}
        </button>
      </div>
    </div>
  );
}

/** The line under an act saying how it came out; a refusal shows the daemon's sentence in an authored region. */
export function ActResult({ outcome, refused }: { readonly outcome: ActOutcome; readonly refused: string }) {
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
          <p className="entry-status entry-problem">{refused}</p>
          <AuthoredMessage message={outcome.message} />
        </div>
      );
    case 'none':
      return null;
  }
}
