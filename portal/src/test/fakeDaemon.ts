import { vi } from 'vitest';

/** One call the page made, with the address's fragment as it stood when the call was made. */
export type Call = {
  readonly method: string;
  readonly path: string;
  readonly headers: Readonly<Record<string, string>>;
  readonly body: unknown;
  readonly fragment: string;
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
