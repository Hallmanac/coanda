// The daemon's answers as this page reads them. The shapes follow AttentionView and HeldView in
// src/Coanda.Daemon/Api/Endpoints/AttentionContracts.cs, serialized with camel-cased member names. Every member is
// read defensively: a string member that is missing or not a string reads as empty, so nothing but a string ever
// reaches the page's text.

/** A paused flow run, as GET /attention answers it. */
export type PausedFlowRun = {
  readonly project: string;
  readonly flowRunId: string;
  readonly parcelId: string;
  readonly parcelTitle: string;
  readonly flowName: string;
  readonly step: string;
  readonly reason: string;
  readonly lever: string;
  readonly pausedAt: string;
};

/** The kinds of held entry the page knows; any other kind is shown as the daemon names it. */
export type HeldKind = 'parcel' | 'follow' | 'other';

/**
 * An entry GET /attention/held answers, flattened: a held parcel's reason and lever, or a held follow's failure and
 * retry sentence, in the same two members, with the kind saying which.
 */
export type HeldEntry = {
  readonly kind: HeldKind;
  readonly kindName: string;
  readonly project: string;
  readonly parcelId: string;
  readonly parcelTitle: string;
  readonly flow: string;
  readonly stage: string;
  readonly why: string;
  readonly next: string;
  readonly since: string;
};

type Members = Readonly<Record<string, unknown>>;

const members = (value: unknown): Members =>
  typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Members)
    : {};

const text = (value: unknown): string =>
  typeof value === 'string'
    ? value
    : '';

/** The paused flow runs in an answer, or null when the answer is not a list. */
export function readPaused(answer: unknown): PausedFlowRun[] | null {
  if (!Array.isArray(answer)) {
    return null;
  }

  return answer.map((item: unknown) => {
    const entry = members(item);
    return {
      project: text(entry['project']),
      flowRunId: text(entry['flowRunId']),
      parcelId: text(entry['parcelId']),
      parcelTitle: text(entry['parcelTitle']),
      flowName: text(entry['flowName']),
      step: text(entry['step']),
      reason: text(entry['reason']),
      lever: text(entry['lever']),
      pausedAt: text(entry['pausedAt']),
    };
  });
}

/** The held entries in an answer, or null when the answer is not a list. */
export function readHeld(answer: unknown): HeldEntry[] | null {
  if (!Array.isArray(answer)) {
    return null;
  }

  return answer.map((item: unknown) => {
    const entry = members(item);
    const kindName = text(entry['kind']);
    const parcel = members(entry['parcel']);
    const follow = members(entry['follow']);
    const common = {
      kindName,
      project: text(entry['project']),
      parcelId: text(entry['parcelId']),
      parcelTitle: text(entry['parcelTitle']),
    };

    switch (kindName) {
      case 'parcel':
        return {
          ...common,
          kind: 'parcel',
          flow: text(parcel['flow']),
          stage: text(parcel['stage']),
          why: text(parcel['reason']),
          next: text(parcel['lever']),
          since: text(parcel['heldAt']),
        };
      case 'follow':
        return {
          ...common,
          kind: 'follow',
          flow: text(follow['flow']),
          stage: '',
          why: text(follow['failure']),
          next: text(follow['retry']),
          since: text(follow['failedAt']),
        };
      default:
        return { ...common, kind: 'other', flow: '', stage: '', why: '', next: '', since: '' };
    }
  });
}

/** The error message a refusal carries in its body, or null when it carries none. */
export function readError(answer: unknown): string | null {
  const message = text(members(answer)['error']);
  return message === ''
    ? null
    : message;
}
