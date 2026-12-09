import { vi } from 'vitest';

/** One call the page made, with the address's fragment as it stood when the call was made. */
export type Call = {
  readonly method: string;
  readonly path: string;
  readonly headers: Readonly<Record<string, string>>;
  readonly body: unknown;
  readonly fragment: string;
  /** The request settings the page passed to fetch beside its method, headers, and body. */
  readonly settings: {
    readonly mode: RequestMode | undefined;
    readonly credentials: RequestCredentials | undefined;
    readonly cache: RequestCache | undefined;
    readonly redirect: RequestRedirect | undefined;
    readonly referrerPolicy: ReferrerPolicy | undefined;
  };
};

/** The status and JSON body a route answers. */
export type Reply = { readonly status: number; readonly body: unknown };

/** Routes keyed by method and path, such as 'GET /attention'; a test may change one between polls. */
export type Routes = Record<string, (call: Call) => Reply>;

/**
 * Stands in for the daemon by replacing the page's fetch with a function that answers from the routes and records
 * every call. A path no route names answers 404.
 */
export function fakeDaemon(routes: Routes): { readonly calls: Call[] } {
  const calls: Call[] = [];
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit = {}) => {
    const call: Call = {
      method: init.method ?? 'GET',
      path,
      headers: { ...(init.headers as Record<string, string> | undefined) },
      body: typeof init.body === 'string' ? JSON.parse(init.body) as unknown : undefined,
      fragment: window.location.hash,
      settings: {
        mode: init.mode,
        credentials: init.credentials,
        cache: init.cache,
        redirect: init.redirect,
        referrerPolicy: init.referrerPolicy,
      },
    };
    calls.push(call);
    const route = routes[`${call.method} ${path}`];
    const reply = route === undefined
      ? { status: 404, body: { error: 'No route answers this call.' } }
      : route(call);
    return {
      ok: reply.status >= 200 && reply.status < 300,
      status: reply.status,
      json: async () => reply.body,
    } as unknown as Response;
  }));
  return { calls };
}

/** A route answering with a status and a body. */
export const answer = (status: number, body: unknown) => (): Reply => ({ status, body });

/** The exchange answering with a session. */
export const SessionGranted = answer(200, { session: 'session-value', expiresAt: '2026-12-08T12:00:00Z' });

/** A paused flow run as GET /attention carries it. */
export function pausedView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    project: 'coanda',
    flowRunId: '0193a5b2-0000-7000-8000-000000000001',
    parcelId: '0193a5b2-0000-7000-8000-0000000000aa',
    parcelTitle: 'Tidy the release notes',
    flowName: 'build',
    step: 'review',
    reason: 'The reviewer asked a question.',
    lever: 'Resume with an answer, or stop the flow run.',
    pausedAt: '2026-12-08T09:30:00+00:00',
    ...overrides,
  };
}

/** A held parcel as GET /attention/held carries it. */
export function heldParcelView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    kind: 'parcel',
    project: 'coanda',
    parcelId: '0193a5b2-0000-7000-8000-0000000000bb',
    parcelTitle: 'Ship the portal',
    parcel: {
      stage: 'ready',
      flow: 'build',
      notReleasing: [],
      stillOpen: [],
      reason: 'A blocker closed without releasing it.',
      lever: 'Start the build flow by hand, or close the parcel.',
      heldAt: '2026-12-08T08:00:00+00:00',
    },
    ...overrides,
  };
}

/** A held follow as GET /attention/held carries it. */
export function heldFollowView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    kind: 'follow',
    project: 'coanda',
    parcelId: '0193a5b2-0000-7000-8000-0000000000cc',
    parcelTitle: 'Write the changelog',
    follow: {
      flow: 'courier',
      followedFlowRunId: '0193a5b2-0000-7000-8000-000000000002',
      failure: 'The flow is not published.',
      failedAt: '2026-12-08T07:00:00+00:00',
      retry: 'Publish the flow; the follow is tried again at the next start.',
    },
    ...overrides,
  };
}

/** The daemon as GET /status carries it. */
export function statusView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    pid: 4242,
    port: 7310,
    startedAt: '2026-12-08T06:15:00+00:00',
    version: '0.7.3',
    home: '/Users/owner/.coanda',
    database: '/Users/owner/.coanda/coanda.db',
    ...overrides,
  };
}

/** The node as GET /node carries it. */
export function nodeView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    nodeId: '0193a5b2-0000-7000-8000-00000000a0de',
    publicKey: 'MCowBQYDK2VwAyEAkey',
    fingerprint: 'SHA256:5f3a9c0e7b21',
    ...overrides,
  };
}

/** A project as GET /projects and GET /projects/{name} carry it. */
export function projectView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    name: 'coanda',
    repos: [{ name: 'coanda', remote: 'git@github.com:example/coanda.git' }],
    registeredBy: 'owner',
    registeredAt: '2026-11-01T10:00:00+00:00',
    profile: 'work',
    modules: ['software', 'record'],
    ...overrides,
  };
}

/** One step visit as a flow run in GET /flow-runs carries it. */
export function stepView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    step: 'build',
    kind: 'agent-step',
    performer: 'build-agent',
    startedAt: '2026-12-08T09:00:00+00:00',
    agentHash: 'abc123',
    model: null,
    answer: null,
    measurement: null,
    result: null,
    recordedAt: null,
    resumeAnswer: null,
    promptHash: null,
    transcriptHash: null,
    ...overrides,
  };
}

/** A flow run as GET /flow-runs carries it. */
export function flowRunView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: '0193a5b2-0000-7000-8000-000000000001',
    project: 'coanda',
    parcelId: '0193a5b2-0000-7000-8000-0000deadbeef',
    flowName: 'build',
    flowVersion: 3,
    flowHash: '982097cda73c4652',
    status: 'running',
    currentStep: 'build',
    spawns: 1,
    startedBy: 'owner',
    startedAt: '2026-12-08T09:00:00+00:00',
    updatedAt: '2026-12-08T09:05:00+00:00',
    steps: [stepView()],
    pauseReason: null,
    lever: null,
    outcome: null,
    stopReason: null,
    parentFlowRunId: null,
    rootFlowRunId: '0193a5b2-0000-7000-8000-000000000001',
    depth: 0,
    cost: 0.42,
    pauseUsage: null,
    working: true,
    workPath: '/Users/owner/.coanda/work/coanda/0193a5b2',
    ...overrides,
  };
}

/** A parcel type as GET /types carries it. */
export function typeView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    name: 'task',
    hash: 'a1b2c3d4e5f60718',
    stages: ['backlog', 'ready', 'done'],
    resolutions: ['completed', 'dropped'],
    ...overrides,
  };
}

/** A parcel as GET /parcels carries it. */
export function parcelView(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: '0193a5b2-0000-7000-8000-0000000000aa',
    project: 'coanda',
    type: 'task',
    typeHash: 'a1b2c3d4e5f60718',
    stage: 'backlog',
    title: 'Tidy the release notes',
    createdBy: 'owner',
    createdAt: '2026-12-07T09:00:00+00:00',
    updatedAt: '2026-12-08T09:00:00+00:00',
    resolution: null,
    closeReason: null,
    liveFlowRunId: null,
    fields: [],
    relations: [],
    origin: null,
    ...overrides,
  };
}
