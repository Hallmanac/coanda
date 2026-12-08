import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon, heldParcelView, nodeView, pausedView, projectView, statusView, type Routes } from '../test/fakeDaemon';
import { openPage, setVisible, wait, type OpenedPage } from '../test/page';
import { NoSession } from './App';

describe('the fleet home', () => {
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

  const routes = (): Routes => ({
    'POST /portal-sessions': SessionGranted,
    'GET /status': answer(200, statusView()),
    'GET /node': answer(200, nodeView()),
    'GET /projects': answer(200, [projectView({ name: 'coanda' }), projectView({ name: 'quiet-project' })]),
    'GET /attention': answer(200, [pausedView({ project: 'coanda' })]),
    'GET /attention/held': answer(200, [heldParcelView({ project: 'coanda' })]),
  });

  const projectEntry = (container: HTMLElement, name: string) => {
    const found = [...container.querySelectorAll('article[aria-label="Project"]')]
      .find((entry) => [...entry.querySelectorAll('dd')].some((dd) => dd.textContent === name));
    if (found === undefined) {
      throw new Error(`No project entry names '${name}'.`);
    }

    return found;
  };

  const tally = (entry: Element, name: string) =>
    [...entry.querySelectorAll('.tally')].find((candidate) => candidate.querySelector('dt')?.textContent === name)?.querySelector('dd')?.textContent;

  it('is where the page lands, showing the node id and fingerprint and the daemon\'s version and start time', async () => {
    fakeDaemon(routes());

    page = await openPage('/portal/#code=c0de');

    expect(page.container.querySelector('h1')?.textContent).toBe('Fleet');
    const node = page.container.querySelector('article[aria-label="Node"]');
    const text = node?.textContent ?? '';
    expect(text).toContain('0193a5b2-0000-7000-8000-00000000a0de');
    expect(text).toContain('SHA256:5f3a9c0e7b21');
    expect(text).toContain('0.7.3');
    expect(text).toContain('2026');
    expect(node?.querySelector('[data-authored]')?.textContent).toContain('SHA256:5f3a9c0e7b21');
  });

  it('lists every project with its paused flow runs and held entries, and zero for a project with nothing waiting', async () => {
    fakeDaemon(routes());

    page = await openPage('/portal/#code=c0de');

    expect(page.container.querySelectorAll('article[aria-label="Project"]')).toHaveLength(2);
    const busy = projectEntry(page.container, 'coanda');
    const quiet = projectEntry(page.container, 'quiet-project');
    expect(tally(busy, 'Paused flow runs')).toBe('1');
    expect(tally(busy, 'Held entries')).toBe('1');
    expect(tally(quiet, 'Paused flow runs')).toBe('0');
    expect(tally(quiet, 'Held entries')).toBe('0');
  });

  it('reads each attention route once across every project, never once per project', async () => {
    const daemon = fakeDaemon(routes());

    page = await openPage('/portal/#code=c0de');

    const reads = daemon.calls.filter((call) => call.method === 'GET').map((call) => call.path).sort();
    expect(reads).toEqual(['/attention', '/attention/held', '/node', '/projects', '/status']);
  });

  it('draws each project name inside a labelled region, with the button that opens it outside', async () => {
    fakeDaemon(routes());

    page = await openPage('/portal/#code=c0de');

    const entry = projectEntry(page.container, 'quiet-project');
    const name = [...entry.querySelectorAll('dd')].find((dd) => dd.textContent === 'quiet-project');
    expect(name?.closest('[data-authored]')).not.toBeNull();
    const open = [...entry.querySelectorAll('button')].find((candidate) => candidate.textContent === 'Open project');
    expect(open?.closest('[data-authored]')).toBeNull();
  });

  it('reads its routes every five seconds while visible, none while hidden, and stops with the sentence on a 401', async () => {
    const table = routes();
    const daemon = fakeDaemon(table);
    page = await openPage('/portal/#code=c0de');
    const reads = () => daemon.calls.filter((call) => call.path === '/status').length;

    expect(reads()).toBe(1);
    await wait(5000);
    expect(reads()).toBe(2);
    await setVisible(false);
    await wait(30_000);
    expect(reads()).toBe(2);
    await setVisible(true);
    expect(reads()).toBe(3);

    table['GET /node'] = answer(401, { error: 'The call carried no valid daemon token.' });
    await wait(5000);
    const made = daemon.calls.length;
    await wait(60_000);
    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
  });
});
