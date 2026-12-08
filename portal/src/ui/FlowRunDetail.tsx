import { useState } from 'react';
import type { Answer } from '../api/daemon';
import type { FlowRun, FlowRunStep } from '../api/views';
import { ActResult, ReasonForm, ResumeForm, outcomeOf, type ActOutcome, type ResumeGiven } from './acts';
import { Authored, DocumentFact, Fact } from './Authored';
import { when } from './time';

/** The three acts on a flow run, each answered by the daemon. */
export type FlowRunActs = {
  readonly pause: (run: FlowRun, reason: string) => Promise<Answer<null>>;
  readonly stop: (run: FlowRun, reason: string) => Promise<Answer<null>>;
  readonly resume: (run: FlowRun, given: ResumeGiven) => Promise<Answer<null>>;
};

/** Which acts a flow run is offered, decided by its status alone. */
export type OfferedActs = { readonly pause: boolean; readonly stop: boolean; readonly resume: boolean };

/**
 * The acts a flow run in a status is offered: a running one may be paused or stopped, a paused one resumed or stopped,
 * and an ended, stopped, or unknown one none. The daemon decides in the end; this only keeps an act it would refuse
 * for the status off the screen.
 */
export function offeredActs(status: string): OfferedActs {
  switch (status) {
    case 'running':
      return { pause: true, stop: true, resume: false };
    case 'paused':
      return { pause: false, stop: true, resume: true };
    default:
      return { pause: false, stop: false, resume: false };
  }
}

/**
 * A flow run's view, drawn from the list answer alone: its pause reason, lever, stop reason, and outcome where it holds
 * them, and every step visit with its answer or result as JSON text, all inside authored regions, and below them the
 * acts its status allows.
 */
export function FlowRunDetail({ run, acts }: { readonly run: FlowRun; readonly acts: FlowRunActs }) {
  const [outcome, setOutcome] = useState<ActOutcome>({ kind: 'none' });
  const busy = outcome.kind === 'busy';
  const offered = offeredActs(run.status);
  const keep = run.status === 'paused'
    ? 'Keep it paused'
    : 'Keep it running';

  const make = async (act: () => Promise<Answer<null>>, sentence: string) => {
    setOutcome({ kind: 'busy' });
    setOutcome(outcomeOf(await act(), sentence));
  };

  const said = [
    { name: 'Pause reason', value: run.pauseReason },
    { name: 'Lever', value: run.lever },
    { name: 'Stop reason', value: run.stopReason },
    { name: 'Outcome', value: run.outcome },
  ].filter((fact) => fact.value !== '');

  return (
    <section className="run-view" aria-label="Flow run view">
      {said.length > 0 && (
        <Authored>
          <dl className="facts">
            {said.map((fact) => <Fact key={fact.name} name={fact.name} value={fact.value} />)}
          </dl>
        </Authored>
      )}

      <h4 className="run-view-heading">Step visits</h4>
      {run.steps.length === 0
        ? <p className="empty">The flow run has entered no step yet.</p>
        : (
          <ol className="visits">
            {run.steps.map((step, index) => <StepVisit key={index} step={step} />)}
          </ol>
        )}

      <div className="acts acts-run">
        {offered.resume && (
          <ResumeForm busy={busy} onResume={(given) => void make(() => acts.resume(run, given), 'The flow run was resumed.')} />
        )}
        {offered.pause && (
          <ReasonForm act="pause" keep={keep} busy={busy} onSend={(reason) => void make(() => acts.pause(run, reason), 'The flow run was paused.')} />
        )}
        {offered.stop && (
          <ReasonForm act="stop" keep={keep} busy={busy} onSend={(reason) => void make(() => acts.stop(run, reason), 'The flow run was stopped.')} />
        )}
        {!offered.pause && !offered.stop && !offered.resume && (
          <p className="entry-note">The portal offers no act on a flow run that has ended or been stopped.</p>
        )}
      </div>

      <ActResult outcome={outcome} refused="The daemon refused the act, so the page read the flow runs again. Its message follows." />
    </section>
  );
}

function StepVisit({ step }: { readonly step: FlowRunStep }) {
  return (
    <li className="visit" aria-label="Step visit">
      <Authored>
        <dl className="facts">
          <Fact name="Step" value={step.step} mono />
          <Fact name="Kind" value={step.kind} mono />
          <Fact name="Performer" value={step.performer} mono />
          <Fact name="Started" value={when(step.startedAt) ?? step.startedAt} />
          <Fact name="Recorded" value={when(step.recordedAt) ?? step.recordedAt} />
          {step.answer !== '' && <DocumentFact name="Answer" json={step.answer} />}
          {step.result !== '' && <DocumentFact name="Result" json={step.result} />}
          {step.resumeAnswer !== '' && <Fact name="Resume answer" value={step.resumeAnswer} />}
          {step.unanswered !== '' && <Fact name="Ended unanswered" value={step.unanswered} />}
        </dl>
      </Authored>
    </li>
  );
}
