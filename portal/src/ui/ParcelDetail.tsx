import { useCallback, useState } from 'react';
import { listParcelFlowRuns } from '../api/daemon';
import type { FlowRun, Parcel, ParcelField, ParcelRelation } from '../api/views';
import { Authored, DocumentFact, Fact, FactList } from './Authored';
import { FlowRunDetail, type FlowRunActs } from './FlowRunDetail';
import { newestFirst, sameId, shortId, statusClass, useFlowRunActs } from './flowRuns';
import { ProblemNotice, firstProblem, type Problem } from './Problem';
import { when } from './time';
import { usePolling, type PollNext } from './usePolling';

/**
 * A parcel's view, drawn from the parcel list answer the parcels screen holds: what the parcel is, every field with its
 * kind and value, and every relation, resolving a related parcel's title from the same list. Below them it lists the
 * parcel's flow runs from GET /flow-runs, read every five seconds while the tab is visible, newest start first, and a
 * flow run opens to the view the project's screen draws, with its acts.
 */
export function ParcelDetail({ project, parcel, parcels, onOpen, onEnded }: {
  readonly project: string;
  readonly parcel: Parcel;
  readonly parcels: readonly Parcel[];
  readonly onOpen: (id: string) => void;
  readonly onEnded: () => void;
}) {
  const [runs, setRuns] = useState<readonly FlowRun[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [opened, setOpened] = useState<string | null>(null);

  const poll = useCallback(async (signal: AbortSignal): Promise<PollNext> => {
    const answer = await listParcelFlowRuns(project, parcel.id, signal);
    if (signal.aborted) {
      return 'again';
    }

    if (answer.kind === 'unauthorized') {
      onEnded();
      return 'stop';
    }

    if (answer.kind === 'ok') {
      setRuns(newestFirst(answer.value));
    }

    setProblem(firstProblem([answer]));
    return 'again';
  }, [project, parcel.id, onEnded]);

  const refresh = usePolling(poll);
  const acts = useFlowRunActs(project, onEnded, refresh);

  return (
    <section className="group parcel-view" aria-label="Parcel view">
      <h2>Parcel</h2>
      <article className="entry entry-parcel" aria-label="Parcel facts">
        <Authored>
          <dl className="facts">
            <Fact name="Type" value={parcel.type} mono />
            <Fact name="Stage" value={parcel.stage} mono />
            <Fact name="Title" value={parcel.title} />
            <Fact name="Id" value={shortId(parcel.id)} mono />
            <Fact name="Created by" value={parcel.createdBy} mono />
            <Fact name="Created" value={when(parcel.createdAt) ?? parcel.createdAt} />
            <Fact name="Last changed" value={when(parcel.updatedAt) ?? parcel.updatedAt} />
            {parcel.origin !== '' && <Fact name="Origin" value={parcel.origin} />}
            {parcel.resolution !== '' && <Fact name="Resolution" value={parcel.resolution} mono />}
            {parcel.closeReason !== '' && <Fact name="Close reason" value={parcel.closeReason} />}
          </dl>
        </Authored>
      </article>

      <h3 className="parcel-view-heading">
        Fields
        <span className="count">{parcel.fields.length}</span>
      </h3>
      {parcel.fields.length === 0
        ? <p className="empty">The parcel's type declares no field.</p>
        : (
          <ul className="parcel-items">
            {parcel.fields.map((field, index) => <FieldEntry key={index} field={field} />)}
          </ul>
        )}

      <h3 className="parcel-view-heading">
        Relations
        <span className="count">{parcel.relations.length}</span>
      </h3>
      {parcel.relations.length === 0
        ? <p className="empty">The parcel records no relation.</p>
        : (
          <ul className="parcel-items">
            {parcel.relations.map((relation, index) => (
              <RelationEntry key={index} relation={relation} related={parcels.find((candidate) => sameId(candidate.id, relation.relatedParcelId))} onOpen={onOpen} />
            ))}
          </ul>
        )}

      <h3 className="parcel-view-heading">
        Flow runs
        {runs !== null && <span className="count">{runs.length}</span>}
      </h3>
      {problem !== null && <ProblemNotice problem={problem} />}
      {runs === null
        ? <p className="empty">Reading the parcel's flow runs.</p>
        : runs.length === 0
          ? <p className="empty">No flow run has run on this parcel.</p>
          : (
            <div className="entries">
              {runs.map((run, index) => (
                <ParcelFlowRun
                  key={run.id === '' ? `at-${index}` : run.id}
                  run={run}
                  live={sameId(run.id, parcel.liveFlowRunId)}
                  open={run.id !== '' && run.id === opened}
                  onToggle={() => setOpened(run.id === opened ? null : run.id)}
                  acts={acts}
                />
              ))}
            </div>
          )}
    </section>
  );
}

function FieldEntry({ field }: { readonly field: ParcelField }) {
  return (
    <li className="parcel-item" aria-label="Field">
      <Authored>
        <dl className="facts">
          <Fact name="Field" value={field.name} mono />
          <Fact name="Kind" value={field.kind} mono />
          <FieldValueFacts field={field} />
        </dl>
      </Authored>
    </li>
  );
}

function FieldValueFacts({ field }: { readonly field: ParcelField }) {
  const value = field.value;
  switch (value.shape) {
    case 'text':
      return <Fact name="Value" value={value.text} missing="empty text" />;
    case 'items':
      return <FactList name="Value" values={value.items} />;
    case 'reference':
      return (
        <>
          <Fact name="Reference" value={value.id} mono />
          <Fact name="Address" value={value.url ?? ''} mono missing="The reference has no address." />
        </>
      );
    case 'none':
      return <Fact name="Value" value="" missing="The field holds no value." />;
    case 'unread':
      return <DocumentFact name="Value" json={value.json} />;
  }
}

function RelationEntry({ relation, related, onOpen }: {
  readonly relation: ParcelRelation;
  readonly related: Parcel | undefined;
  readonly onOpen: (id: string) => void;
}) {
  return (
    <li className="parcel-item" aria-label="Relation">
      <Authored>
        <dl className="facts">
          <Fact name="Relation" value={relation.kind} mono />
          {related !== undefined && <Fact name="Related parcel" value={related.title} />}
          <Fact name="Related id" value={shortId(relation.relatedParcelId)} mono />
          {relation.flowRunId !== '' && <Fact name="Caused by flow run" value={shortId(relation.flowRunId)} mono />}
        </dl>
      </Authored>
      {related === undefined
        ? <p className="entry-note">The parcel list does not hold the related parcel.</p>
        : (
          <div className="run-foot">
            <button type="button" className="button button-quiet" onClick={() => onOpen(related.id)}>Open related parcel</button>
          </div>
        )}
    </li>
  );
}

function ParcelFlowRun({ run, live, open, onToggle, acts }: {
  readonly run: FlowRun;
  readonly live: boolean;
  readonly open: boolean;
  readonly onToggle: () => void;
  readonly acts: FlowRunActs;
}) {
  return (
    <article className={`entry entry-run entry-run-${statusClass(run.status)}`} aria-label="Flow run">
      {live && <p className="live-mark">The parcel names this flow run as its live one.</p>}
      <Authored>
        <dl className="facts">
          <Fact name="Flow" value={run.flowName} mono />
          <Fact name="Status" value={run.status} mono />
          <Fact name="Current step" value={run.currentStep} mono />
          <Fact name="Started" value={when(run.startedAt) ?? run.startedAt} />
          <Fact name="Id" value={shortId(run.id)} mono />
        </dl>
      </Authored>

      <div className="run-foot">
        <button type="button" className="button button-quiet" aria-expanded={open} disabled={run.id === ''} onClick={onToggle}>
          {open ? 'Close flow run' : 'Open flow run'}
        </button>
      </div>

      {open && <FlowRunDetail key={run.id} run={run} acts={acts} />}
    </article>
  );
}
