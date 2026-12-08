import type { HeldEntry as Held } from '../api/views';
import { Authored, Fact } from './Authored';
import { HeldIcon } from './icons';
import { when } from './time';

/**
 * A held parcel or a held follow, shown and never acted on: neither is a flow run, so resume and stop do not apply,
 * and the acts that release one are not open to the portal. Its lever or retry sentence says what a person does.
 */
export function HeldEntry({ entry }: { readonly entry: Held }) {
  const since = when(entry.since) ?? entry.since;
  return (
    <article className="entry entry-held" aria-label={Heading[entry.kind]}>
      <header className="entry-head">
        <HeldIcon className="entry-mark" />
        <h3>{Heading[entry.kind]}</h3>
      </header>

      <Authored>
        <dl className="facts">
          {entry.kind === 'other' && <Fact name="Kind" value={entry.kindName} mono />}
          <Fact name="Project" value={entry.project} mono />
          <Fact name="Parcel" value={entry.parcelTitle} />
          {entry.kind === 'parcel' && <Fact name="Stage" value={entry.stage} mono />}
          {entry.kind !== 'other' && <Fact name="Flow" value={entry.flow} mono />}
          {entry.kind === 'parcel' && <Fact name="Reason" value={entry.why} />}
          {entry.kind === 'parcel' && <Fact name="Lever" value={entry.next} />}
          {entry.kind === 'parcel' && <Fact name="Held" value={since} />}
          {entry.kind === 'follow' && <Fact name="Failure" value={entry.why} />}
          {entry.kind === 'follow' && <Fact name="Retry" value={entry.next} />}
          {entry.kind === 'follow' && <Fact name="Failed" value={since} />}
        </dl>
      </Authored>

      <p className="entry-note">The portal offers no act on a held entry. The sentence above says what a person does next.</p>
    </article>
  );
}

const Heading: Readonly<Record<Held['kind'], string>> = {
  parcel: 'Held parcel',
  follow: 'Held follow',
  other: 'Held entry of a kind this page does not know',
};
