import { useCallback, useEffect, useState } from 'react';
import type { Opening } from '../api/daemon';
import { MarkIcon } from './icons';
import { NeedsYou } from './NeedsYou';

/** The sentence shown when the page holds no live session: no code in its address, or a session the daemon ended. */
export const NoSession = 'This page holds no live portal session, so run coa portal open again.';

/** The sentence shown when the daemon refuses the code, which gives the advice of the daemon's own refusal. */
export const CodeRefused = 'The daemon refused this address\'s code, so run coa portal close and then coa portal open.';

/** The sentence shown when the daemon does not answer the exchange at all. */
export const ExchangeUnanswered = 'The daemon did not answer, so check that it is running and then run coa portal open again.';

type Phase = 'opening' | 'open' | 'refused' | 'unanswered' | 'ended';

/**
 * The page: the needs-you screen once the code has been traded for a session, or one sentence saying what the owner
 * runs next. The exchange is started before the page is drawn (see boot.tsx), so drawing the page never starts one.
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

  const end = useCallback(() => setPhase('ended'), []);

  return (
    <div className="page">
      <header className="bar">
        <MarkIcon className="bar-mark" />
        <span className="bar-name">Coanda</span>
        <span className="bar-place">Portal</span>
      </header>
      {phase === 'open'
        ? <NeedsYou onEnded={end} />
        : <Sentence phase={phase} />}
    </div>
  );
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
