import { useCallback, useEffect, useState } from 'react';
import type { Opening } from '../api/daemon';
import { FleetHome } from './FleetHome';
import { MarkIcon } from './icons';
import { NeedsYou } from './NeedsYou';
import { ParcelsScreen } from './ParcelsScreen';
import { ProjectScreen } from './ProjectScreen';

/** The sentence shown when the page holds no live session: no code in its address, or a session the daemon ended. */
export const NoSession = 'This page holds no live portal session, so run coa portal open again.';

/** The sentence shown when the daemon refuses the code, which gives the advice of the daemon's own refusal. */
export const CodeRefused = 'The daemon refused this address\'s code, so run coa portal close and then coa portal open.';

/** The sentence shown when the daemon does not answer the exchange at all. */
export const ExchangeUnanswered = 'The daemon did not answer, so check that it is running and then run coa portal open again.';

type Phase = 'opening' | 'open' | 'refused' | 'unanswered' | 'ended';

/** The screen an open page shows: the fleet home it lands on, one project's screen or parcels screen, or the needs-you screen. */
type Place =
  | { readonly kind: 'fleet' }
  | { readonly kind: 'project'; readonly name: string }
  | { readonly kind: 'parcels'; readonly name: string }
  | { readonly kind: 'needs-you' };

/**
 * The page: once the code has been traded for a session, the fleet home and the screens reached from it, or one
 * sentence saying what the owner runs next. The exchange is started before the page is drawn (see boot.tsx), so
 * drawing the page never starts one.
 */
export function App({ opening }: { readonly opening: Promise<Opening> | null }) {
  const [phase, setPhase] = useState<Phase>(opening === null ? 'ended' : 'opening');

  useEffect(() => {
    if (opening === null) {
      return undefined;
    }

    let current = true;
    void opening.then((opened) => {
      if (current) {
        setPhase(PhaseOf[opened]);
      }
    });
    return () => {
      current = false;
    };
  }, [opening]);

  const [place, setPlace] = useState<Place>({ kind: 'fleet' });
  const end = useCallback(() => setPhase('ended'), []);
  const openProject = useCallback((name: string) => setPlace({ kind: 'project', name }), []);
  const openParcels = useCallback((name: string) => setPlace({ kind: 'parcels', name }), []);
  const toFleet = useCallback(() => setPlace({ kind: 'fleet' }), []);

  return (
    <div className="page">
      <header className="bar">
        <MarkIcon className="bar-mark" />
        <span className="bar-name">Coanda</span>
        <span className="bar-place">Portal</span>
        {phase === 'open' && (
          <nav className="bar-nav" aria-label="Screens">
            <button type="button" className="tab" aria-current={place.kind === 'needs-you' ? undefined : 'page'} onClick={toFleet}>Fleet</button>
            <button type="button" className="tab" aria-current={place.kind === 'needs-you' ? 'page' : undefined} onClick={() => setPlace({ kind: 'needs-you' })}>Needs you</button>
          </nav>
        )}
      </header>
      {phase === 'open'
        ? <Screen place={place} onEnded={end} onOpen={openProject} onParcels={openParcels} onBack={toFleet} />
        : <Sentence phase={phase} />}
    </div>
  );
}

function Screen({ place, onEnded, onOpen, onParcels, onBack }: {
  readonly place: Place;
  readonly onEnded: () => void;
  readonly onOpen: (name: string) => void;
  readonly onParcels: (name: string) => void;
  readonly onBack: () => void;
}) {
  switch (place.kind) {
    case 'fleet':
      return <FleetHome onEnded={onEnded} onOpen={onOpen} />;
    case 'project':
      return <ProjectScreen key={place.name} name={place.name} onEnded={onEnded} onBack={onBack} onParcels={() => onParcels(place.name)} />;
    case 'parcels':
      return <ParcelsScreen key={place.name} name={place.name} onEnded={onEnded} onBack={() => onOpen(place.name)} />;
    case 'needs-you':
      return <NeedsYou onEnded={onEnded} />;
  }
}

const PhaseOf: Readonly<Record<Opening, Phase>> = {
  open: 'open',
  refused: 'refused',
  unreachable: 'unanswered',
};

function Sentence({ phase }: { readonly phase: Exclude<Phase, 'open'> }) {
  switch (phase) {
    case 'opening':
      return <main className="screen"><p className="sentence" role="status">Opening the portal.</p></main>;
    case 'refused':
      return <main className="screen"><p className="sentence" role="alert">{CodeRefused}</p></main>;
    case 'unanswered':
      return <main className="screen"><p className="sentence" role="alert">{ExchangeUnanswered}</p></main>;
    case 'ended':
      return <main className="screen"><p className="sentence" role="alert">{NoSession}</p></main>;
  }
}
