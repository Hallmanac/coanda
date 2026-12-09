import { afterEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon } from '../test/fakeDaemon';
import { forgetSession, listParcelFlowRuns, listParcels, listTypes, openSession, pauseFlowRun, projectPath, resumeFlowRun, showProject, stopFlowRun } from './daemon';

const Guid = '0193a5b2-0000-7000-8000-00000000000F';

describe('a write to the daemon', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    forgetSession();
  });

  it('names a referrer policy that keeps the page\'s origin in a POST\'s Origin header', async () => {
    const daemon = fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      [`POST /flow-runs/${Guid}/pause`]: answer(200, {}),
      [`POST /flow-runs/${Guid}/resume`]: answer(200, {}),
      [`POST /flow-runs/${Guid}/stop`]: answer(200, {}),
    });

    expect(await openSession('the-code')).toBe('open');
    await pauseFlowRun({ project: 'coanda', flowRunId: Guid }, 'Hold on.');
    await resumeFlowRun({ project: 'coanda', flowRunId: Guid }, {});
    await stopFlowRun({ project: 'coanda', flowRunId: Guid }, 'Not needed any more.');

    expect(daemon.calls.map((call) => call.method)).toEqual(['POST', 'POST', 'POST', 'POST']);
    for (const call of daemon.calls) {
      expect(call.settings).toEqual({
        mode: 'same-origin',
        credentials: 'omit',
        cache: 'no-store',
        redirect: 'error',
        referrerPolicy: 'same-origin',
      });
    }
  });
});

describe('an act on a flow run', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it.each(['.', '..', '', '../attention', `${Guid}/..`, ` ${Guid}`, '0193a5b2000070008000000000000001'])(
    'is refused without a call to the daemon for the id %j, on pause, resume, and stop',
    async (flowRunId) => {
      const daemon = fakeDaemon({});

      const paused = await pauseFlowRun({ project: 'coanda', flowRunId }, 'Hold on.');
      const resumed = await resumeFlowRun({ project: 'coanda', flowRunId }, { note: 'Looked at it.' });
      const stopped = await stopFlowRun({ project: 'coanda', flowRunId }, 'Not needed any more.');

      expect(paused.kind).toBe('refused');
      expect(resumed.kind).toBe('refused');
      expect(stopped.kind).toBe('refused');
      expect(daemon.calls).toEqual([]);
    },
  );

  it('reaches its route when the id is a GUID', async () => {
    const daemon = fakeDaemon({
      [`POST /flow-runs/${Guid}/pause`]: answer(200, {}),
      [`POST /flow-runs/${Guid}/resume`]: answer(200, {}),
      [`POST /flow-runs/${Guid}/stop`]: answer(200, {}),
    });

    expect(await pauseFlowRun({ project: 'coanda', flowRunId: Guid }, 'Hold on.')).toEqual({ kind: 'ok', value: null });
    expect(await resumeFlowRun({ project: 'coanda', flowRunId: Guid }, {})).toEqual({ kind: 'ok', value: null });
    expect(await stopFlowRun({ project: 'coanda', flowRunId: Guid }, 'Not needed any more.')).toEqual({ kind: 'ok', value: null });
    expect(daemon.calls.map((call) => `${call.method} ${call.path}`)).toEqual([
      `POST /flow-runs/${Guid}/pause`,
      `POST /flow-runs/${Guid}/resume`,
      `POST /flow-runs/${Guid}/stop`,
    ]);
  });
});

describe('a project\'s path', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it.each([
    ['coanda', '/projects/coanda'],
    ['team a/50% web', '/projects/team%20a/50%25%20web'],
    ['a/b/c', '/projects/a/b/c'],
    ["it's (mine)!*", '/projects/it%27s%20%28mine%29%21%2A'],
    ['dots.in.name', '/projects/dots.in.name'],
    ['q?x#y', '/projects/q%3Fx%23y'],
  ])('is written for %j as the daemon writes it: %s', (name, path) => {
    expect(projectPath(name)).toBe(path);
  });

  it.each(['', '.', '..', '../status', 'a/../b', 'a//b', '/a', 'a/', 'a/.'])(
    'is refused for %j, and its read never reaches the daemon',
    async (name) => {
      const daemon = fakeDaemon({});

      expect(projectPath(name)).toBeNull();
      expect((await showProject(name, new AbortController().signal)).kind).toBe('refused');
      expect(daemon.calls).toEqual([]);
    },
  );
});

describe('a project\'s parcel reads', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('carry the project, and a parcel\'s flow runs its id, as query values that decode to exactly what was given', async () => {
    const daemon = fakeDaemon({});
    const signal = new AbortController().signal;

    await listTypes('team a/50% web&x=1', signal);
    await listParcels('team a/50% web&x=1', signal);
    await listParcelFlowRuns('team a/50% web&x=1', Guid, signal);

    expect(daemon.calls.map((call) => call.path)).toEqual([
      '/types?project=team%20a%2F50%25%20web%26x%3D1',
      '/parcels?project=team%20a%2F50%25%20web%26x%3D1',
      `/flow-runs?project=team%20a%2F50%25%20web%26x%3D1&parcel=${Guid}`,
    ]);
    for (const call of daemon.calls) {
      const query = new URLSearchParams(call.path.split('?')[1]);
      expect([...query.keys()]).toEqual(call.path.startsWith('/flow-runs') ? ['project', 'parcel'] : ['project']);
      expect(query.get('project')).toBe('team a/50% web&x=1');
    }
  });

  it.each(['', '..', `${Guid}&project=other`, '0193a5b2000070008000000000000001'])(
    'of a parcel\'s flow runs is refused without a call to the daemon for the parcel id %j',
    async (parcelId) => {
      const daemon = fakeDaemon({});

      const answered = await listParcelFlowRuns('coanda', parcelId, new AbortController().signal);

      expect(answered).toMatchObject({ kind: 'refused', status: 0 });
      expect(daemon.calls).toEqual([]);
    },
  );
});
