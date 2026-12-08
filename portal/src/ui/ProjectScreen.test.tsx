import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  SessionGranted,
  answer,
  fakeDaemon,
  flowRunView,
  nodeView,
  projectView,
  statusView,
  stepView,
  type Routes,
} from '../test/fakeDaemon';
import { button, click, field, openPage, setVisible, type, wait, type OpenedPage } from '../test/page';
import { PauseWarning, StopWarning } from './acts';
import { NoSession } from './App';

const Oldest = '0193a5b2-0000-7000-8000-000000000001';
const Middle = '0193a5b2-0000-7000-8000-000000000002';
const Newest = '0193a5b2-0000-7000-8000-000000000003';

describe('a project\'s screen', () => {
  let page: OpenedPage | undefined;

  beforeEach(async () => {
    vi.useFakeTimers();
    await setVisible(true);
  });

  afterEach(() => {
    if (page !== undefined) {
      const opened = page;
      act(() => opened.root.unmount());
      page = undefined;
    }

    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  /** The routes a session reaches with one project, coanda, holding the flow runs given. */
  const routes = (runs: unknown[], name = 'coanda', projectPath = '/projects/coanda', listPath = '/flow-runs?project=coanda'): Routes => ({
    'POST /portal-sessions': SessionGranted,
    'GET /status': answer(200, statusView()),
    'GET /node': answer(200, nodeView()),
    'GET /projects': answer(200, [projectView({ name })]),
    'GET /attention': answer(200, []),
    'GET /attention/held': answer(200, []),
    [`GET ${projectPath}`]: answer(200, projectView({ name })),
    [`GET ${listPath}`]: answer(200, runs),
  });

  /** Opens the page, then the one project the fleet home lists. */
  const openProject = async (): Promise<OpenedPage> => {
    const opened = await openPage('/portal/#code=c0de');
    await click(button(opened.container, 'Open project'));
    return opened;
  };

  const runEntries = (container: HTMLElement) => [...container.querySelectorAll('article[aria-label="Flow run"]')] as HTMLElement[];

  const valueOf = (within: Element, name: string) =>
    [...within.querySelectorAll('.fact')].find((fact) => fact.querySelector('dt')?.textContent === name)?.querySelector('dd')?.textContent;

  /** Opens the flow run whose entry is at the index given and answers its view. */
  const openRun = async (container: HTMLElement, index = 0): Promise<HTMLElement> => {
    const entry = runEntries(container)[index];
    if (entry === undefined) {
      throw new Error(`No flow run is listed at ${index}.`);
    }

    await click(button(entry, 'Open flow run'));
    const view = entry.querySelector('section[aria-label="Flow run view"]');
    if (!(view instanceof HTMLElement)) {
      throw new Error('The flow run view did not open.');
    }

    return view;
  };

  it('shows the project\'s name, repositories, profile, and modules from its own route', async () => {
    fakeDaemon(routes([]));

    page = await openProject();

    const heading = page.container.querySelector('article[aria-label="Project"]') as HTMLElement;
    expect(valueOf(heading, 'Project')).toBe('coanda');
    expect(valueOf(heading, 'Repository')).toBe('coanda');
    expect(valueOf(heading, 'Remote')).toBe('git@github.com:example/coanda.git');
    expect(valueOf(heading, 'Profile')).toBe('work');
    expect([...heading.querySelectorAll('.fact-list li')].map((li) => li.textContent)).toEqual(['software', 'record']);
    expect(heading.querySelector('[data-authored]')?.textContent).toContain('git@github.com:example/coanda.git');
  });

  it('lists every flow run newest start first, with its flow, status, step, parcel short id, times, and worker', async () => {
    fakeDaemon(routes([
      flowRunView({ id: Oldest, flowName: 'refine', status: 'ended', currentStep: 'end', startedAt: '2026-12-06T09:00:00+00:00', working: false }),
      flowRunView({ id: Middle, flowName: 'build', status: 'paused', currentStep: 'review', startedAt: '2026-12-07T09:00:00+00:00', working: false }),
      flowRunView({
        id: Newest,
        flowName: 'merge',
        status: 'running',
        currentStep: 'gated-merge',
        parcelId: '0193A5B2-0000-7000-8000-0000CAFEF00D',
        startedAt: '2026-12-08T09:00:00+00:00',
        updatedAt: '2026-12-08T09:07:00+00:00',
        working: true,
      }),
    ]));

    page = await openProject();

    const shown = runEntries(page.container);
    expect(shown.map((entry) => valueOf(entry, 'Flow'))).toEqual(['merge', 'build', 'refine']);
    const [newest, middle] = shown;
    expect(valueOf(newest as HTMLElement, 'Status')).toBe('running');
    expect(valueOf(newest as HTMLElement, 'Current step')).toBe('gated-merge');
    expect(valueOf(newest as HTMLElement, 'Parcel')).toBe('cafef00d');
    expect(valueOf(newest as HTMLElement, 'Started')).toContain('2026');
    expect(valueOf(newest as HTMLElement, 'Updated')).toContain('2026');
    expect(valueOf(newest as HTMLElement, 'Started')).not.toBe(valueOf(newest as HTMLElement, 'Updated'));
    expect(valueOf(newest as HTMLElement, 'Worker')).toBe('A worker is on it now.');
    expect(valueOf(middle as HTMLElement, 'Status')).toBe('paused');
    expect(valueOf(middle as HTMLElement, 'Current step')).toBe('review');
    expect(valueOf(middle as HTMLElement, 'Parcel')).toBe('deadbeef');
    expect(valueOf(middle as HTMLElement, 'Worker')).toBe('No worker is on it now.');
  });

  it('reads a project with a slash, a space, and a percent sign at the addresses the daemon builds for it', async () => {
    const name = 'team a/50% web';
    const daemon = fakeDaemon(routes([flowRunView({ project: name })], name, '/projects/team%20a/50%25%20web', '/flow-runs?project=team%20a%2F50%25%20web'));

    page = await openProject();

    const reads = daemon.calls.filter((call) => call.path.startsWith('/projects/') || call.path.startsWith('/flow-runs'));
    const heading = reads.find((call) => call.path.startsWith('/projects/'));
    const list = reads.find((call) => call.path.startsWith('/flow-runs'));
    expect(heading?.path).toBe('/projects/team%20a/50%25%20web');
    expect(list?.path).toBe('/flow-runs?project=team%20a%2F50%25%20web');
    expect(new URLSearchParams(list?.path.split('?')[1]).get('project')).toBe(name);
    expect(decodeURIComponent(list?.path.split('=')[1] ?? '')).toBe(name);
    expect(runEntries(page.container)).toHaveLength(1);
  });

  it('says the page itself held back the heading of a project whose name it cannot write as a path, and still lists its flow runs', async () => {
    const name = 'a/../b';
    const daemon = fakeDaemon(routes([flowRunView({ project: name })], name, '/never-read', '/flow-runs?project=a%2F..%2Fb'));

    page = await openProject();

    expect(daemon.calls.filter((call) => call.path.startsWith('/projects/'))).toEqual([]);
    expect(page.container.textContent).toContain('The page did not send part of the last refresh.');
    expect(page.container.textContent).not.toContain('The daemon refused the last refresh.');
    expect(runEntries(page.container)).toHaveLength(1);
  });

  it('opens a flow run\'s view from the list answer alone, with every step visit and what the run holds', async () => {
    const daemon = fakeDaemon(routes([flowRunView({
      status: 'stopped',
      working: false,
      pauseReason: 'The reviewer asked a question.',
      lever: 'Resume to perform review again.',
      stopReason: 'Taking it by hand.',
      outcome: 'pr-opened',
      steps: [
        stepView({
          step: 'build',
          kind: 'agent-step',
          performer: 'build-agent',
          startedAt: '2026-12-08T09:00:00+00:00',
          recordedAt: '2026-12-08T09:04:00+00:00',
          answer: { verdict: 'done', summary: 'Built it.' },
          resumeAnswer: 'Yes, ship it.',
        }),
        stepView({ step: 'open-pr', kind: 'system-step', performer: 'software', result: { verdict: 'opened', number: 42 }, recordedAt: '2026-12-08T09:05:00+00:00' }),
        stepView({ step: 'review', kind: 'agent-step', performer: 'reviewer', unanswered: 'The session ended without an answer.' }),
      ],
    })]));
    page = await openProject();

    const view = await openRun(page.container);

    expect(valueOf(view, 'Pause reason')).toBe('The reviewer asked a question.');
    expect(valueOf(view, 'Lever')).toBe('Resume to perform review again.');
    expect(valueOf(view, 'Stop reason')).toBe('Taking it by hand.');
    expect(valueOf(view, 'Outcome')).toBe('pr-opened');
    const visits = [...view.querySelectorAll('[aria-label="Step visit"]')];
    expect(visits).toHaveLength(3);
    const [build, openPr, review] = visits as [Element, Element, Element];
    expect(valueOf(build, 'Step')).toBe('build');
    expect(valueOf(build, 'Kind')).toBe('agent-step');
    expect(valueOf(build, 'Performer')).toBe('build-agent');
    expect(valueOf(build, 'Started')).toContain('2026');
    expect(valueOf(build, 'Recorded')).toContain('2026');
    expect(JSON.parse(build.querySelector('pre')?.textContent ?? '')).toEqual({ verdict: 'done', summary: 'Built it.' });
    expect(valueOf(build, 'Resume answer')).toBe('Yes, ship it.');
    expect(valueOf(openPr, 'Kind')).toBe('system-step');
    expect(valueOf(openPr, 'Performer')).toBe('software');
    expect(JSON.parse(openPr.querySelector('pre')?.textContent ?? '')).toEqual({ verdict: 'opened', number: 42 });
    expect(valueOf(review, 'Ended unanswered')).toBe('The session ended without an answer.');
    expect(valueOf(review, 'Recorded')).toBe('none given');

    // Drawn from the list: no single flow run's route is ever read.
    expect(daemon.calls.filter((call) => /^\/flow-runs\/[^?]/u.test(call.path))).toEqual([]);
  });

  it('leaves out a pause reason, lever, stop reason, and outcome the flow run does not hold', async () => {
    fakeDaemon(routes([flowRunView()]));
    page = await openProject();

    const view = await openRun(page.container);

    for (const name of ['Pause reason', 'Lever', 'Stop reason', 'Outcome']) {
      expect(valueOf(view, name)).toBeUndefined();
    }
  });

  it.each([
    ['running', ['Pause', 'Stop']],
    ['paused', ['Resume', 'Stop']],
    ['ended', []],
    ['stopped', []],
  ])('offers a %s flow run exactly the acts %j', async (status, offered) => {
    fakeDaemon(routes([flowRunView({ id: Newest, status })]));
    page = await openProject();

    const view = await openRun(page.container);

    const acts = [...view.querySelectorAll('button')].map((candidate) => candidate.textContent?.trim()).sort();
    expect(acts).toEqual([...offered].sort());
  });

  it('asks why before a pause, says what a pause does, refuses a blank reason, and pauses with the reason', async () => {
    const runs = [flowRunView({ id: Newest, status: 'running' })];
    const daemon = fakeDaemon({
      ...routes(runs),
      'GET /flow-runs?project=coanda': () => ({ status: 200, body: runs }),
      [`POST /flow-runs/${Newest}/pause`]: () => {
        runs[0] = flowRunView({ id: Newest, status: 'paused', pauseReason: 'Waiting on the API owner.', lever: 'Resume to perform build again.', working: false });
        return { status: 200, body: runs[0] };
      },
    });
    page = await openProject();
    const view = await openRun(page.container);

    await click(button(view, 'Pause'));
    expect(view.textContent).toContain(PauseWarning);
    expect(PauseWarning).toContain('ends the step in progress');
    expect(PauseWarning).toContain('a resume performs that step again');
    await type(field(view, 'Why pause this flow run?'), '   ');
    await click(button(view, 'Pause'));
    expect(daemon.calls.some((call) => call.path.endsWith('/pause'))).toBe(false);
    expect(view.textContent).toContain('Give a reason before pausing the flow run.');

    await type(field(view, 'Why pause this flow run?'), '  Waiting on the API owner.  ');
    await click(button(view, 'Pause'));
    const pause = daemon.calls.find((call) => call.path.endsWith('/pause'));
    expect(pause).toMatchObject({ method: 'POST', path: `/flow-runs/${Newest}/pause`, body: { project: 'coanda', reason: 'Waiting on the API owner.' } });
    expect(pause?.headers['X-Coanda-Token']).toBe('session-value');

    await wait(0);
    const reopened = page.container.querySelector('section[aria-label="Flow run view"]') as HTMLElement;
    expect(valueOf(reopened, 'Pause reason')).toBe('Waiting on the API owner.');
    expect([...reopened.querySelectorAll('button')].map((candidate) => candidate.textContent?.trim()).sort()).toEqual(['Resume', 'Stop']);
  });

  it('shows a refused pause\'s sentence as plain text in its own region and reads the list again at once', async () => {
    const daemon = fakeDaemon({
      ...routes([flowRunView({ id: Newest, status: 'running' })]),
      [`POST /flow-runs/${Newest}/pause`]: answer(422, { error: 'Flow run 00000003 was started on another node; <b>only that node</b> writes it.' }),
    });
    page = await openProject();
    const view = await openRun(page.container);
    const lists = () => daemon.calls.filter((call) => call.path.startsWith('/flow-runs?')).length;

    await click(button(view, 'Pause'));
    await type(field(view, 'Why pause this flow run?'), 'Hold on.');
    const before = lists();
    await click(button(view, 'Pause'));

    expect(lists()).toBe(before + 1);
    const region = [...view.querySelectorAll('[data-authored]')].find((candidate) => candidate.textContent?.includes('another node'));
    expect(region?.textContent).toContain('Flow run 00000003 was started on another node; <b>only that node</b> writes it.');
    expect(region?.querySelector('b')).toBeNull();
    expect(region?.querySelector('button')).toBeNull();
    expect(view.textContent).toContain('The daemon refused the act');
  });

  it('says a stopped flow run cannot be resumed as soon as the stop form opens, before anything is sent', async () => {
    const daemon = fakeDaemon({ ...routes([flowRunView({ id: Newest, status: 'running' })]), [`POST /flow-runs/${Newest}/stop`]: answer(200, {}) });
    page = await openProject();
    const view = await openRun(page.container);

    await click(button(view, 'Stop'));
    const warning = view.querySelector('.act-stop .act-warning');
    expect(warning?.textContent).toBe(StopWarning);
    expect(StopWarning).toContain('cannot be resumed');
    expect(field(view, 'Why stop this flow run?').getAttribute('aria-describedby')).toBe(warning?.id);
    expect(daemon.calls.some((call) => call.path.endsWith('/stop'))).toBe(false);
  });

  it('stops a running flow run only with a reason', async () => {
    const daemon = fakeDaemon({ ...routes([flowRunView({ id: Newest, status: 'running' })]), [`POST /flow-runs/${Newest}/stop`]: answer(200, {}) });
    page = await openProject();
    const view = await openRun(page.container);

    await click(button(view, 'Stop'));
    await click(button(view, 'Stop'));
    expect(daemon.calls.some((call) => call.path.endsWith('/stop'))).toBe(false);
    expect(view.textContent).toContain('Give a reason before stopping the flow run.');

    await type(field(view, 'Why stop this flow run?'), 'Not needed any more.');
    await click(button(view, 'Stop'));
    expect(daemon.calls.find((call) => call.path.endsWith('/stop'))?.body).toEqual({ project: 'coanda', reason: 'Not needed any more.' });
  });

  it('resumes a paused flow run through the needs-you screen\'s form, with its note and answer', async () => {
    const daemon = fakeDaemon({ ...routes([flowRunView({ id: Middle, status: 'paused' })]), [`POST /flow-runs/${Middle}/resume`]: answer(200, {}) });
    page = await openProject();
    const view = await openRun(page.container);

    await type(field(view, 'Note for the record (optional)'), 'Looked at it.');
    await type(field(view, 'Answer for the step it resumes at (optional)'), 'Yes.');
    await click(button(view, 'Resume'));

    expect(daemon.calls.find((call) => call.path.endsWith('/resume'))?.body).toEqual({ project: 'coanda', note: 'Looked at it.', answer: 'Yes.' });
  });

  it('keeps every act outside the labelled regions that hold the flow run\'s values', async () => {
    fakeDaemon(routes([flowRunView({ status: 'running', pauseReason: 'Earlier pause.', steps: [stepView({ answer: { verdict: 'done' } })] })]));
    page = await openProject();
    const view = await openRun(page.container);
    await click(button(view, 'Pause'));

    const regions = [...page.container.querySelectorAll('[data-authored]')];
    expect(regions.length).toBeGreaterThan(3);
    for (const region of regions) {
      expect(region.textContent).toContain('Written by someone else and shown as plain text');
      expect(region.querySelectorAll('button, input, textarea')).toHaveLength(0);
    }

    for (const dd of page.container.querySelectorAll('dd')) {
      if (dd.closest('.tally') === null) {
        expect(dd.closest('[data-authored]')).not.toBeNull();
      }
    }
  });

  it('reads its routes every five seconds while visible, none while hidden, and stops with the sentence on a 401', async () => {
    const table = routes([flowRunView()]);
    const daemon = fakeDaemon(table);
    page = await openProject();
    const start = daemon.calls.length;
    const lists = () => daemon.calls.slice(start).filter((call) => call.path === '/flow-runs?project=coanda').length;

    await wait(4999);
    expect(lists()).toBe(0);
    await wait(1);
    expect(lists()).toBe(1);
    await setVisible(false);
    await wait(30_000);
    expect(lists()).toBe(1);
    await setVisible(true);
    expect(lists()).toBe(2);
    expect(new Set(daemon.calls.slice(start).map((call) => `${call.method} ${call.path}`))).toEqual(new Set(['GET /projects/coanda', 'GET /flow-runs?project=coanda']));

    table['GET /flow-runs?project=coanda'] = answer(401, { error: 'The call carried no valid daemon token.' });
    await wait(5000);
    const made = daemon.calls.length;
    await wait(60_000);
    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
  });

  it('goes back to the fleet home', async () => {
    fakeDaemon(routes([]));
    page = await openProject();

    await click(button(page.container, 'All projects'));

    expect(page.container.querySelector('h1')?.textContent).toBe('Fleet');
  });
});
