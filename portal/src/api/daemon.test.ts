import { afterEach, describe, expect, it, vi } from 'vitest';
import { answer, fakeDaemon } from '../test/fakeDaemon';
import { resumeFlowRun, stopFlowRun } from './daemon';

const Guid = '0193a5b2-0000-7000-8000-00000000000F';

describe('an act on a flow run', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it.each(['.', '..', '', '../attention', `${Guid}/..`, ` ${Guid}`, '0193a5b2000070008000000000000001'])(
    'is refused without a call to the daemon for the id %j, on resume and on stop',
    async (flowRunId) => {
      const daemon = fakeDaemon({});

      const resumed = await resumeFlowRun({ project: 'coanda', flowRunId }, { note: 'Looked at it.' });
      const stopped = await stopFlowRun({ project: 'coanda', flowRunId }, 'Not needed any more.');

      expect(resumed.kind).toBe('refused');
      expect(stopped.kind).toBe('refused');
      expect(daemon.calls).toEqual([]);
    },
  );

  it('reaches its route when the id is a GUID', async () => {
    const daemon = fakeDaemon({
      [`POST /flow-runs/${Guid}/resume`]: answer(200, {}),
      [`POST /flow-runs/${Guid}/stop`]: answer(200, {}),
    });

    expect(await resumeFlowRun({ project: 'coanda', flowRunId: Guid }, {})).toEqual({ kind: 'ok', value: null });
    expect(await stopFlowRun({ project: 'coanda', flowRunId: Guid }, 'Not needed any more.')).toEqual({ kind: 'ok', value: null });
    expect(daemon.calls.map((call) => `${call.method} ${call.path}`)).toEqual([
      `POST /flow-runs/${Guid}/resume`,
      `POST /flow-runs/${Guid}/stop`,
    ]);
  });
});
