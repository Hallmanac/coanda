import { useCallback, useMemo, useState } from 'react';
import { listParcels, listTypes } from '../api/daemon';
import type { Parcel, ParcelType } from '../api/views';
import { Authored, Fact } from './Authored';
import { layOut, type TypeColumns } from './board';
import { shortId, sameId } from './flowRuns';
import { ParcelDetail } from './ParcelDetail';
import { ProblemNotice, firstProblem, type Problem } from './Problem';
import { usePolling, type PollNext } from './usePolling';

/**
 * One project's parcels screen: for each type GET /types answers, one column per stage it lists, holding the parcels
 * GET /parcels answers at that stage, and apart from the columns every parcel that fits none of them. Selecting a parcel
 * opens its view, drawn from the same list answer, so each refresh redraws it too. The screen offers no act on a parcel.
 */
export function ParcelsScreen({ name, onEnded, onBack }: { readonly name: string; readonly onEnded: () => void; readonly onBack: () => void }) {
  const [types, setTypes] = useState<readonly ParcelType[] | null>(null);
  const [parcels, setParcels] = useState<readonly Parcel[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [opened, setOpened] = useState<string | null>(null);

  const poll = useCallback(async (signal: AbortSignal): Promise<PollNext> => {
    const [typesAnswer, parcelsAnswer] = await Promise.all([listTypes(name, signal), listParcels(name, signal)]);
    if (signal.aborted) {
      return 'again';
    }

    if (typesAnswer.kind === 'unauthorized' || parcelsAnswer.kind === 'unauthorized') {
      onEnded();
      return 'stop';
    }

    if (typesAnswer.kind === 'ok') {
      setTypes(typesAnswer.value);
    }

    if (parcelsAnswer.kind === 'ok') {
      setParcels(parcelsAnswer.value);
    }

    setProblem(firstProblem([typesAnswer, parcelsAnswer]));
    return 'again';
  }, [name, onEnded]);

  usePolling(poll);

  const board = useMemo(
    () => types === null || parcels === null
      ? null
      : layOut(types, parcels),
    [types, parcels]);
  const open = useCallback((id: string) => setOpened(id), []);
  const shown = opened === null
    ? undefined
    : parcels?.find((parcel) => sameId(parcel.id, opened));

  return (
    <main className="screen screen-wide">
      <div className="screen-back">
        <button type="button" className="button button-quiet" onClick={onBack}>Back to the project</button>
        {opened !== null && <button type="button" className="button button-quiet" onClick={() => setOpened(null)}>Back to the parcels</button>}
      </div>

      <header className="screen-head">
        <h1>Parcels</h1>
        <p className="screen-lede">
          Every parcel of the project, laid out by the stages of its type. A parcel opens to its fields, relations, and flow
          runs. The parcels refresh every five seconds while this tab is visible.
        </p>
      </header>

      {problem !== null && <ProblemNotice problem={problem} />}

      <section className="group" aria-label="Project heading">
        <Authored>
          <dl className="facts">
            <Fact name="Project" value={name} mono />
          </dl>
        </Authored>
      </section>

      {opened !== null
        ? shown === undefined
          ? <p className="empty group">The parcel list no longer holds this parcel.</p>
          : <ParcelDetail key={shown.id} project={name} parcel={shown} parcels={parcels ?? []} onOpen={open} onEnded={onEnded} />
        : board === null
          ? <p className="empty group">Reading the types and the parcels.</p>
          : (
            <>
              {parcels?.length === 0 && <p className="empty group">This project holds no parcel.</p>}
              {board.types.map((placed, index) => <TypeBoard key={`${index}-${placed.type.name}`} placed={placed} onOpen={open} />)}
              {board.apart.length > 0 && <ApartGroup parcels={board.apart} onOpen={open} />}
            </>
          )}
    </main>
  );
}

function TypeBoard({ placed, onOpen }: { readonly placed: TypeColumns; readonly onOpen: (id: string) => void }) {
  return (
    <section className="group type-board" aria-label="Type">
      <Authored>
        <dl className="facts">
          <Fact name="Type" value={placed.type.name} mono />
        </dl>
      </Authored>
      {placed.columns.length === 0
        ? <p className="empty">The type lists no stage.</p>
        : (
          <div className="board">
            {placed.columns.map((column, index) => (
              <section key={`${index}-${column.stage}`} className="stage-column" aria-label="Stage">
                <Authored>
                  <dl className="facts">
                    <Fact name="Stage" value={column.stage} mono />
                  </dl>
                </Authored>
                <p className="stage-count">{countOf(column.parcels.length)}</p>
                <div className="stage-parcels">
                  {column.parcels.map((parcel, at) => <ParcelCard key={parcel.id === '' ? `at-${at}` : parcel.id} parcel={parcel} onOpen={onOpen} />)}
                </div>
              </section>
            ))}
          </div>
        )}
    </section>
  );
}

/** How many parcels a column holds, in the page's own words. */
function countOf(parcels: number): string {
  switch (parcels) {
    case 0:
      return 'No parcel';
    case 1:
      return 'One parcel';
    default:
      return `${parcels} parcels`;
  }
}

function ApartGroup({ parcels, onOpen }: { readonly parcels: readonly Parcel[]; readonly onOpen: (id: string) => void }) {
  return (
    <section className="group apart" aria-label="Not matching the project's current types">
      <h2>
        Not matching the project's current types
        <span className="count">{parcels.length}</span>
      </h2>
      <p className="empty">
        These parcels name a type the project does not resolve now, or a stage their type does not list. A parcel keeps the
        type version it was created under until it is migrated, and a type whose module is off is not listed.
      </p>
      <div className="entries">
        {parcels.map((parcel, at) => <ParcelCard key={parcel.id === '' ? `at-${at}` : parcel.id} parcel={parcel} onOpen={onOpen} placed={false} />)}
      </div>
    </section>
  );
}

function ParcelCard({ parcel, onOpen, placed = true }: { readonly parcel: Parcel; readonly onOpen: (id: string) => void; readonly placed?: boolean }) {
  return (
    <article className="entry parcel-card" aria-label="Parcel">
      <Authored>
        <dl className="facts">
          {!placed && <Fact name="Type" value={parcel.type} mono />}
          {!placed && <Fact name="Stage" value={parcel.stage} mono />}
          <Fact name="Title" value={parcel.title} />
          <Fact name="Id" value={shortId(parcel.id)} mono />
          {parcel.resolution !== '' && <Fact name="Resolution" value={parcel.resolution} mono />}
        </dl>
      </Authored>
      <div className="run-foot">
        <button type="button" className="button button-quiet" disabled={parcel.id === ''} onClick={() => onOpen(parcel.id)}>Open parcel</button>
      </div>
    </article>
  );
}
