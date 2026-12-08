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

// The fleet home's and a project's answers. The shapes follow DaemonStatusView (DaemonContracts.cs), NodeView
// (NodeContracts.cs), ProjectView (ProjectContracts.cs), and FlowRunView and FlowRunStepView (FlowRunContracts.cs).

/** The daemon as GET /status answers it, in the members the fleet home shows. */
export type DaemonStatus = {
  readonly version: string;
  readonly startedAt: string;
};

/** The node as GET /node answers it, in the members the fleet home shows. */
export type NodeIdentity = {
  readonly nodeId: string;
  readonly fingerprint: string;
};

/** One repository of a project. */
export type ProjectRepo = {
  readonly name: string;
  readonly remote: string;
};

/** A project as GET /projects and GET /projects/{name} answer it, in the members the page shows. */
export type Project = {
  readonly name: string;
  readonly repos: readonly ProjectRepo[];
  readonly profile: string;
  readonly modules: readonly string[];
};

/**
 * One step visit of a flow run. The answer and the result are the step's JSON documents written out as JSON text,
 * never read for their meaning, and empty when the visit holds none.
 */
export type FlowRunStep = {
  readonly step: string;
  readonly kind: string;
  readonly performer: string;
  readonly startedAt: string;
  readonly recordedAt: string;
  readonly answer: string;
  readonly result: string;
  readonly resumeAnswer: string;
  readonly unanswered: string;
};

/** A flow run as GET /flow-runs answers it, in the members the page shows. */
export type FlowRun = {
  readonly id: string;
  readonly project: string;
  readonly parcelId: string;
  readonly flowName: string;
  readonly status: string;
  readonly currentStep: string;
  readonly startedAt: string;
  readonly updatedAt: string;
  readonly working: boolean;
  readonly pauseReason: string;
  readonly lever: string;
  readonly stopReason: string;
  readonly outcome: string;
  readonly steps: readonly FlowRunStep[];
};

const list = (value: unknown): readonly unknown[] =>
  Array.isArray(value)
    ? value
    : [];

const jsonText = (value: unknown): string =>
  value === undefined || value === null
    ? ''
    : JSON.stringify(value, null, 2);

const isObject = (value: unknown): boolean =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const projectOf = (value: unknown): Project => {
  const project = members(value);
  return {
    name: text(project['name']),
    repos: list(project['repos']).map((item) => {
      const repo = members(item);
      return { name: text(repo['name']), remote: text(repo['remote']) };
    }),
    profile: text(project['profile']),
    modules: list(project['modules']).map(text),
  };
};

/** The daemon's version and start time, or null when the answer is not an object. */
export function readStatus(answer: unknown): DaemonStatus | null {
  const status = members(answer);
  return isObject(answer)
    ? { version: text(status['version']), startedAt: text(status['startedAt']) }
    : null;
}

/** The node's id and key fingerprint, or null when the answer is not an object. */
export function readNode(answer: unknown): NodeIdentity | null {
  const node = members(answer);
  return isObject(answer)
    ? { nodeId: text(node['nodeId']), fingerprint: text(node['fingerprint']) }
    : null;
}

/** One project, or null when the answer is not an object. */
export function readProject(answer: unknown): Project | null {
  return isObject(answer)
    ? projectOf(answer)
    : null;
}

/** The projects in an answer, or null when the answer is not a list. */
export function readProjects(answer: unknown): Project[] | null {
  return Array.isArray(answer)
    ? answer.map(projectOf)
    : null;
}

/** The flow runs in an answer, or null when the answer is not a list. */
export function readFlowRuns(answer: unknown): FlowRun[] | null {
  if (!Array.isArray(answer)) {
    return null;
  }

  return answer.map((item: unknown) => {
    const run = members(item);
    return {
      id: text(run['id']),
      project: text(run['project']),
      parcelId: text(run['parcelId']),
      flowName: text(run['flowName']),
      status: text(run['status']),
      currentStep: text(run['currentStep']),
      startedAt: text(run['startedAt']),
      updatedAt: text(run['updatedAt']),
      working: run['working'] === true,
      pauseReason: text(run['pauseReason']),
      lever: text(run['lever']),
      stopReason: text(run['stopReason']),
      outcome: text(run['outcome']),
      steps: list(run['steps']).map((visit) => {
        const step = members(visit);
        return {
          step: text(step['step']),
          kind: text(step['kind']),
          performer: text(step['performer']),
          startedAt: text(step['startedAt']),
          recordedAt: text(step['recordedAt']),
          answer: jsonText(step['answer']),
          result: jsonText(step['result']),
          resumeAnswer: text(step['resumeAnswer']),
          unanswered: text(step['unanswered']),
        };
      }),
    };
  });
}
