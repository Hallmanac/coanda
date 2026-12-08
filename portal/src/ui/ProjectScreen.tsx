import { Fragment, useCallback, useMemo, useState } from 'react';
import { listFlowRuns, pauseFlowRun, resumeFlowRun, showProject, stopFlowRun, type Answer } from '../api/daemon';
import type { FlowRun, Project } from '../api/views';
import { Authored, Fact, FactList } from './Authored';
import { FlowRunDetail, type FlowRunActs } from './FlowRunDetail';
import { ProblemNotice, firstProblem, type Problem } from './Problem';
import { when } from './time';
import { usePolling, type PollNext } from './usePolling';

/**
 * One project's screen: its heading from GET /projects/{name} and every flow run GET /flow-runs holds for it, newest
 * start first. Opening a flow run shows its view drawn from the same list answer, so each refresh redraws it too, and
 * every act on it reads the list again whatever the daemon answered.
 */
export function ProjectScreen({ name, onEnded, onBack }: { readonly name: string; readonly onEnded: () => void; readonly onBack: () => void }) {
  const [project, setProject] = useState<Project | null>(null);
  const [runs, setRuns] = useState<readonly FlowRun[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [opened, setOpened] = useState<string | null>(null);

  const poll = useCallback(async (signal: AbortSignal): Promise<PollNext> => {
    const [projectAnswer, runsAnswer] = await Promise.all([showProject(name, signal), listFlowRuns(name, signal)]);
    if (signal.aborted) {
      return 'again';
    }

    if (projectAnswer.kind === 'unauthorized' || runsAnswer.kind === 'unauthorized') {
      onEnded();
      return 'stop';
    }

    if (projectAnswer.kind === 'ok') {
      setProject(projectAnswer.value);
    }

    if (runsAnswer.kind === 'ok') {
      setRuns(newestFirst(runsAnswer.value));
    }

    setProblem(firstProblem([projectAnswer, runsAnswer]));
    return 'again';
  }, [name, onEnded]);

  const refresh = usePolling(poll);

  const acts = useMemo<FlowRunActs>(() => {
    const after = (answered: Answer<null>): Answer<null> => {
      if (answered.kind === 'unauthorized') {
        onEnded();
      } else {
        refresh();
      }

      return answered;
    };

    const target = (run: FlowRun) => ({ project: name, flowRunId: run.id });
    return {
      pause: async (run, reason) => after(await pauseFlowRun(target(run), reason)),
      stop: async (run, reason) => after(await stopFlowRun(target(run), reason)),
      resume: async (run, given) => after(await resumeFlowRun(target(run), given)),
    };
  }, [name, onEnded, refresh]);

  return (
    <main className="screen">
      <div className="screen-back">
        <button type="button" className="button button-quiet" onClick={onBack}>All projects</button>
      </div>

      <header className="screen-head">
        <h1>Project</h1>
        <p className="screen-lede">
          The project's repositories, profile, and modules, and every flow run this node holds for it, newest first. The
          list refreshes every five seconds while this tab is visible.
        </p>
      </header>

      {problem !== null && <ProblemNotice problem={problem} />}

      <section className="group" aria-label="Project heading">
        {project === null
          ? <p className="empty">Reading the project.</p>
          : (
            <article className="entry entry-project" aria-label="Project">
              <Authored>
                <dl className="facts">
                  <Fact name="Project" value={project.name} mono />
                  {project.repos.length === 0
                    ? <Fact name="Repository" value="" />
                    : project.repos.map((repo, index) => (
                      <Fragment key={index}>
                        <Fact name="Repository" value={repo.name} mono />
                        <Fact name="Remote" value={repo.remote} mono />
                      </Fragment>
                    ))}
                  <Fact name="Profile" value={project.profile} mono />
                  <FactList name="Modules" values={project.modules} mono />
                </dl>
              </Authored>
            </article>
          )}
      </section>

      <section className="group" aria-labelledby="runs-heading">
        <h2 id="runs-heading">
          Flow runs
          {runs !== null && <span className="count">{runs.length}</span>}
        </h2>
        {runs === null
          ? <p className="empty">Reading the flow runs.</p>
          : runs.length === 0
            ? <p className="empty">This project holds no flow run.</p>
            : (
              <div className="entries">
                {runs.map((run, index) => (
                  <FlowRunEntry
                    key={run.id === '' ? `at-${index}` : run.id}
                    run={run}
                    open={run.id !== '' && run.id === opened}
                    onToggle={() => setOpened(run.id === opened ? null : run.id)}
                    acts={acts}
                  />
                ))}
              </div>
            )}
      </section>
    </main>
  );
}

/** The short id of a parcel: the last eight hexadecimal characters of its id written without dashes, as Ids.Short writes it. */
export function shortId(id: string): string {
  return id.replaceAll('-', '').slice(-8).toLowerCase();
}

/** The flow runs ordered newest start first; the daemon answers oldest first. A start that is not a time sorts last. */
function newestFirst(runs: readonly FlowRun[]): FlowRun[] {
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

function FlowRunEntry({ run, open, onToggle, acts }: {
  readonly run: FlowRun;
  readonly open: boolean;
  readonly onToggle: () => void;
  readonly acts: FlowRunActs;
}) {
  return (
    <article className={`entry entry-run entry-run-${statusClass(run.status)}`} aria-label="Flow run">
      <Authored>
        <dl className="facts">
          <Fact name="Flow" value={run.flowName} mono />
          <Fact name="Status" value={run.status} mono />
          <Fact name="Current step" value={run.currentStep} mono />
          <Fact name="Parcel" value={shortId(run.parcelId)} mono />
          <Fact name="Started" value={when(run.startedAt) ?? run.startedAt} />
          <Fact name="Updated" value={when(run.updatedAt) ?? run.updatedAt} />
          <Fact name="Worker" value={run.working ? 'A worker is on it now.' : 'No worker is on it now.'} />
        </dl>
      </Authored>

      <div className="run-foot">
        <button type="button" className="button button-quiet" aria-expanded={open} disabled={run.id === ''} onClick={onToggle}>
          {open ? 'Close flow run' : 'Open flow run'}
        </button>
      </div>

      {open && <FlowRunDetail key={run.id} run={run} acts={acts} />}
    </article>
  );
}

/** The class a flow run's status draws its mark with; a status the page does not know draws a plain one. */
function statusClass(status: string): string {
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
