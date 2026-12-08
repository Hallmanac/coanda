import { useCallback, useState } from 'react';
import { listHeld, listPaused, listProjects, showNode, showStatus } from '../api/daemon';
import type { DaemonStatus, HeldEntry, NodeIdentity, PausedFlowRun, Project } from '../api/views';
import { Authored, Fact } from './Authored';
import { ProblemNotice, firstProblem, type Problem } from './Problem';
import { when } from './time';
import { usePolling, type PollNext } from './usePolling';

/**
 * The fleet home the portal lands on: the node and its daemon, and every project registered on the node with how many
 * of its flow runs are paused and how many of its entries are held. Each refresh reads the attention routes once across
 * every project and counts each project's share, rather than asking once per project. A project opens through onOpen.
 */
export function FleetHome({ onEnded, onOpen }: { readonly onEnded: () => void; readonly onOpen: (project: string) => void }) {
  const [status, setStatus] = useState<DaemonStatus | null>(null);
  const [node, setNode] = useState<NodeIdentity | null>(null);
  const [projects, setProjects] = useState<readonly Project[] | null>(null);
  const [paused, setPaused] = useState<readonly PausedFlowRun[] | null>(null);
  const [held, setHeld] = useState<readonly HeldEntry[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);

  const poll = useCallback(async (signal: AbortSignal): Promise<PollNext> => {
    const [statusAnswer, nodeAnswer, projectsAnswer, pausedAnswer, heldAnswer] = await Promise.all([
      showStatus(signal),
      showNode(signal),
      listProjects(signal),
      listPaused(signal),
      listHeld(signal),
    ]);
    if (signal.aborted) {
      return 'again';
    }

    const answers = [statusAnswer, nodeAnswer, projectsAnswer, pausedAnswer, heldAnswer];
    if (answers.some((answer) => answer.kind === 'unauthorized')) {
      onEnded();
      return 'stop';
    }

    if (statusAnswer.kind === 'ok') {
      setStatus(statusAnswer.value);
    }

    if (nodeAnswer.kind === 'ok') {
      setNode(nodeAnswer.value);
    }

    if (projectsAnswer.kind === 'ok') {
      setProjects(projectsAnswer.value);
    }

    if (pausedAnswer.kind === 'ok') {
      setPaused(pausedAnswer.value);
    }

    if (heldAnswer.kind === 'ok') {
      setHeld(heldAnswer.value);
    }

    setProblem(firstProblem(answers));
    return 'again';
  }, [onEnded]);

  usePolling(poll);

  const started = status === null
    ? ''
    : when(status.startedAt) ?? status.startedAt;
  return (
    <main className="screen">
      <header className="screen-head">
        <h1>Fleet</h1>
        <p className="screen-lede">
          This node, its daemon, and every project registered on it, with how many entries in each need you. The page
          refreshes every five seconds while this tab is visible.
        </p>
      </header>

      {problem !== null && <ProblemNotice problem={problem} />}

      <section className="group" aria-labelledby="node-heading">
        <h2 id="node-heading">This node</h2>
        {node === null && status === null
          ? <p className="empty">Reading the node and its daemon.</p>
          : (
            <article className="entry entry-node" aria-label="Node">
              <Authored>
                <dl className="facts">
                  <Fact name="Node id" value={node?.nodeId ?? ''} mono />
                  <Fact name="Key fingerprint" value={node?.fingerprint ?? ''} mono />
                  <Fact name="Daemon version" value={status?.version ?? ''} mono />
                  <Fact name="Daemon started" value={started} />
                </dl>
              </Authored>
            </article>
          )}
      </section>

      <section className="group" aria-labelledby="projects-heading">
        <h2 id="projects-heading">
          Projects
          {projects !== null && <span className="count">{projects.length}</span>}
        </h2>
        {projects === null
          ? <p className="empty">Reading the projects.</p>
          : projects.length === 0
            ? <p className="empty">No project is registered on this node.</p>
            : (
              <div className="entries">
                {projects.map((project, index) => (
                  <ProjectEntry
                    key={`${index}-${project.name}`}
                    project={project}
                    paused={paused?.filter((entry) => entry.project === project.name).length ?? null}
                    held={held?.filter((entry) => entry.project === project.name).length ?? null}
                    onOpen={onOpen}
                  />
                ))}
              </div>
            )}
      </section>
    </main>
  );
}

function ProjectEntry({ project, paused, held, onOpen }: {
  readonly project: Project;
  readonly paused: number | null;
  readonly held: number | null;
  readonly onOpen: (project: string) => void;
}) {
  return (
    <article className="entry entry-project" aria-label="Project">
      <Authored>
        <dl className="facts">
          <Fact name="Project" value={project.name} mono />
        </dl>
      </Authored>

      <div className="project-foot">
        <dl className="tallies">
          <Tally name="Paused flow runs" count={paused} />
          <Tally name="Held entries" count={held} />
        </dl>
        <button type="button" className="button button-quiet" onClick={() => onOpen(project.name)}>Open project</button>
      </div>
    </article>
  );
}

function Tally({ name, count }: { readonly name: string; readonly count: number | null }) {
  return (
    <div className={count !== null && count > 0 ? 'tally tally-waiting' : 'tally'}>
      <dt>{name}</dt>
      <dd>{count === null ? 'not read yet' : count}</dd>
    </div>
  );
}
