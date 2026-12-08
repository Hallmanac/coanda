import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  SessionGranted,
  answer,
  fakeDaemon,
  flowRunView,
  nodeView,
  parcelView,
  projectView,
  statusView,
  typeView,
  type Routes,
} from '../test/fakeDaemon';
import { button, click, openPage, setVisible, wait, type OpenedPage } from '../test/page';
import { NoSession } from './App';

const id = (last: string) => `0193a5b2-0000-7000-8000-${last.padStart(12, '0')}`;

const Idea = typeView({ name: 'idea', hash: 'idea0000hash0001', stages: ['captured', 'discovery', 'shaped'] });
const Task = typeView({ name: 'task', hash: 'task0000hash0002', stages: ['backlog', 'ready', 'building', 'done'] });

/** Two types; the idea type's discovery stage and the task type's ready stage hold no parcel. */
const Placed = [
  parcelView({ id: id('a1'), type: 'task', typeHash: 'task0000hash0002', stage: 'backlog', title: 'First task' }),
  parcelView({ id: id('a2'), type: 'idea', typeHash: 'idea0000hash0001', stage: 'captured', title: 'First idea' }),
  // Keeps an older version of its type, at a stage the type list's version still lists.
  parcelView({ id: id('a3'), type: 'task', typeHash: 'task0000older001', stage: 'building', title: 'Older version task' }),
  parcelView({ id: id('a4'), type: 'TASK', typeHash: 'task0000hash0002', stage: 'backlog', title: 'Second task' }),
  parcelView({ id: id('a5'), type: 'idea', typeHash: 'idea0000hash0001', stage: 'shaped', title: 'Shaped idea' }),
  parcelView({ id: id('a6'), type: 'task', typeHash: 'task0000hash0002', stage: 'done', title: 'Closed task', resolution: 'completed' }),
];

describe('a project\'s parcels screen', () => {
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

  /** The routes a session reaches with one project holding the types, parcels, and flow runs given. */
  const routes = (types: unknown[], parcels: unknown[], runs: Record<string, unknown[]> = {}, name = 'coanda', query = 'coanda'): Routes => ({
    'POST /portal-sessions': SessionGranted,
    'GET /status': answer(200, statusView()),
    'GET /node': answer(200, nodeView()),
    'GET /projects': answer(200, [projectView({ name })]),
    'GET /attention': answer(200, []),
    'GET /attention/held': answer(200, []),
    [`GET /projects/${name.split('/').map(encodeURIComponent).join('/')}`]: answer(200, projectView({ name })),
    [`GET /flow-runs?project=${query}`]: answer(200, []),
    [`GET /types?project=${query}`]: answer(200, types),
    [`GET /parcels?project=${query}`]: answer(200, parcels),
    ...Object.fromEntries(Object.entries(runs).map(([parcel, list]) => [`GET /flow-runs?project=${query}&parcel=${parcel}`, answer(200, list)])),
  });

  /** Opens the page, the one project the fleet home lists, and that project's parcels screen. */
  const openParcels = async (): Promise<OpenedPage> => {
    const opened = await openPage('/portal/#code=c0de');
    await click(button(opened.container, 'Open project'));
    await click(button(opened.container, 'Open parcels'));
    return opened;
  };

  const valueOf = (within: Element, name: string) =>
    [...within.querySelectorAll(':scope .fact')].find((fact) => fact.querySelector('dt')?.textContent === name)?.querySelector('dd')?.textContent;

  const typeBoards = (container: HTMLElement) => [...container.querySelectorAll('section[aria-label="Type"]')] as HTMLElement[];
  const columns = (board: HTMLElement) => [...board.querySelectorAll('section[aria-label="Stage"]')] as HTMLElement[];
  const cards = (within: HTMLElement) => [...within.querySelectorAll('article[aria-label="Parcel"]')] as HTMLElement[];
  const apart = (container: HTMLElement) => container.querySelector('section[aria-label="Not matching the project\'s current types"]') as HTMLElement | null;

  /** Each type's name with each of its columns' stage and the titles of the parcels it holds, in order. */
  const layout = (container: HTMLElement) => typeBoards(container).map((board) => ({
    type: valueOf(board, 'Type'),
    columns: columns(board).map((column) => ({ stage: valueOf(column, 'Stage'), titles: cards(column).map((card) => valueOf(card, 'Title')) })),
  }));

  /** Opens the parcel whose card holds the title given. */
  const openParcel = async (container: HTMLElement, title: string): Promise<HTMLElement> => {
    const card = cards(container).find((candidate) => valueOf(candidate, 'Title') === title);
    if (card === undefined) {
      throw new Error(`No parcel is titled '${title}'.`);
    }

    await click(button(card, 'Open parcel'));
    const view = container.querySelector('section[aria-label="Parcel view"]');
    if (!(view instanceof HTMLElement)) {
      throw new Error('The parcel view did not open.');
    }

    return view;
  };

  it('opens from the project screen and lays out each type\'s stages as columns in the order the answers give', async () => {
    const daemon = fakeDaemon(routes([Idea, Task], Placed));

    page = await openParcels();

    expect(page.container.querySelector('h1')?.textContent).toBe('Parcels');
    expect(layout(page.container)).toEqual([
      {
        type: 'idea',
        columns: [
          { stage: 'captured', titles: ['First idea'] },
          { stage: 'discovery', titles: [] },
          { stage: 'shaped', titles: ['Shaped idea'] },
        ],
      },
      {
        type: 'task',
        columns: [
          { stage: 'backlog', titles: ['First task', 'Second task'] },
          { stage: 'ready', titles: [] },
          { stage: 'building', titles: ['Older version task'] },
          { stage: 'done', titles: ['Closed task'] },
        ],
      },
    ]);
    expect(apart(page.container)).toBeNull();
    expect(daemon.calls.some((call) => call.path === '/types?project=coanda')).toBe(true);
    expect(daemon.calls.some((call) => call.path === '/parcels?project=coanda')).toBe(true);
  });

  it('shows each parcel\'s title, short id, and its resolution only when it has one', async () => {
    fakeDaemon(routes([Idea, Task], Placed));

    page = await openParcels();

    const shown = cards(page.container);
    const first = shown.find((card) => valueOf(card, 'Title') === 'First task') as HTMLElement;
    const closed = shown.find((card) => valueOf(card, 'Title') === 'Closed task') as HTMLElement;
    expect(valueOf(first, 'Id')).toBe('000000a1');
    expect(valueOf(first, 'Resolution')).toBeUndefined();
    expect(valueOf(closed, 'Id')).toBe('000000a6');
    expect(valueOf(closed, 'Resolution')).toBe('completed');
  });

  it('says a project with no parcels holds none and still shows every stage\'s column', async () => {
    fakeDaemon(routes([Idea, Task], []));

    page = await openParcels();

    expect(page.container.textContent).toContain('This project holds no parcel.');
    expect(layout(page.container).map((board) => board.columns.length)).toEqual([3, 4]);
  });

  it('sets apart, with its type and stage, a parcel of a type the list does not answer and one at a stage its type does not list', async () => {
    fakeDaemon(routes([Idea, Task], [
      ...Placed,
      parcelView({ id: id('b1'), type: 'decision', stage: 'recorded', title: 'Unknown type' }),
      parcelView({ id: id('b2'), type: 'task', stage: 'Ready', title: 'Stage in another case' }),
      parcelView({ id: id('b3'), type: 'idea', stage: 'triage', title: 'Stage no longer listed' }),
    ]));

    page = await openParcels();

    const group = apart(page.container);
    expect(group?.querySelector('h2')?.textContent).toContain('Not matching the project\'s current types');
    const set = cards(group as HTMLElement);
    expect(set.map((card) => [valueOf(card, 'Type'), valueOf(card, 'Stage'), valueOf(card, 'Title'), valueOf(card, 'Id')])).toEqual([
      ['decision', 'recorded', 'Unknown type', '000000b1'],
      ['task', 'Ready', 'Stage in another case', '000000b2'],
      ['idea', 'triage', 'Stage no longer listed', '000000b3'],
    ]);
    expect(set.some((card) => valueOf(card, 'Title') === 'Older version task')).toBe(false);
    expect(set.every((card) => card.closest('section[aria-label="Type"]') === null)).toBe(true);

    // Every parcel the list answers is on the screen exactly once.
    expect(cards(page.container)).toHaveLength(Placed.length + 3);
  });

  it('opens a parcel\'s view from the list answer with what the parcel is, its fields, and its relations', async () => {
    const related = parcelView({ id: id('c2'), title: 'The blocker', stage: 'ready' });
    const parcel = parcelView({
      id: id('c1'),
      title: 'The parcel',
      stage: 'done',
      createdBy: 'brian',
      origin: 'Imported from the hall9k record.',
      resolution: 'completed',
      closeReason: 'It shipped.',
      fields: [
        { name: 'summary', kind: 'text', value: { text: 'First line.\nSecond line.' } },
        { name: 'criteria', kind: 'text-list', value: { items: ['One criterion.', 'Another criterion.'] } },
        { name: 'pull-request', kind: 'reference', value: { reference: { id: '#235', url: 'https://github.com/example/coanda/pull/235' } } },
        { name: 'ticket', kind: 'reference', value: { reference: { id: 'PORTAL-7', url: null } } },
        { name: 'notes', kind: 'text', value: null },
      ],
      relations: [
        { kind: 'blocked-by', relatedParcelId: id('c2'), flowRunId: null },
        { kind: 'derived-from', relatedParcelId: id('ff'), flowRunId: '0193a5b2-0000-7000-8000-00000000f10e' },
      ],
    });
    const daemon = fakeDaemon(routes([Task], [parcel, related], { [id('c1')]: [], [id('c2')]: [] }));
    page = await openParcels();

    const view = await openParcel(page.container, 'The parcel');

    const facts = view.querySelector('article[aria-label="Parcel facts"]') as HTMLElement;
    expect(valueOf(facts, 'Type')).toBe('task');
    expect(valueOf(facts, 'Stage')).toBe('done');
    expect(valueOf(facts, 'Title')).toBe('The parcel');
    expect(valueOf(facts, 'Id')).toBe('000000c1');
    expect(valueOf(facts, 'Created by')).toBe('brian');
    expect(valueOf(facts, 'Created')).toContain('2026');
    expect(valueOf(facts, 'Last changed')).toContain('2026');
    expect(valueOf(facts, 'Origin')).toBe('Imported from the hall9k record.');
    expect(valueOf(facts, 'Resolution')).toBe('completed');
    expect(valueOf(facts, 'Close reason')).toBe('It shipped.');

    const fields = [...view.querySelectorAll('[aria-label="Field"]')] as HTMLElement[];
    expect(fields.map((field) => [valueOf(field, 'Field'), valueOf(field, 'Kind')])).toEqual([
      ['summary', 'text'],
      ['criteria', 'text-list'],
      ['pull-request', 'reference'],
      ['ticket', 'reference'],
      ['notes', 'text'],
    ]);
    const [summary, criteria, pullRequest, ticket, notes] = fields as [HTMLElement, HTMLElement, HTMLElement, HTMLElement, HTMLElement];
    expect(valueOf(summary, 'Value')).toBe('First line.\nSecond line.');
    expect([...criteria.querySelectorAll('.fact-list li')].map((item) => item.textContent)).toEqual(['One criterion.', 'Another criterion.']);
    expect(valueOf(pullRequest, 'Reference')).toBe('#235');
    expect(valueOf(pullRequest, 'Address')).toBe('https://github.com/example/coanda/pull/235');
    expect(valueOf(ticket, 'Reference')).toBe('PORTAL-7');
    expect(valueOf(ticket, 'Address')).toBe('The reference has no address.');
    expect(valueOf(notes, 'Value')).toBe('The field holds no value.');

    const relations = [...view.querySelectorAll('[aria-label="Relation"]')] as HTMLElement[];
    expect(relations).toHaveLength(2);
    const [resolvable, unresolvable] = relations as [HTMLElement, HTMLElement];
    expect(valueOf(resolvable, 'Relation')).toBe('blocked-by');
    expect(valueOf(resolvable, 'Related parcel')).toBe('The blocker');
    expect(valueOf(resolvable, 'Related id')).toBe('000000c2');
    expect(valueOf(resolvable, 'Caused by flow run')).toBeUndefined();
    expect(valueOf(unresolvable, 'Relation')).toBe('derived-from');
    expect(valueOf(unresolvable, 'Related parcel')).toBeUndefined();
    expect(valueOf(unresolvable, 'Related id')).toBe('000000ff');
    expect(valueOf(unresolvable, 'Caused by flow run')).toBe('0000f10e');
    expect([...unresolvable.querySelectorAll('button')]).toHaveLength(0);

    // Drawn from the list: no single parcel's route is ever read.
    expect(daemon.calls.filter((call) => call.path.startsWith('/parcels/'))).toEqual([]);

    await click(button(resolvable, 'Open related parcel'));
    const reopened = page.container.querySelector('section[aria-label="Parcel view"]') as HTMLElement;
    expect(valueOf(reopened.querySelector('article[aria-label="Parcel facts"]') as HTMLElement, 'Title')).toBe('The blocker');
    expect(daemon.calls.some((call) => call.path === `/flow-runs?project=coanda&parcel=${id('c2')}`)).toBe(true);
  });

  it('lists the parcel\'s flow runs newest start first, marks its live one, and opens one to the flow run view with its acts', async () => {
    const live = id('e3');
    const parcel = parcelView({ id: id('d1'), liveFlowRunId: live });
    const daemon = fakeDaemon({
      ...routes([Task], [parcel], {
        [id('d1')]: [
          flowRunView({ id: id('e1'), parcelId: id('d1'), flowName: 'refine', status: 'ended', currentStep: 'end', startedAt: '2026-12-06T09:00:00+00:00' }),
          flowRunView({ id: live, parcelId: id('d1'), flowName: 'build', status: 'running', currentStep: 'review', startedAt: '2026-12-08T09:00:00+00:00' }),
          flowRunView({ id: id('e2'), parcelId: id('d1'), flowName: 'courier', status: 'stopped', currentStep: 'deliver', startedAt: '2026-12-07T09:00:00+00:00' }),
        ],
      }),
      [`POST /flow-runs/${live}/pause`]: answer(200, {}),
    });
    page = await openParcels();

    const view = await openParcel(page.container, 'Tidy the release notes');

    const runs = [...view.querySelectorAll('article[aria-label="Flow run"]')] as HTMLElement[];
    expect(runs.map((run) => [valueOf(run, 'Flow'), valueOf(run, 'Status'), valueOf(run, 'Current step')])).toEqual([
      ['build', 'running', 'review'],
      ['courier', 'stopped', 'deliver'],
      ['refine', 'ended', 'end'],
    ]);
    expect(runs.every((run) => (valueOf(run, 'Started') ?? '').includes('2026'))).toBe(true);
    expect(runs.map((run) => run.querySelector('.live-mark') !== null)).toEqual([true, false, false]);

    const [building] = runs as [HTMLElement];
    await click(button(building, 'Open flow run'));
    const detail = building.querySelector('section[aria-label="Flow run view"]') as HTMLElement;
    expect([...detail.querySelectorAll('button')].map((candidate) => candidate.textContent?.trim()).sort()).toEqual(['Pause', 'Stop']);

    await click(button(detail, 'Pause'));
    const reason = detail.querySelector('textarea, input') as HTMLTextAreaElement;
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')?.set?.call(reason, 'Hold on.');
      reason.dispatchEvent(new Event('input', { bubbles: true }));
    });
    const before = daemon.calls.filter((call) => call.path.includes('&parcel=')).length;
    await click(button(detail, 'Pause'));
    expect(daemon.calls.find((call) => call.path.endsWith('/pause'))?.body).toEqual({ project: 'coanda', reason: 'Hold on.' });
    expect(daemon.calls.filter((call) => call.path.includes('&parcel=')).length).toBe(before + 1);
  });

  it('sends the project, written so that it decodes to exactly its name, with every read, and the parcel\'s id with its flow runs', async () => {
    const name = 'team a/50% web';
    const query = 'team%20a%2F50%25%20web';
    const parcel = parcelView({ id: id('f1'), project: name });
    const daemon = fakeDaemon(routes([Task], [parcel], { [id('f1')]: [flowRunView({ project: name, parcelId: id('f1') })] }, name, query));
    page = await openParcels();
    const start = daemon.calls.findIndex((call) => call.path.startsWith('/types'));

    const view = await openParcel(page.container, 'Tidy the release notes');
    await wait(5000);

    expect(view.querySelectorAll('article[aria-label="Flow run"]')).toHaveLength(1);
    const made = daemon.calls.slice(start);
    expect(new Set(made.map((call) => call.path.split('?')[0]))).toEqual(new Set(['/types', '/parcels', '/flow-runs']));
    for (const call of made) {
      expect(call.method).toBe('GET');
      expect(new URLSearchParams(call.path.split('?')[1]).get('project')).toBe(name);
    }

    const flowRuns = made.filter((call) => call.path.startsWith('/flow-runs'));
    expect(flowRuns.length).toBeGreaterThan(0);
    for (const call of flowRuns) {
      expect(new URLSearchParams(call.path.split('?')[1]).get('parcel')).toBe(id('f1'));
    }
  });

  it('offers no act on a parcel and calls no route but the three reads', async () => {
    const parcel = parcelView({ id: id('a1'), relations: [{ kind: 'blocked-by', relatedParcelId: id('a2'), flowRunId: null }] });
    const daemon = fakeDaemon(routes([Task], [parcel, parcelView({ id: id('a2'), title: 'Other' })], { [id('a1')]: [] }));
    page = await openParcels();
    const start = daemon.calls.findIndex((call) => call.path.startsWith('/types'));

    const board = [...page.container.querySelectorAll('main button')].map((candidate) => candidate.textContent?.trim());
    expect(new Set(board)).toEqual(new Set(['Back to the project', 'Open parcel']));
    await openParcel(page.container, 'Tidy the release notes');
    const opened = [...page.container.querySelectorAll('main button')].map((candidate) => candidate.textContent?.trim());
    expect(new Set(opened)).toEqual(new Set(['Back to the project', 'Back to the parcels', 'Open related parcel']));
    await wait(10_000);

    expect(daemon.calls.slice(start).every((call) => call.method === 'GET')).toBe(true);
    expect(new Set(daemon.calls.slice(start).map((call) => call.path.split('?')[0]))).toEqual(new Set(['/types', '/parcels', '/flow-runs']));

    await click(button(page.container, 'Back to the parcels'));
    expect(typeBoards(page.container)).toHaveLength(1);
    await click(button(page.container, 'Back to the project'));
    expect(page.container.querySelector('h1')?.textContent).toBe('Project');
  });

  it('keeps every value inside a labelled region and every button outside one', async () => {
    const parcel = parcelView({
      id: id('a1'),
      liveFlowRunId: id('e1'),
      fields: [{ name: 'summary', kind: 'text', value: { text: 'Text.' } }],
      relations: [{ kind: 'blocked-by', relatedParcelId: id('a2'), flowRunId: null }],
    });
    fakeDaemon(routes([Task], [parcel, parcelView({ id: id('a2'), type: 'gone', title: 'Other' })], { [id('a1')]: [flowRunView({ id: id('e1'), status: 'running' })] }));
    page = await openParcels();

    const check = () => {
      const regions = [...(page as OpenedPage).container.querySelectorAll('[data-authored]')];
      expect(regions.length).toBeGreaterThan(3);
      for (const region of regions) {
        expect(region.textContent).toContain('Written by someone else and shown as plain text');
        expect(region.querySelectorAll('button, input, textarea')).toHaveLength(0);
      }

      for (const dd of (page as OpenedPage).container.querySelectorAll('dd')) {
        expect(dd.closest('[data-authored]')).not.toBeNull();
      }
    };

    check();
    const view = await openParcel(page.container, 'Tidy the release notes');
    await click(button(view, 'Open flow run'));
    check();
  });

  it('reads its routes every five seconds while visible, none while hidden, and stops with the sentence on a 401', async () => {
    const table = routes([Task], [parcelView({ id: id('a1') })], { [id('a1')]: [] });
    const daemon = fakeDaemon(table);
    page = await openParcels();
    const start = daemon.calls.length;
    const reads = (path: string) => daemon.calls.slice(start).filter((call) => call.path === path).length;

    await wait(4999);
    expect(reads('/parcels?project=coanda')).toBe(0);
    await wait(1);
    expect(reads('/parcels?project=coanda')).toBe(1);
    expect(reads('/types?project=coanda')).toBe(1);
    await setVisible(false);
    await wait(30_000);
    expect(reads('/parcels?project=coanda')).toBe(1);
    await setVisible(true);
    expect(reads('/parcels?project=coanda')).toBe(2);

    await openParcel(page.container, 'Tidy the release notes');
    const parcelRuns = `/flow-runs?project=coanda&parcel=${id('a1')}`;
    expect(reads(parcelRuns)).toBe(1);
    await wait(5000);
    expect(reads(parcelRuns)).toBe(2);
    await setVisible(false);
    await wait(30_000);
    expect(reads(parcelRuns)).toBe(2);
    await setVisible(true);
    expect(reads(parcelRuns)).toBe(3);

    table[`GET ${parcelRuns}`] = answer(401, { error: 'The call carried no valid daemon token.' });
    await wait(5000);
    const made = daemon.calls.length;
    await wait(60_000);
    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
  });

  it('stops with the sentence when the parcel list answers 401', async () => {
    const table = routes([Task], []);
    const daemon = fakeDaemon(table);
    page = await openParcels();

    table['GET /parcels?project=coanda'] = answer(401, { error: 'The call carried no valid daemon token.' });
    await wait(5000);
    const made = daemon.calls.length;
    await wait(60_000);

    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
  });

  it('shows the daemon\'s refusal as plain text and keeps the last answer it read', async () => {
    const table = routes([Task], [parcelView()]);
    fakeDaemon(table);
    page = await openParcels();

    table['GET /types?project=coanda'] = answer(422, { error: 'Project <b>coanda</b> is not registered.' });
    await wait(5000);

    const notice = page.container.querySelector('.notice-problem') as HTMLElement;
    expect(notice.textContent).toContain('The daemon refused the last refresh.');
    expect(notice.querySelector('[data-authored]')?.textContent).toContain('Project <b>coanda</b> is not registered.');
    expect(notice.querySelector('b')).toBeNull();
    expect(cards(page.container)).toHaveLength(1);
  });
});
