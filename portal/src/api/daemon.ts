// The one module of the package that calls fetch; the lint script fails if any other module does. It exports one
// function for each daemon route the page calls and no general request function, so the routes the page reaches are
// exactly the ones named here: the code exchange, GET /attention, GET /attention/held, GET /status, GET /node,
// GET /projects, GET /projects/{name}, GET /flow-runs, and a flow run's pause, resume, and stop. The portal session is
// held in this module's memory only, never in a cookie or in web storage, and travels in the header the daemon reads
// it from.

import {
  readError,
  readFlowRuns,
  readHeld,
  readNode,
  readPaused,
  readProject,
  readProjects,
  readStatus,
  type DaemonStatus,
  type FlowRun,
  type HeldEntry,
  type NodeIdentity,
  type PausedFlowRun,
  type Project,
} from './views';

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

/** The answer to a read of a project whose name could not be written as a path under /projects/, given without calling the daemon. */
const NotAProjectPath: Answer<never> = {
  kind: 'refused',
  status: 0,
  message: 'This page reads a project only when no part of its name between slashes is empty, a dot, or two dots, so it did not send the read to the daemon.',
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

/** The daemon's version and start time. */
export async function showStatus(signal: AbortSignal): Promise<Answer<DaemonStatus>> {
  return read(await call('GET', '/status', undefined, signal), readStatus);
}

/** The node's id and key fingerprint. */
export async function showNode(signal: AbortSignal): Promise<Answer<NodeIdentity>> {
  return read(await call('GET', '/node', undefined, signal), readNode);
}

/** Every project registered on the node. */
export async function listProjects(signal: AbortSignal): Promise<Answer<Project[]>> {
  return read(await call('GET', '/projects', undefined, signal), readProjects);
}

/** One project, by its name. */
export async function showProject(name: string, signal: AbortSignal): Promise<Answer<Project>> {
  const path = projectPath(name);
  return path === null
    ? NotAProjectPath
    : read(await call('GET', path, undefined, signal), readProject);
}

/** Every flow run of a project, in the order the daemon answers them. */
export async function listFlowRuns(project: string, signal: AbortSignal): Promise<Answer<FlowRun[]>> {
  return read(await call('GET', `/flow-runs?project=${escapeData(project)}`, undefined, signal), readFlowRuns);
}

/**
 * The path GET /projects/{name} is read at, written as the daemon's ProjectEndpoints.PathOf writes it: each part of the
 * name between slashes percent-encoded and the slashes kept, because the daemon's routing never decodes an escaped
 * slash. A URL resolver reads an empty, '.', or '..' part as a step to another folder, which could name another route,
 * so a name with one is given no path.
 */
export function projectPath(name: string): string | null {
  const segments = name.split('/');
  return segments.some((segment) => segment === '' || segment === '.' || segment === '..')
    ? null
    : `/projects/${segments.map(escapeData).join('/')}`;
}

/** A value percent-encoded as .NET's Uri.EscapeDataString writes it, which leaves only letters, digits, and '-._~' as they are. */
function escapeData(value: string): string {
  return encodeURIComponent(value).replace(/[!'()*]/gu, (mark) => `%${mark.charCodeAt(0).toString(16).toUpperCase()}`);
}

/** Pauses a running flow run with the reason given. */
export async function pauseFlowRun(
  flowRun: { readonly project: string; readonly flowRunId: string },
  reason: string,
  signal?: AbortSignal,
): Promise<Answer<null>> {
  if (!FlowRunId.test(flowRun.flowRunId)) {
    return NotAFlowRunId;
  }

  return done(await call(
    'POST',
    `/flow-runs/${encodeURIComponent(flowRun.flowRunId)}/pause`,
    { project: flowRun.project, reason },
    signal));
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

/** Stops a running or paused flow run with the reason given. */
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
