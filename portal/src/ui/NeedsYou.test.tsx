import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon, heldFollowView, heldParcelView, pausedView, type Routes } from '../test/fakeDaemon';
import { button, click, field, openPage, openScreen, setVisible, tab, type, wait, type OpenedPage } from '../test/page';
import { NoSession } from './App';

const First = '0193a5b2-0000-7000-8000-000000000001';
const Second = '0193a5b2-0000-7000-8000-000000000002';

describe('the needs-you screen', () => {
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

  const routes = (paused: unknown[], held: unknown[] = []): Routes => ({
    'POST /portal-sessions': SessionGranted,
    'GET /attention': answer(200, paused),
    'GET /attention/held': answer(200, held),
  });

  const entries = (container: HTMLElement, label: string) => [...container.querySelectorAll(`article[aria-label="${label}"]`)];

  it('lists every paused flow run with its project, parcel title, flow, step, reason, lever, and time', async () => {
    fakeDaemon(routes([
      pausedView(),
      pausedView({ project: 'other-project', flowRunId: Second, parcelTitle: 'A second parcel', flowName: 'refine', step: 'challenge', reason: 'Asked to pause.', lever: 'Resume it.' }),
    ]));

    page = await openScreen('/portal/#code=c0de', 'Needs you');

    const shown = entries(page.container, 'Paused flow run');
    expect(shown).toHaveLength(2);
    const first = shown[0]?.textContent ?? '';
    for (const value of ['coanda', 'Tidy the release notes', 'build', 'review', 'The reviewer asked a question.', 'Resume with an answer, or stop the flow run.']) {
      expect(first).toContain(value);
    }

    expect(first).toContain('Paused');
    expect(first).toContain('2026');
    expect(shown[1]?.textContent).toContain('other-project');
  });

  it('lists the held parcels and held follows apart, with their levers as text and no act', async () => {
    fakeDaemon(routes([pausedView()], [heldParcelView(), heldFollowView()]));

    page = await openScreen('/portal/#code=c0de', 'Needs you');

    const parcel = entries(page.container, 'Held parcel')[0];
    const follow = entries(page.container, 'Held follow')[0];
    expect(parcel?.textContent).toContain('Ship the portal');
    expect(parcel?.textContent).toContain('A blocker closed without releasing it.');
    expect(parcel?.textContent).toContain('Start the build flow by hand, or close the parcel.');
    expect(follow?.textContent).toContain('Write the changelog');
    expect(follow?.textContent).toContain('The flow is not published.');
    expect(follow?.textContent).toContain('Publish the flow; the follow is tried again at the next start.');
    expect(parcel?.querySelectorAll('button, input, textarea')).toHaveLength(0);
    expect(follow?.querySelectorAll('button, input, textarea')).toHaveLength(0);
  });

  it('resumes with the note and the answer when each is given, and the entry leaves by the next poll', async () => {
    const paused = [pausedView()];
    const table = routes(paused);
    const daemon = fakeDaemon({
      ...table,
      'GET /attention': () => ({ status: 200, body: paused }),
      [`POST /flow-runs/${First}/resume`]: () => {
        paused.length = 0;
        return { status: 200, body: {} };
      },
    });
    page = await openScreen('/portal/#code=c0de', 'Needs you');
    const entry = entries(page.container, 'Paused flow run')[0] as HTMLElement;

    await type(field(entry, 'Note for the record (optional)'), '  Looked at it.  ');
    await type(field(entry, 'Answer for the step it resumes at (optional)'), 'Yes, ship it.');
    await click(button(entry, 'Resume'));

    const resume = daemon.calls.find((call) => call.path.endsWith('/resume'));
    expect(resume?.body).toEqual({ project: 'coanda', note: 'Looked at it.', answer: 'Yes, ship it.' });
    expect(resume?.headers['X-Coanda-Token']).toBe('session-value');
    await wait(0);
    expect(entries(page.container, 'Paused flow run')).toHaveLength(0);
  });

  it('leaves a blank note and a blank answer out of the resume', async () => {
    const daemon = fakeDaemon({ ...routes([pausedView()]), [`POST /flow-runs/${First}/resume`]: answer(200, {}) });
    page = await openScreen('/portal/#code=c0de', 'Needs you');
    const entry = entries(page.container, 'Paused flow run')[0] as HTMLElement;

    await type(field(entry, 'Note for the record (optional)'), '   ');
    await click(button(entry, 'Resume'));

    expect(daemon.calls.find((call) => call.path.endsWith('/resume'))?.body).toEqual({ project: 'coanda' });
  });

  it('asks for a reason to stop, refuses an empty one, and sends the reason it is given', async () => {
    const daemon = fakeDaemon({ ...routes([pausedView()]), [`POST /flow-runs/${First}/stop`]: answer(200, {}) });
    page = await openScreen('/portal/#code=c0de', 'Needs you');
    const entry = entries(page.container, 'Paused flow run')[0] as HTMLElement;

    await click(button(entry, 'Stop'));
    await type(field(entry, 'Why stop this flow run?'), '   ');
    await click(button(entry, 'Stop'));
    expect(daemon.calls.some((call) => call.path.endsWith('/stop'))).toBe(false);
    expect(entry.textContent).toContain('Give a reason before stopping the flow run.');

    await type(field(entry, 'Why stop this flow run?'), 'Not needed any more.');
    await click(button(entry, 'Stop'));
    expect(daemon.calls.find((call) => call.path.endsWith('/stop'))?.body).toEqual({ project: 'coanda', reason: 'Not needed any more.' });
  });

  it('shows the daemon\'s refusal as plain text in a region of its own and keeps the entry', async () => {
    fakeDaemon({
      ...routes([pausedView()]),
      [`POST /flow-runs/${First}/resume`]: answer(422, { error: 'An answer is accepted only at a <b>wait-for-human</b> step.' }),
    });
    page = await openScreen('/portal/#code=c0de', 'Needs you');
    const entry = entries(page.container, 'Paused flow run')[0] as HTMLElement;

    await type(field(entry, 'Answer for the step it resumes at (optional)'), 'Yes.');
    await click(button(entry, 'Resume'));
    await wait(5000);

    const region = [...entry.querySelectorAll('[data-authored]')].find((candidate) => candidate.textContent?.includes('wait-for-human'));
    expect(region?.textContent).toContain('An answer is accepted only at a <b>wait-for-human</b> step.');
    expect(region?.querySelector('b')).toBeNull();
    expect(region?.querySelector('button')).toBeNull();
    expect(entries(page.container, 'Paused flow run')).toHaveLength(1);
  });

  it('draws every value from the daemon inside a labelled region, with the acts outside it', async () => {
    fakeDaemon(routes([pausedView()], [heldParcelView(), heldFollowView()]));
    page = await openScreen('/portal/#code=c0de', 'Needs you');

    const regions = [...page.container.querySelectorAll('[data-authored]')];
    expect(regions.length).toBe(3);
    for (const region of regions) {
      expect(region.textContent).toContain('Written by someone else and shown as plain text');
      expect(region.querySelectorAll('button, input, textarea')).toHaveLength(0);
    }

    for (const value of ['coanda', 'Tidy the release notes', 'review', 'The reviewer asked a question.', 'Ship the portal', 'The flow is not published.']) {
      const holders = [...page.container.querySelectorAll('dd')].filter((dd) => dd.textContent === value);
      expect(holders.length).toBeGreaterThan(0);
      expect(holders.every((dd) => dd.closest('[data-authored]') !== null)).toBe(true);
    }

    for (const act of [button(page.container, 'Resume'), button(page.container, 'Stop')]) {
      expect(act.closest('[data-authored]')).toBeNull();
    }
  });

  it('polls the two attention routes every five seconds while visible and stops while hidden', async () => {
    const daemon = fakeDaemon(routes([pausedView()]));
    page = await openPage('/portal/#code=c0de');
    const start = daemon.calls.length;
    await click(tab(page.container, 'Needs you'));
    const since = () => daemon.calls.slice(start);
    const polls = () => since().filter((call) => call.path === '/attention').length;

    expect(polls()).toBe(1);
    await wait(4999);
    expect(polls()).toBe(1);
    await wait(1);
    expect(polls()).toBe(2);
    await wait(5000);
    expect(polls()).toBe(3);

    await setVisible(false);
    await wait(30_000);
    expect(polls()).toBe(3);

    await setVisible(true);
    expect(polls()).toBe(4);
    await wait(5000);
    expect(polls()).toBe(5);
    expect(new Set(since().map((call) => `${call.method} ${call.path}`))).toEqual(new Set(['GET /attention', 'GET /attention/held']));
  });

  it('stops polling and says to open the portal again when a poll answers 401', async () => {
    const table = routes([pausedView()]);
    const daemon = fakeDaemon(table);
    page = await openScreen('/portal/#code=c0de', 'Needs you');

    table['GET /attention/held'] = answer(401, { error: 'The call carried no valid daemon token.' });
    await wait(5000);
    const made = daemon.calls.length;
    await wait(60_000);

    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
    expect(entries(page.container, 'Paused flow run')).toHaveLength(0);
  });

  it('stops polling and says to open the portal again when an act answers 401', async () => {
    const daemon = fakeDaemon({ ...routes([pausedView()]), [`POST /flow-runs/${First}/resume`]: answer(401, { error: 'Ended.' }) });
    page = await openScreen('/portal/#code=c0de', 'Needs you');

    await click(button(page.container, 'Resume'));
    const made = daemon.calls.length;
    await wait(60_000);

    expect(daemon.calls.length).toBe(made);
    expect(page.container.textContent).toContain(NoSession);
  });
});
