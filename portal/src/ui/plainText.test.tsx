import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon, heldFollowView, heldParcelView, pausedView } from '../test/fakeDaemon';
import { openPage, setVisible, type OpenedPage } from '../test/page';

// Text another author wrote, built to become markup, a link, or a script if the page ever read it as anything but text.
const Hostile = [
  '<script>alert("script")</script>',
  '<img src=x onerror="alert(\'image\')">',
  '[a markdown link](https://example.com/)',
  'javascript:alert("address")',
];

const Written = Hostile.join(' then ');

// Every bidirectional control the page must never draw: U+061C, U+200E, U+200F, U+202A to U+202E, and U+2066 to U+2069.
const Controls = [
  '\u061C',
  '\u200E',
  '\u200F',
  '\u202A',
  '\u202B',
  '\u202C',
  '\u202D',
  '\u202E',
  '\u2066',
  '\u2067',
  '\u2068',
  '\u2069',
];

describe('text another author wrote', () => {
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

  it('is drawn as literal text in a paused entry and a held entry, and never as a link, an image, or a script', async () => {
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, [pausedView({ parcelTitle: Written, reason: Written, lever: Written })]),
      'GET /attention/held': answer(200, [
        heldParcelView({ parcelTitle: Written, parcel: { ...heldParcelView()['parcel'] as object, reason: Written, lever: Written } }),
        heldFollowView({ parcelTitle: Written, follow: { ...heldFollowView()['follow'] as object, failure: Written, retry: Written } }),
      ]),
    });

    page = await openPage('/portal/#code=c0de');

    const shown = [...page.container.querySelectorAll('article')];
    expect(shown.map((entry) => entry.getAttribute('aria-label'))).toEqual(['Paused flow run', 'Held parcel', 'Held follow']);
    for (const entry of shown) {
      const values = [...entry.querySelectorAll('dd')].map((dd) => dd.textContent);
      expect(values.filter((value) => value === Written).length).toBe(3);
      for (const hostile of Hostile) {
        expect(entry.textContent).toContain(hostile);
      }

      expect(entry.querySelectorAll('a, img, script, iframe, object, embed')).toHaveLength(0);
    }

    expect(page.container.querySelectorAll('a, img, script')).toHaveLength(0);
    expect(document.querySelectorAll('script')).toHaveLength(0);
  });

  it('never draws a bidirectional control from a parcel title, and marks where each was', async () => {
    const title = `Release ${Controls.join('x')} notes`;
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, [pausedView({ parcelTitle: title })]),
      'GET /attention/held': answer(200, [heldParcelView({ parcelTitle: title })]),
    });

    page = await openPage('/portal/#code=c0de');

    const text = page.container.textContent ?? '';
    expect(text).toContain('Release ');
    for (const control of Controls) {
      expect(text).not.toContain(control);
    }

    expect(text).toContain('[U+202E]');
    expect(text).toContain('[U+061C]');
  });
});
