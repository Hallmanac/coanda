import { useId, type ReactNode } from 'react';
import { plain } from '../plain';
import { QuoteIcon } from './icons';

/** The label every region of text from a daemon answer carries. */
export const AuthoredLabel = 'Written by someone else and shown as plain text';

/**
 * A visibly bounded region holding text another author wrote, labelled as such, so a sentence inside it cannot pass for
 * the portal's own wording. No act button is ever placed inside one.
 */
export function Authored({ children }: { readonly children: ReactNode }) {
  const label = useId();
  return (
    <div className="authored" role="group" aria-labelledby={label} data-authored="">
      <p className="authored-label" id={label}>
        <QuoteIcon />
        <span>{AuthoredLabel}</span>
      </p>
      <div className="authored-body">{children}</div>
    </div>
  );
}

/** One named value inside an authored region, drawn as plain text, with the page's own words for an empty one. */
export function Fact({ name, value, mono = false, missing = 'none given' }: {
  readonly name: string;
  readonly value: string;
  readonly mono?: boolean;
  readonly missing?: string;
}) {
  return (
    <div className="fact">
      <dt>{name}</dt>
      <dd className={mono ? 'mono' : undefined}>
        {value === ''
          ? <span className="missing">{missing}</span>
          : plain(value)}
      </dd>
    </div>
  );
}

/** A sentence from a daemon answer, such as a refusal's message, in an authored region of its own. */
export function AuthoredMessage({ message }: { readonly message: string }) {
  return (
    <Authored>
      <p className="authored-message">{plain(message)}</p>
    </Authored>
  );
}

/** One named list of values inside an authored region, each drawn as plain text on a line of its own. */
export function FactList({ name, values, mono = false }: { readonly name: string; readonly values: readonly string[]; readonly mono?: boolean }) {
  return (
    <div className="fact">
      <dt>{name}</dt>
      <dd className={mono ? 'mono' : undefined}>
        {values.length === 0
          ? <span className="missing">none given</span>
          : (
            <ul className="fact-list">
              {values.map((value, index) => <li key={index}>{value === '' ? <span className="missing">none given</span> : plain(value)}</li>)}
            </ul>
          )}
      </dd>
    </div>
  );
}

/** A JSON document inside an authored region, shown as its JSON text and never read for its meaning. */
export function DocumentFact({ name, json }: { readonly name: string; readonly json: string }) {
  return (
    <div className="fact">
      <dt>{name}</dt>
      <dd>
        <pre className="document">{plain(json)}</pre>
      </dd>
    </div>
  );
}
