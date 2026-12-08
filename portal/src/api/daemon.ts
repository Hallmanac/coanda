// The one module of the package that calls fetch; the lint script fails if any other module does. It exports one
// function for each daemon route the page calls and no general request function, so the routes the page reaches are
// exactly the ones named here: the code exchange, GET /attention, GET /attention/held, and a flow run's resume and
// stop. The portal session is held in this module's memory only, never in a cookie or in web storage, and travels in
// the header the daemon reads it from.

import { readError, readHeld, readPaused, type HeldEntry, type PausedFlowRun } from './views';

/** The header the daemon reads a token or a portal session from (DaemonHost.TokenHeader). */
const TokenHeader = 'X-Coanda-Token';

/** How a call to the daemon came out. */
export type Answer<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'refused'; readonly status: number; readonly message: string }
  | { readonly kind: 'unreachable' };

/**
 * The shape of a flow run id: hexadecimal digits in groups of 8, 4, 4, 4, and 12 separated by hyphens. An act's path
 * carries the id as a path segment, and encodeURIComponent leaves '.' and '..' as they are, which a URL resolver reads
 * as this folder and the one above it; an id of this shape can name no other route.
 */
const FlowRunId = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu;

/** The answer to an act on an id that is not a flow run id, given without calling the daemon. */
const NotAFlowRunId: Answer<null> = {
  kind: 'refused',
  status: 0,
  message: 'This page acts only on a flow run id written as a GUID, so it did not send the act to the daemon.',
};

/** How the code exchange came out. */
export type Opening = 'open' | 'refused' | 'unreachable';

let session: string | null = null;

/**
 * Trades the one-time code for a portal session at the daemon's exchange route and keeps the session in memory.
 * Any answer but a session is a refusal: the daemon gives every refusal the same answer.
 */
export async function openSession(code: string, signal?: AbortSignal): Promise<Opening> {
  const answer = await call('POST', '/portal-sessions', { code }, signal);
  if (answer.kind === 'unreachable') {
    return 'unreachable';
  }

  const granted = answer.kind === 'ok'
    ? readSession(answer.value)
    : null;
  if (granted === null) {
    return 'refused';
  }

  session = granted;
  return 'open';
}

/** Every paused flow run the attention query answers, across every project. */
export async function listPaused(signal: AbortSignal): Promise<Answer<PausedFlowRun[]>> {
  return read(await call('GET', '/attention', undefined, signal), readPaused);
}

/** Every held parcel and held follow the held attention query answers, across every project. */
export async function listHeld(signal: AbortSignal): Promise<Answer<HeldEntry[]>> {
  return read(await call('GET', '/attention/held', undefined, signal), readHeld);
}

/** Resumes a paused flow run, sending the note and the answer only when each is given. */
export async function resumeFlowRun(
  flowRun: { readonly project: string; readonly flowRunId: string },
  given: { readonly note?: string; readonly answer?: string },
  signal?: AbortSignal,
): Promise<Answer<null>> {
  if (!FlowRunId.test(flowRun.flowRunId)) {
    return NotAFlowRunId;
  }

  const body: Record<string, string> = { project: flowRun.project };
  if (given.note !== undefined) {
    body['note'] = given.note;
  }

  if (given.answer !== undefined) {
    body['answer'] = given.answer;
  }

  return done(await call('POST', `/flow-runs/${encodeURIComponent(flowRun.flowRunId)}/resume`, body, signal));
}

/** Stops a paused flow run with the reason given. */
export async function stopFlowRun(
  flowRun: { readonly project: string; readonly flowRunId: string },
  reason: string,
  signal?: AbortSignal,
): Promise<Answer<null>> {
  if (!FlowRunId.test(flowRun.flowRunId)) {
    return NotAFlowRunId;
  }

  return done(await call(
    'POST',
    `/flow-runs/${encodeURIComponent(flowRun.flowRunId)}/stop`,
    { project: flowRun.project, reason },
    signal));
}

/** Drops the session this page holds; tests start each case from a page with none. */
export function forgetSession(): void {
  session = null;
}

async function call(method: 'GET' | 'POST', path: string, body: object | undefined, signal: AbortSignal | undefined): Promise<Answer<unknown>> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (session !== null) {
    headers[TokenHeader] = session;
  }

  const init: RequestInit = {
    method,
    headers,
    credentials: 'omit',
    cache: 'no-store',
    redirect: 'error',
    referrerPolicy: 'no-referrer',
    mode: 'same-origin',
  };
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }

  if (signal !== undefined) {
    init.signal = signal;
  }

  let response: Response;
  try {
    response = await fetch(path, init);
  } catch (failure) {
    if (signal?.aborted === true) {
      throw failure;
    }

    return { kind: 'unreachable' };
  }

  const answer = await response.json().catch(() => null) as unknown;
  if (response.ok) {
    return { kind: 'ok', value: answer };
  }

  return response.status === 401
    ? { kind: 'unauthorized' }
    : { kind: 'refused', status: response.status, message: readError(answer) ?? `The daemon refused the call with status ${response.status}.` };
}

function read<T>(answer: Answer<unknown>, reader: (value: unknown) => T | null): Answer<T> {
  if (answer.kind !== 'ok') {
    return answer;
  }

  const value = reader(answer.value);
  return value === null
    ? { kind: 'refused', status: 200, message: 'The daemon answered in a shape this page does not read.' }
    : { kind: 'ok', value };
}

function done(answer: Answer<unknown>): Answer<null> {
  return answer.kind === 'ok'
    ? { kind: 'ok', value: null }
    : answer;
}

function readSession(value: unknown): string | null {
  const granted = typeof value === 'object' && value !== null
    ? (value as Readonly<Record<string, unknown>>)['session']
    : undefined;
  return typeof granted === 'string' && granted !== ''
    ? granted
    : null;
}
