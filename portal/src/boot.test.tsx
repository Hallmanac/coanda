import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon } from './test/fakeDaemon';
import { openPage, type OpenedPage } from './test/page';
import { CodeRefused, NoSession } from './ui/App';

describe('opening the page', () => {
  let page: OpenedPage | undefined;

  beforeEach(() => {
    vi.useFakeTimers();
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

  it('clears the fragment from the address before it makes any request', async () => {
    const daemon = fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, []),
      'GET /attention/held': answer(200, []),
    });

    page = await openPage('/portal/#code=0123456789abcdef0123456789abcdef');

    // The fake daemon records the address's fragment as it stood at each call, the first included.
    expect(daemon.calls.length).toBeGreaterThan(0);
    expect(daemon.calls[0]?.path).toBe('/portal-sessions');
    expect(daemon.calls.map((call) => call.fragment)).toEqual(daemon.calls.map(() => ''));
    expect(window.location.hash).toBe('');
    expect(window.location.href).not.toContain('0123456789abcdef');
    expect(window.location.pathname).toBe('/portal/');
  });

  it('trades the code for a session it sends in the token header and keeps nowhere else', async () => {
    const daemon = fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, []),
      'GET /attention/held': answer(200, []),
    });

    page = await openPage('/portal/#code=c0de');

    const [exchange, ...rest] = daemon.calls;
    expect(exchange).toMatchObject({ method: 'POST', path: '/portal-sessions', body: { code: 'c0de' } });
    expect(exchange?.headers['X-Coanda-Token']).toBeUndefined();
    expect(rest.map((call) => `${call.method} ${call.path}`).sort()).toEqual(['GET /attention', 'GET /attention/held', 'GET /node', 'GET /projects', 'GET /status']);
    expect(rest.every((call) => call.headers['X-Coanda-Token'] === 'session-value')).toBe(true);
    expect(document.cookie).toBe('');
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  });

  it('makes no request and says to open the portal again when the address carries no code', async () => {
    const daemon = fakeDaemon({});

    page = await openPage('/portal/');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });

    expect(daemon.calls).toEqual([]);
    expect(page.container.textContent).toContain(NoSession);
  });

  it('makes no other request and says to close then open when the exchange is refused', async () => {
    const daemon = fakeDaemon({
      'POST /portal-sessions': answer(401, { error: 'The code is not one this daemon minted.' }),
    });

    page = await openPage('/portal/#code=spent');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });

    expect(daemon.calls.map((call) => `${call.method} ${call.path}`)).toEqual(['POST /portal-sessions']);
    expect(page.container.textContent).toContain(CodeRefused);
    expect(CodeRefused).toContain('coa portal close');
    expect(CodeRefused).toContain('coa portal open');
  });
});
