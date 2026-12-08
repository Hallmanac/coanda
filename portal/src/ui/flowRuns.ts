import { useMemo } from 'react';
import { pauseFlowRun, resumeFlowRun, stopFlowRun, type Answer } from '../api/daemon';
import type { FlowRun } from '../api/views';
import type { FlowRunActs } from './FlowRunDetail';

/** The short id of a parcel or flow run: the last eight hexadecimal characters of its id written without dashes, as Ids.Short writes it. */
export function shortId(id: string): string {
  return id.replaceAll('-', '').slice(-8).toLowerCase();
}

/** Whether two ids name the same parcel or flow run, however the case of their hexadecimal digits is written. */
export function sameId(one: string, other: string): boolean {
  return one !== '' && one.toLowerCase() === other.toLowerCase();
}

/** The flow runs ordered newest start first; the daemon answers oldest first. A start that is not a time sorts last. */
export function newestFirst(runs: readonly FlowRun[]): FlowRun[] {
  const at = (run: FlowRun) => {
    const time = Date.parse(run.startedAt);
    return Number.isNaN(time)
      ? Number.NEGATIVE_INFINITY
      : time;
  };

  return [...runs].sort((one, other) => {
    const [first, second] = [at(one), at(other)];
    return first === second
      ? 0
      : first < second
        ? 1
        : -1;
  });
}

/**
 * The acts on a project's flow runs a flow run view offers. Each reads the flow runs again through refresh whatever
 * the daemon answered, except a 401, which ends the page through onEnded.
 */
export function useFlowRunActs(project: string, onEnded: () => void, refresh: () => void): FlowRunActs {
  return useMemo<FlowRunActs>(() => {
    const after = (answered: Answer<null>): Answer<null> => {
      if (answered.kind === 'unauthorized') {
        onEnded();
      } else {
        refresh();
      }

      return answered;
    };

    const target = (run: FlowRun) => ({ project, flowRunId: run.id });
    return {
      pause: async (run, reason) => after(await pauseFlowRun(target(run), reason)),
      stop: async (run, reason) => after(await stopFlowRun(target(run), reason)),
      resume: async (run, given) => after(await resumeFlowRun(target(run), given)),
    };
  }, [project, onEnded, refresh]);
}

/** The class a flow run's status draws its mark with; a status the page does not know draws a plain one. */
export function statusClass(status: string): string {
  switch (status) {
    case 'running':
    case 'paused':
    case 'ended':
    case 'stopped':
      return status;
    default:
      return 'other';
  }
}
